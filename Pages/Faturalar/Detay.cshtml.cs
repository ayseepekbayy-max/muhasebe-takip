using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using MuhasebeTakip2.App.Data;
using MuhasebeTakip2.App.Models;
using Microsoft.AspNetCore.Hosting;
using MuhasebeTakip2.App.Services;

namespace MuhasebeTakip2.App.Pages.Faturalar;

[TypeFilter(typeof(AccountingPageContextFilter))]
public class DetayModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly IWebHostEnvironment _env;
    private readonly IIslemGecmisiService _islemGecmisi;

    public DetayModel(
        AppDbContext db,
        IWebHostEnvironment env,
        IIslemGecmisiService islemGecmisi)
    {
        _db = db;
        _env = env;
        _islemGecmisi = islemGecmisi;
    }

    public List<Microsoft.AspNetCore.Mvc.Rendering.SelectListItem> HesapSecenekleri { get; set; } = new();

    public Fatura? Fatura { get; set; }
    public Firma? Firma { get; set; }
    public List<KasaHareket> Hareketler { get; set; } = new();
    public List<EkDosya> Dosyalar { get; set; } = new();

    [BindProperty]
    public IFormFile? EkDosya { get; set; }

    public bool OdemeHareketleriMutabik { get; private set; }
    public const string MutabakatUyarisi = "Faturanın ödenen tutarı ile bağlı kasa hareketleri uyuşmuyor. Ödeme düzenleme ve iptal kapalı.";

    public async Task<IActionResult> OnGetAsync([FromRoute] int id)
    {
        var firmaId = AccountingPageContextFilter.CompanyId(HttpContext);

        if (!await InvoiceScope.CanAccessAsync(_db, firmaId, id, HttpContext.RequestAborted))
            return StatusCode(403);

        await YukleAsync(id, firmaId);
        if (Fatura?.CariKartId != null && Fatura.CariKart?.FirmaId != firmaId)
            return StatusCode(403);
        if (Fatura == null)
            return NotFound();

        return Page();
    }

    public IActionResult OnPostDurumGuncelle() => StatusCode(StatusCodes.Status405MethodNotAllowed);

    public Task<IActionResult> OnPostOdemeDuzenleAsync([FromRoute] int id, int hareketId, decimal tutar, DateTime? tarih, string? aciklama) =>
        InvoicePaymentTransaction.RunPageAsync(_db, this, () => OdemeDegistirAsync(id, hareketId, false, tutar, tarih, aciklama));

    public Task<IActionResult> OnPostOdemeIptalAsync([FromRoute] int id, int hareketId) =>
        InvoicePaymentTransaction.RunPageAsync(_db, this, () => OdemeDegistirAsync(id, hareketId, true, 0, null, null));

    private async Task<IActionResult> OdemeDegistirAsync(int id, int hareketId, bool iptal, decimal tutar, DateTime? tarih, string? aciklama)
    {
        var firmaId = AccountingPageContextFilter.CompanyId(HttpContext);

        IActionResult Hata(string mesaj)
        {
            TempData["Hata"] = mesaj;
            return RedirectToPage(new { id });
        }

        await InvoicePaymentTransaction.LockInvoiceAsync(_db, firmaId, id, HttpContext.RequestAborted);
        if (!await InvoiceScope.CanAccessAsync(_db, firmaId, id, HttpContext.RequestAborted))
            return StatusCode(403);
        var fatura = await _db.Faturalar.Include(x => x.Kalemler)
            .FirstOrDefaultAsync(x => x.Id == id && x.FirmaId == firmaId && x.AktifMi);
        if (fatura == null)
            return NotFound();

        var hareketler = await _db.KasaHareketleri.Where(x => x.FaturaId == id).ToListAsync();
        var hareket = hareketler.Find(x => x.Id == hareketId && x.FirmaId == firmaId);
        if (hareket == null)
            return NotFound();

        if (!Mutabik(fatura, hareketler, firmaId))
            return Hata(MutabakatUyarisi);

        var digerOdemeler = fatura.OdenenToplam - hareket.Tutar;
        if (!iptal && (!ModelState.IsValid || tutar <= 0 || tarih == null || tarih == default(DateTime)))
            return Hata("Geçerli bir işlem tarihi ve sıfırdan büyük tutar girin.");
        if (tutar > fatura.GenelToplam - digerOdemeler)
            return Hata("Toplam ödeme fatura tutarını aşamaz.");

        var eskiFatura = IslemGecmisiSnapshots.Fatura(fatura);
        var eskiHareket = IslemGecmisiSnapshots.KasaHareket(hareket);
        if (iptal)
            _db.KasaHareketleri.Remove(hareket);
        else
        {
            hareket.Tutar = tutar;
            hareket.Tarih = IndexModel.ToUtcDate(tarih!.Value);
            hareket.Aciklama = (aciklama ?? "").Trim();
        }

        fatura.OdenenToplam = digerOdemeler + tutar;
        fatura.Durum = FaturaDurumuExtensions.OdemeDurumu(fatura.GenelToplam, fatura.OdenenToplam);
        var islem = iptal ? "İptal" : "Düzenleme";
        await _db.SaveChangesWithAuditAsync(async () =>
        {
            await _islemGecmisi.KaydetAsync("Kasa", islem,
                $"Faturaya bağlı kasa hareketi (ID: {hareketId}, fatura ID: {id}).",
                eskiHareket, iptal ? null : IslemGecmisiSnapshots.KasaHareket(hareket));
            await _islemGecmisi.KaydetAsync("Faturalar", islem,
                $"Fatura {fatura.FaturaNo} ödeme hareketi (ID: {hareketId}).",
                eskiFatura, IslemGecmisiSnapshots.Fatura(fatura));
        }, anaKaydiOnceKaydet: false);
        TempData["Basari"] = iptal ? "Ödeme hareketi iptal edildi." : "Ödeme hareketi güncellendi.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostDosyaEkleAsync([FromRoute] int id)
    {
        var firmaId = AccountingPageContextFilter.CompanyId(HttpContext);

        var ct = HttpContext.RequestAborted;
        await using var transaction = await InvoicePaymentTransaction.BeginAsync(_db, ct);
        await InvoicePaymentTransaction.LockInvoiceAsync(_db, firmaId, id, ct);
        if (!await InvoiceScope.CanAccessAsync(_db, firmaId, id, ct))
            return StatusCode(403);

        var faturaVarMi = await _db.Faturalar.AnyAsync(x => x.Id == id && x.FirmaId == firmaId && x.AktifMi, ct);
        if (!faturaVarMi)
            return NotFound();

        if (EkDosya == null || EkDosya.Length == 0)
        {
            TempData["Hata"] = "Lütfen bir dosya seçin.";
            return RedirectToPage(new { id });
        }

        var uzanti = Path.GetExtension(EkDosya.FileName).ToLowerInvariant();
        var izinli = new[] { ".pdf", ".png", ".jpg", ".jpeg", ".webp", ".xlsx", ".xls", ".docx" };
        if (!izinli.Contains(uzanti))
        {
            TempData["Hata"] = "PDF, resim, Excel veya Word dosyası yükleyebilirsiniz.";
            return RedirectToPage(new { id });
        }

        var dosyaAdi = $"fatura-{id}-{Guid.NewGuid():N}{uzanti}";
        var (fizikselYol, belgeYolu) = AccountingDocuments.PrepareUpload(
            _env, HttpContext.RequestServices.GetRequiredService<IConfiguration>(), "faturalar", dosyaAdi);
        var fileCreated = false;
        var commitStarted = false;
        try
        {
            await using (var fs = new FileStream(fizikselYol, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fileCreated = true;
                await EkDosya.CopyToAsync(fs, ct);
            }

            var belge = new EkDosya
            {
                FirmaId = firmaId,
                FaturaId = id,
                DosyaAdi = Path.GetFileName(EkDosya.FileName),
                DosyaYolu = belgeYolu,
                IcerikTipi = EkDosya.ContentType,
                Boyut = EkDosya.Length,
                YuklemeTarihi = DateTime.UtcNow
            };
            _db.EkDosyalar.Add(belge);
            await _db.SaveChangesWithAuditAsync(
                () => _islemGecmisi.KaydetAsync("Faturalar", "Belge Ekleme", $"Fatura {id} için belge eklendi.",
                    yeniDeger: new { id, belgeId = belge.Id, belge.DosyaAdi }, cancellationToken: ct),
                anaKaydiOnceKaydet: true, cancellationToken: ct);
            await new CompanyDocumentStore(_db, _env).RegisterPublishedAsync(belgeYolu, belge, null, ct);
            // A failed commit acknowledgement does not prove that the database rolled back.
            commitStarted = true;
            await transaction.CommitAsync(ct);
        }
        catch
        {
            if (fileCreated && !commitStarted && !belgeYolu.StartsWith($"/uploads/{CompanyDiskStorage.PrivateDirectory}/", StringComparison.Ordinal))
                System.IO.File.Delete(fizikselYol);
            throw;
        }

        TempData["Basari"] = "Dosya faturaya eklendi.";
        return RedirectToPage(new { id });
    }

    private async Task YukleAsync(int id, int firmaId)
    {
        HesapSecenekleri = await KasaHesapService.SeceneklerAsync(_db, firmaId);
        Firma = await _db.Firmalar.FirstOrDefaultAsync(x => x.Id == firmaId);
        Fatura = await _db.Faturalar
            .Include(x => x.CariKart)
            .Include(x => x.Kalemler)
            .FirstOrDefaultAsync(x => x.Id == id && x.FirmaId == firmaId && x.AktifMi, HttpContext.RequestAborted);

        if (Fatura == null)
            return;


        Hareketler = await _db.KasaHareketleri
            .Where(x => x.FirmaId == firmaId && (x.FaturaId == id ||
                (x.FaturaId == null && Fatura.FaturaNo != "" && x.Aciklama.Contains(Fatura.FaturaNo))) &&
                (x.CariKartId == null || (x.CariKart != null && x.CariKart.FirmaId == firmaId)) &&
                (x.KasaHesapId == null || (x.KasaHesap != null && x.KasaHesap.FirmaId == firmaId)))
            .OrderByDescending(x => x.Tarih)
            .ThenByDescending(x => x.Id)
            .ToListAsync();

        var bagliHareketler = await _db.KasaHareketleri.AsNoTracking().Where(x => x.FaturaId == id).ToListAsync();
        OdemeHareketleriMutabik = Mutabik(Fatura, bagliHareketler, firmaId);

        Dosyalar = await _db.EkDosyalar
            .Where(x => x.FirmaId == firmaId && x.FaturaId == id && x.CariKartId == null)
            .OrderByDescending(x => x.YuklemeTarihi)
            .ToListAsync();
    }

    internal static bool Mutabik(Fatura fatura, IReadOnlyList<KasaHareket> hareketler, int firmaId)
    {
        var tip = fatura.Tip == FaturaTipi.Satis ? HareketTipi.Giris : HareketTipi.Cikis;
        return fatura.Durum != FaturaDurumu.Iptal
            && fatura.OdenenToplam <= fatura.GenelToplam
            && hareketler.All(x => x.FirmaId == firmaId && x.CariKartId == fatura.CariKartId
                && x.Tip == tip && x.Tutar > 0)
            && hareketler.Sum(x => x.Tutar) == fatura.OdenenToplam;
    }
}
