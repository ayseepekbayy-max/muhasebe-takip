using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using MuhasebeTakip2.App.Data;
using MuhasebeTakip2.App.Models;
using MuhasebeTakip2.App.Services;

namespace MuhasebeTakip2.App.Pages.Faturalar;

[TypeFilter(typeof(AccountingPageContextFilter))]
public class DuzenleModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly IIslemGecmisiService _islemGecmisi;

    public DuzenleModel(AppDbContext db, IIslemGecmisiService islemGecmisi)
    {
        _db = db;
        _islemGecmisi = islemGecmisi;
    }

    public List<CariKart> Cariler { get; set; } = new();
    public decimal OdenenToplam { get; set; }
    public FaturaDurumu MevcutDurum { get; set; }

    public string GorunenFaturaNo { get; private set; } = "";
    public bool CariVeTipKilitli { get; private set; }
    public bool YeniManuelKayit { get; private set; }
    public string? MevcutCariAdi { get; private set; }
    public string? GecmisTedarikciNo { get; private set; }

    [BindProperty]
    public FaturaDuzenleForm Fatura { get; set; } = new();

    public async Task<IActionResult> OnGetAsync([FromRoute] int id)
    {
        var firmaId = AccountingPageContextFilter.CompanyId(HttpContext);

        if (!await InvoiceScope.CanAccessAsync(_db, firmaId, id, HttpContext.RequestAborted))
            return StatusCode(403);

        var fatura = await _db.Faturalar
            .Include(x => x.CariKart).Include(x => x.Kalemler)
            .FirstOrDefaultAsync(x => x.Id == id && x.FirmaId == firmaId && x.AktifMi);

        if (fatura == null)
            return NotFound();

        await CarileriYukleAsync(firmaId);
        GorunenFaturaNo = fatura.FaturaNo;
        YeniManuelKayit = fatura.SistemKayitNo.HasValue && !fatura.ResmiElektronikMi;
        GecmisTedarikciNo = YeniManuelKayit ? null : fatura.GorunenTedarikciFaturaNo;
        MevcutCariAdi = fatura.CariKart?.Unvan;
        CariVeTipKilitli = fatura.OdenenToplam > 0 || await _db.KasaHareketleri
            .AnyAsync(x => x.FirmaId == firmaId && x.FaturaId == fatura.Id);
        Fatura = new FaturaDuzenleForm
        {
            Id = fatura.Id,
            CariKartId = fatura.CariKartId ?? 0,
            TedarikciFaturaNo = fatura.TedarikciFaturaNo,
            Tip = fatura.Tip,
            Tarih = fatura.Tarih.Date,
            VadeTarihi = fatura.VadeTarihi?.Date,
            Aciklama = fatura.Aciklama,
            Kalemler = fatura.Kalemler.Select(x => new FaturaKalemForm
            {
                Aciklama = x.Aciklama,
                Miktar = x.Miktar,
                BirimFiyat = x.BirimFiyat,
                KdvOrani = x.KdvOrani
            }).ToList()
        };
        OdenenToplam = fatura.OdenenToplam;
        MevcutDurum = fatura.Durum;

        if (!Fatura.Kalemler.Any())
            Fatura.Kalemler.Add(new FaturaKalemForm());

        return Page();
    }

    public Task<IActionResult> OnPostAsync([FromRoute] int id)
        => InvoicePaymentTransaction.RunPageAsync(_db, this, () => DuzenleAsync(id));

    private async Task<IActionResult> DuzenleAsync(int id)
    {
        var firmaId = AccountingPageContextFilter.CompanyId(HttpContext);

        if (Fatura.Id != id)
            return StatusCode(403);

        await InvoicePaymentTransaction.LockInvoiceAsync(_db, firmaId, id, HttpContext.RequestAborted);
        if (!await InvoiceScope.CanAccessAsync(_db, firmaId, id, HttpContext.RequestAborted))
            return StatusCode(403);

        var fatura = await _db.Faturalar
            .Include(x => x.CariKart).Include(x => x.Kalemler)
            .FirstOrDefaultAsync(x => x.Id == Fatura.Id && x.FirmaId == firmaId && x.AktifMi);

        if (fatura == null)
            return NotFound();

        await CarileriYukleAsync(firmaId);
        GorunenFaturaNo = fatura.FaturaNo;
        YeniManuelKayit = fatura.SistemKayitNo.HasValue && !fatura.ResmiElektronikMi;
        GecmisTedarikciNo = YeniManuelKayit ? null : fatura.GorunenTedarikciFaturaNo;
        MevcutCariAdi = fatura.CariKart?.Unvan;
        CariVeTipKilitli = fatura.OdenenToplam > 0 || await _db.KasaHareketleri
            .AnyAsync(x => x.FirmaId == firmaId && x.FaturaId == fatura.Id);
        OdenenToplam = fatura.OdenenToplam;
        MevcutDurum = fatura.Durum;

        if (CariVeTipKilitli && (Fatura.CariKartId != (fatura.CariKartId ?? 0) || Fatura.Tip != fatura.Tip))
        {
            ModelState.AddModelError("", "Ödeme hareketi bulunan faturanın carisi veya alış/satış türü değiştirilemez.");
            Fatura.CariKartId = fatura.CariKartId ?? 0;
            Fatura.Tip = fatura.Tip;
        }

        if (Fatura.CariKartId <= 0)
            ModelState.AddModelError("", "Cari seçimi zorunludur.");

        var secilenCari = await _db.CariKartlar
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == Fatura.CariKartId && x.FirmaId == firmaId && x.AktifMi);
        if (await CariScope.ForeignCardAsync(_db, firmaId, Fatura.CariKartId, HttpContext.RequestAborted) ||
            Fatura.Kalemler?.Any(kalem => kalem.Id is int kalemId &&
                !fatura.Kalemler.Any(x => x.Id == kalemId)) == true)
            return StatusCode(403);

        if (secilenCari == null)
            ModelState.AddModelError("", "Seçilen cari bulunamadı.");
        else if (Fatura.Tip == FaturaTipi.Satis && !secilenCari.Tip.AliciMi())
            ModelState.AddModelError("", "Satış yalnızca alıcı veya alıcı-satıcı türündeki cariye bağlanabilir.");
        else if (Fatura.Tip == FaturaTipi.Alis && !secilenCari.Tip.SaticiMi())
            ModelState.AddModelError("", "Alış yalnızca satıcı veya alıcı-satıcı türündeki cariye bağlanabilir.");

        var doluKalemler = TemizKalemler(Fatura.Kalemler ?? new List<FaturaKalemForm>());
        KalemleriDogrula(doluKalemler);
        var yeniKalemler = FaturaKalemleriOlustur(doluKalemler);
        var yeniGenelToplam = yeniKalemler.Sum(x => x.GenelToplam);
        if (!Enum.IsDefined(Fatura.Tip) || (!YeniManuelKayit && Fatura.Tip != fatura.Tip))
            ModelState.AddModelError("", "Geçmiş veya resmî faturanın tipi değiştirilemez.");
        var tedarikci = YeniManuelKayit && Fatura.Tip == FaturaTipi.Alis ? Fatura.TedarikciFaturaNo?.Trim() : null;
        var kontrolNo = YeniManuelKayit ? tedarikci : GecmisTedarikciNo;
        if (!string.IsNullOrEmpty(kontrolNo) && (YeniManuelKayit || fatura.CariKartId != Fatura.CariKartId)
            && await new FaturaNumaralari(_db, firmaId).TedarikciNumarasiKullaniliyorAsync(Fatura.CariKartId, kontrolNo, fatura.Id))
            ModelState.AddModelError("", "Bu tedarikçi fatura numarası zaten kullanılıyor.");

        if (fatura.OdenenToplam > yeniGenelToplam)
            ModelState.AddModelError("", "Fatura toplamı, daha önce ödenen/tahsil edilen tutardan düşük olamaz.");

        if (!ModelState.IsValid)
        {
            Fatura.Kalemler = doluKalemler.Any() ? doluKalemler : (Fatura.Kalemler ?? new List<FaturaKalemForm>());
            if (Fatura.Kalemler == null || !Fatura.Kalemler.Any())
                Fatura.Kalemler = new List<FaturaKalemForm> { new() };
            return Page();
        }

        var eskiDeger = IslemGecmisiSnapshots.Fatura(fatura);

        fatura.CariKartId = Fatura.CariKartId;
        if (YeniManuelKayit)
            fatura.TedarikciFaturaNo = string.IsNullOrEmpty(tedarikci) ? null : tedarikci;
        fatura.Tip = Fatura.Tip;
        fatura.Tarih = ToUtcDate(Fatura.Tarih);
        fatura.VadeTarihi = Fatura.VadeTarihi.HasValue ? ToUtcDate(Fatura.VadeTarihi.Value) : null;
        fatura.Aciklama = (Fatura.Aciklama ?? "").Trim();
        fatura.AraToplam = yeniKalemler.Sum(x => x.AraToplam);
        fatura.KdvToplam = yeniKalemler.Sum(x => x.KdvTutar);
        fatura.GenelToplam = yeniGenelToplam;
        if (fatura.Durum != FaturaDurumu.Iptal)
            fatura.Durum = FaturaDurumuExtensions.OdemeDurumu(fatura.GenelToplam, fatura.OdenenToplam);

        _db.FaturaKalemleri.RemoveRange(fatura.Kalemler);
        fatura.Kalemler = yeniKalemler;

        await _db.SaveChangesWithAuditAsync(
            () => _islemGecmisi.KaydetAsync(
                "Faturalar",
                "Düzenleme",
                $"Fatura düzenlendi: {fatura.FaturaNo} (ID: {fatura.Id}).",
                eskiDeger,
                IslemGecmisiSnapshots.Fatura(fatura)),
            anaKaydiOnceKaydet: false);
        TempData["Basari"] = "Fatura güncellendi.";
        return RedirectToPage("/Faturalar/Detay", new { id = fatura.Id });
    }

    private async Task CarileriYukleAsync(int firmaId)
    {
        Cariler = await _db.CariKartlar
            .Where(x => x.FirmaId == firmaId && x.AktifMi)
            .OrderBy(x => x.Unvan)
            .ToListAsync();
    }

    private static List<FaturaKalemForm> TemizKalemler(IEnumerable<FaturaKalemForm> kalemler)
    {
        return kalemler
            .Select(x => new FaturaKalemForm
            {
                Aciklama = (x.Aciklama ?? "").Trim(),
                Miktar = x.Miktar,
                BirimFiyat = x.BirimFiyat,
                KdvOrani = x.KdvOrani
            })
            .Where(x => !string.IsNullOrWhiteSpace(x.Aciklama) || x.BirimFiyat > 0)
            .ToList();
    }

    private void KalemleriDogrula(List<FaturaKalemForm> kalemler)
    {
        if (!kalemler.Any())
            ModelState.AddModelError("", "En az bir fatura kalemi girilmelidir.");

        for (var i = 0; i < kalemler.Count; i++)
        {
            var kalem = kalemler[i];
            var satir = i + 1;

            if (string.IsNullOrWhiteSpace(kalem.Aciklama))
                ModelState.AddModelError("", $"{satir}. kalem açıklaması zorunludur.");

            if (kalem.Miktar <= 0)
                ModelState.AddModelError("", $"{satir}. kalem miktarı sıfırdan büyük olmalıdır.");

            if (kalem.BirimFiyat <= 0)
                ModelState.AddModelError("", $"{satir}. kalem birim fiyatı sıfırdan büyük olmalıdır.");

            if (kalem.KdvOrani < 0)
                ModelState.AddModelError("", $"{satir}. kalem KDV oranı negatif olamaz.");
        }
    }

    private static List<FaturaKalem> FaturaKalemleriOlustur(IEnumerable<FaturaKalemForm> kalemler)
    {
        return kalemler.Select(kalem =>
        {
            var araToplam = kalem.Miktar * kalem.BirimFiyat;
            var kdvTutar = araToplam * kalem.KdvOrani / 100m;
            return new FaturaKalem
            {
                Aciklama = kalem.Aciklama ?? "",
                Miktar = kalem.Miktar,
                BirimFiyat = kalem.BirimFiyat,
                KdvOrani = kalem.KdvOrani,
                AraToplam = araToplam,
                KdvTutar = kdvTutar,
                GenelToplam = araToplam + kdvTutar
            };
        }).ToList();
    }

    private static DateTime ToUtcDate(DateTime value)
    {
        return DateTime.SpecifyKind(value.Date, DateTimeKind.Utc);
    }

    public class FaturaDuzenleForm
    {
        public int Id { get; set; }
        public int CariKartId { get; set; }
        public string? TedarikciFaturaNo { get; set; }
        public FaturaTipi Tip { get; set; } = FaturaTipi.Satis;
        public DateTime Tarih { get; set; } = DateTime.UtcNow.Date;
        public DateTime? VadeTarihi { get; set; }
        public List<FaturaKalemForm> Kalemler { get; set; } = new() { new FaturaKalemForm() };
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
