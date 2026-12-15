using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using MuhasebeTakip2.App.Data;
using MuhasebeTakip2.App.Models;
using MuhasebeTakip2.App.Services;

namespace MuhasebeTakip2.App.Pages.Faturalar;

[TypeFilter(typeof(AccountingPageContextFilter))]
public class YeniModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly IIslemGecmisiService _islemGecmisi;

    public YeniModel(AppDbContext db, IIslemGecmisiService islemGecmisi)
    {
        _db = db;
        _islemGecmisi = islemGecmisi;
    }

    public List<CariKart> Cariler { get; private set; } = new();

    [BindProperty(SupportsGet = true)] public int? CariId { get; set; }
    [BindProperty(SupportsGet = true)] public FaturaTipi? Tip { get; set; }
    [BindProperty] public FaturaForm Yeni { get; set; } = new();

    public async Task<IActionResult> OnGetAsync()
    {
        var firmaId = AccountingPageContextFilter.CompanyId(HttpContext);
        if (CariId is int cariId && await CariScope.ForeignCardAsync(_db, firmaId, cariId, HttpContext.RequestAborted))
            return StatusCode(403);
        await CarileriYukleAsync(firmaId);
        if (Cariler.Any(x => x.Id == CariId))
            Yeni.CariKartId = CariId!.Value;
        if (Tip is { } tip && Enum.IsDefined(tip))
            Yeni.Tip = tip;
        return Page();
    }

    private async Task CarileriYukleAsync(int firmaId)
    {
        Cariler = await _db.CariKartlar.AsNoTracking().Where(x => x.FirmaId == firmaId && x.AktifMi)
            .OrderBy(x => x.Unvan).ToListAsync();
        if (Yeni.Kalemler.Count == 0)
            Yeni.Kalemler.Add(new());
    }

    public Task<IActionResult> OnPostEkleAsync()
        => InvoicePaymentTransaction.RunPageAsync(_db, this, EkleAsync);

    private async Task<IActionResult> EkleAsync()
    {
        var firmaId = AccountingPageContextFilter.CompanyId(HttpContext);

        Yeni.Aciklama = (Yeni.Aciklama ?? "").Trim();
        Yeni.Kalemler ??= new List<IndexModel.FaturaKalemForm>();

        if (await CariScope.ForeignCardAsync(_db, firmaId, Yeni.CariKartId, HttpContext.RequestAborted) ||
            Yeni.Kalemler.Any(x => x.Id.HasValue))
            return StatusCode(403);

        if (Yeni.CariKartId <= 0)
            ModelState.AddModelError("", "Cari seçimi zorunludur.");

        var secilenCari = await _db.CariKartlar
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == Yeni.CariKartId && x.FirmaId == firmaId && x.AktifMi);
        if (secilenCari == null)
            ModelState.AddModelError("", "Seçilen cari bulunamadı.");
        else if (Yeni.Tip == FaturaTipi.Satis && !secilenCari.Tip.AliciMi())
            ModelState.AddModelError("", "Satış yalnızca alıcı veya alıcı-satıcı türündeki cariye eklenebilir.");
        else if (Yeni.Tip == FaturaTipi.Alis && !secilenCari.Tip.SaticiMi())
            ModelState.AddModelError("", "Alış yalnızca satıcı veya alıcı-satıcı türündeki cariye eklenebilir.");

        var doluKalemler = IndexModel.TemizKalemler(Yeni.Kalemler);
        IndexModel.KalemleriDogrula(ModelState, doluKalemler);

        if (!ModelState.IsValid)
        {
            Yeni.Kalemler = doluKalemler.Any() ? doluKalemler : Yeni.Kalemler;
            await CarileriYukleAsync(firmaId);
            return Page();
        }

        var faturaKalemleri = IndexModel.FaturaKalemleriOlustur(doluKalemler);
        var numaralar = new FaturaNumaralari(_db, firmaId);
        var tedarikci = Yeni.Tip == FaturaTipi.Alis ? Yeni.TedarikciFaturaNo?.Trim() : null;
        if (!Enum.IsDefined(Yeni.Tip))
            ModelState.AddModelError("", "Geçerli bir fatura tipi seçin.");
        if (!string.IsNullOrEmpty(tedarikci) && await numaralar.TedarikciNumarasiKullaniliyorAsync(Yeni.CariKartId, tedarikci))
            ModelState.AddModelError("", "Bu tedarikçi fatura numarası zaten kullanılıyor.");
        var numara = ModelState.IsValid ? await numaralar.SistemNumarasiAyirAsync() : null;
        if (numara == null)
        {
            if (ModelState.IsValid)
                ModelState.AddModelError("", "Otomatik fatura numarası sınırına ulaşıldı.");
            await CarileriYukleAsync(firmaId);
            return Page();
        }

        var fatura = new Fatura
        {
            FirmaId = firmaId,
            CariKartId = Yeni.CariKartId,
            FaturaNo = FaturaNumaralari.Bicimlendir(numara.Value),
            SistemKayitNo = numara,
            TedarikciFaturaNo = string.IsNullOrEmpty(tedarikci) ? null : tedarikci,
            Tip = Yeni.Tip,
            Tarih = IndexModel.ToUtcDate(Yeni.Tarih),
            VadeTarihi = Yeni.VadeTarihi.HasValue ? IndexModel.ToUtcDate(Yeni.VadeTarihi.Value) : null,
            AraToplam = faturaKalemleri.Sum(x => x.AraToplam),
            KdvToplam = faturaKalemleri.Sum(x => x.KdvTutar),
            GenelToplam = faturaKalemleri.Sum(x => x.GenelToplam),
            OdenenToplam = 0,
            Durum = FaturaDurumu.Bekliyor,
            Aciklama = Yeni.Aciklama,
            OlusturmaTarihi = DateTime.UtcNow,
            AktifMi = true,
            ArsivTarihi = null,
            ArsivNotu = null,
            Kalemler = faturaKalemleri
        };

        _db.Faturalar.Add(fatura);
        await _db.SaveChangesWithAuditAsync(
            () => _islemGecmisi.KaydetAsync(
                "Faturalar",
                "Ekleme",
                $"Fatura oluşturuldu: {fatura.FaturaNo} (ID: {fatura.Id}).",
                yeniDeger: IslemGecmisiSnapshots.Fatura(fatura)),
            anaKaydiOnceKaydet: true);

        TempData["Basari"] = "Fatura oluşturuldu.";
        return RedirectToPage("./Index");
    }

    public class FaturaForm
    {
        public int CariKartId { get; set; }
        public string? TedarikciFaturaNo { get; set; }
        public FaturaTipi Tip { get; set; } = FaturaTipi.Satis;
        public DateTime Tarih { get; set; } = DateTime.UtcNow.Date;
        public DateTime? VadeTarihi { get; set; }
        public List<IndexModel.FaturaKalemForm> Kalemler { get; set; } = new() { new IndexModel.FaturaKalemForm() };
        public string? Aciklama { get; set; }
    }

    public class FaturaKalemForm
    {
        public int? Id { get; set; }
        public string? Aciklama { get; set; }
        public decimal Miktar { get; set; } = 1;
        public decimal BirimFiyat { get; set; }
        public decimal KdvOrani { get; set; } = 20;
    }

}
