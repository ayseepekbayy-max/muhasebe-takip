using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using MuhasebeTakip2.App.Data;
using MuhasebeTakip2.App.Models;
using MuhasebeTakip2.App.Services;
using ClosedXML.Excel;

namespace MuhasebeTakip2.App.Pages.Faturalar;

[TypeFilter(typeof(AccountingPageContextFilter))]
public class IndexModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly IIslemGecmisiService _islemGecmisi;

    public IndexModel(AppDbContext db, IIslemGecmisiService islemGecmisi)
    {
        _db = db;
        _islemGecmisi = islemGecmisi;
    }

    public List<Microsoft.AspNetCore.Mvc.Rendering.SelectListItem> HesapSecenekleri { get; set; } = new();

    public List<Fatura> Faturalar { get; set; } = new();
    public List<CariKart> Cariler { get; set; } = new();

    [BindProperty(SupportsGet = true)]
    public string? Arama { get; set; }

    public bool DetayliFiltreVar => FiltreBaslangicTarihi.HasValue || FiltreBitisTarihi.HasValue
        || FiltreCariId.HasValue || FiltreDurum.HasValue || !string.IsNullOrWhiteSpace(FiltreFaturaNo);



    public static bool OdemeYapilabilir(Fatura fatura) => fatura.KalanTutar > 0
        && fatura.Durum is not (FaturaDurumu.Odendi or FaturaDurumu.Iptal);

    public decimal ToplamSatis { get; set; }
    public decimal ToplamAlis { get; set; }
    public decimal BekleyenTahsilat { get; set; }
    public decimal BekleyenOdeme { get; set; }

    [BindProperty(SupportsGet = true)]
    public DateTime? FiltreBaslangicTarihi { get; set; }

    [BindProperty(SupportsGet = true)]
    public DateTime? FiltreBitisTarihi { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? FiltreCariId { get; set; }

    [BindProperty(SupportsGet = true)]
    public FaturaDurumu? FiltreDurum { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? FiltreFaturaNo { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? CariId { get; set; }

    [BindProperty(SupportsGet = true)]
    public FaturaTipi? Tip { get; set; }

    [BindProperty]
    public OdemeForm Odeme { get; set; } = new();

    public async Task<IActionResult> OnGetAsync()
    {
        var firmaId = AccountingPageContextFilter.CompanyId(HttpContext);

        if (!await VerileriYukleAsync(firmaId))
            return StatusCode(403);

        if (CariId.HasValue)
            return RedirectToPage("./Yeni", new { CariId, Tip });

        return Page();
    }

    public Task<IActionResult> OnPostOdemeAsync()
        => InvoicePaymentTransaction.RunPageAsync(_db, this, OdemeAsync);

    private async Task<IActionResult> OdemeAsync()
    {
        var firmaId = AccountingPageContextFilter.CompanyId(HttpContext);

        if (await InvoiceScope.ForeignInvoiceAsync(_db, firmaId, Odeme.FaturaId, HttpContext.RequestAborted))
            return StatusCode(403);

        if (await InvoiceScope.ForeignAccountAsync(_db, firmaId, Odeme.KasaHesapId, HttpContext.RequestAborted))
            return StatusCode(403);

        if (!await KasaHesapService.GecerliMiAsync(_db, firmaId, Odeme.KasaHesapId))
        {
            TempData["Hata"] = KasaHesapService.SecimHatasi;
            return OdemeSonrasiDon();
        }

        if (Odeme.FaturaId <= 0 || Odeme.Tutar <= 0)
        {
            TempData["Hata"] = "Ödeme/tahsilat tutarı sıfırdan büyük olmalıdır.";
            return OdemeSonrasiDon();
        }

        await InvoicePaymentTransaction.LockInvoiceAsync(_db, firmaId, Odeme.FaturaId, HttpContext.RequestAborted);
        if (!await InvoiceScope.CanAccessAsync(_db, firmaId, Odeme.FaturaId, HttpContext.RequestAborted))
            return StatusCode(403);
        var fatura = await _db.Faturalar
            .Include(x => x.CariKart)
            .Include(x => x.Kalemler)
            .FirstOrDefaultAsync(x => x.Id == Odeme.FaturaId && x.FirmaId == firmaId && x.AktifMi);

        if (fatura == null)
        {
            TempData["Hata"] = "Fatura bulunamadı.";
            return OdemeSonrasiDon();
        }

        if (fatura.Durum == FaturaDurumu.Iptal)
        {
            TempData["Hata"] = "İptal edilmiş faturaya ödeme veya tahsilat eklenemez.";
            return OdemeSonrasiDon();
        }

        var istekKaydi = $"[Fatura {Odeme.FaturaId}; işlem {Odeme.IstekId:N}]";
        if (Odeme.IstekId == Guid.Empty || !ModelState.IsValid || Odeme.Tarih == default)
        {
            TempData["Hata"] = "İşlem tarihi, tutar ve form bilgilerini kontrol edin.";
            return OdemeSonrasiDon();
        }
        if (await _db.IslemGecmisleri.AnyAsync(x => x.FirmaId == firmaId && x.Modul == "Faturalar"
            && x.IslemTuru == "Ödeme" && x.Aciklama.StartsWith(istekKaydi)))
        {
            TempData["Basari"] = "Bu işlem daha önce kaydedildi.";
            return OdemeSonrasiDon();
        }

        var eskiDeger = IslemGecmisiSnapshots.Fatura(fatura);
        var eskiDurum = fatura.Durum;
        var kalan = fatura.GenelToplam - fatura.OdenenToplam;
        if (kalan <= 0)
        {
            TempData["Hata"] = "Bu fatura zaten kapalı.";
            return OdemeSonrasiDon();
        }

        var islenecekTutar = Math.Min(Odeme.Tutar, kalan);
        fatura.OdenenToplam += islenecekTutar;
        fatura.Durum = FaturaDurumuExtensions.OdemeDurumu(fatura.GenelToplam, fatura.OdenenToplam);

        var kasaTipi = fatura.Tip == FaturaTipi.Satis ? HareketTipi.Giris : HareketTipi.Cikis;
        var islemAdi = fatura.Tip == FaturaTipi.Satis ? "Tahsilat" : "Ödeme";

        var kasaHareketi = new KasaHareket
        {
            FirmaId = firmaId,
            CariKartId = fatura.CariKartId,
            FaturaId = fatura.Id,
            Tarih = ToUtcDate(Odeme.Tarih),
            KasaHesapId = Odeme.KasaHesapId,
            Tip = kasaTipi,
            Tutar = islenecekTutar,
            Aciklama = $"{islemAdi} - {fatura.FaturaNo} - {fatura.CariKart?.Unvan}"
        };

        _db.KasaHareketleri.Add(kasaHareketi);
        await _db.SaveChangesWithAuditAsync(
            async () =>
            {
                await _islemGecmisi.KaydetAsync(
                    "Faturalar",
                    "Ödeme",
                    fatura.Durum == FaturaDurumu.Odendi
                        ? $"{istekKaydi} Fatura ödendi: {fatura.FaturaNo}."
                        : $"{istekKaydi} Faturaya kısmi {islemAdi.ToLowerInvariant()} işlendi: {fatura.FaturaNo}.",
                    eskiDeger,
                    IslemGecmisiSnapshots.Fatura(fatura));

                if (eskiDurum != fatura.Durum)
                {
                    await _islemGecmisi.KaydetAsync(
                        "Faturalar",
                        "Durum Değişikliği",
                        $"Fatura durumu değiştirildi: {eskiDurum.Metin()} → {fatura.Durum.Metin()}.",
                        eskiDeger,
                        IslemGecmisiSnapshots.Fatura(fatura));
                }

                await _islemGecmisi.KaydetAsync(
                    "Kasa",
                    "Ekleme",
                    $"{fatura.FaturaNo} faturası için {islemAdi.ToLowerInvariant()} kasa hareketi oluşturuldu.",
                    yeniDeger: IslemGecmisiSnapshots.KasaHareket(kasaHareketi));
            },
            anaKaydiOnceKaydet: false);

        TempData["Basari"] = $"{islemAdi} kaydedildi ve kasaya işlendi.";
        return OdemeSonrasiDon();
    }

    private RedirectToPageResult OdemeSonrasiDon() => Odeme.DetayaDon
        ? RedirectToPage("./Detay", new { id = Odeme.FaturaId })
        : RedirectToPage("./Index", new { Tip, Arama, FiltreCariId, FiltreDurum, FiltreFaturaNo,
            FiltreBaslangicTarihi, FiltreBitisTarihi });

    public Task<IActionResult> OnPostSilAsync(int id)
        => InvoicePaymentTransaction.RunPageAsync(_db, this, () => ArsivleAsync(id));

    private async Task<IActionResult> ArsivleAsync(int id)
    {
        var firmaId = AccountingPageContextFilter.CompanyId(HttpContext);

        await InvoicePaymentTransaction.LockInvoiceAsync(_db, firmaId, id, HttpContext.RequestAborted);
        if (!await InvoiceScope.CanAccessAsync(_db, firmaId, id, HttpContext.RequestAborted))
            return StatusCode(403);
        var fatura = await _db.Faturalar
            .Include(x => x.Kalemler)
            .FirstOrDefaultAsync(x => x.Id == id && x.FirmaId == firmaId && x.AktifMi);

        if (fatura == null)
        {
            TempData["Hata"] = "Fatura bulunamadı.";
            return RedirectToPage();
        }

        var eskiDeger = IslemGecmisiSnapshots.Fatura(fatura);
        fatura.AktifMi = false;
        fatura.ArsivTarihi = DateTime.UtcNow;
        fatura.ArsivNotu = "Silme yerine veri korunarak arşive taşındı.";
        fatura.Durum = FaturaDurumu.Iptal;

        await _db.SaveChangesWithAuditAsync(
            () => _islemGecmisi.KaydetAsync(
                "Faturalar",
                "Arsivleme",
                $"Fatura silinmeden arsive tasindi: {fatura.FaturaNo} (ID: {fatura.Id}).",
                eskiDeger,
                IslemGecmisiSnapshots.Fatura(fatura)),
            anaKaydiOnceKaydet: false);

        TempData["Basari"] = "Fatura silinmeden arsive tasindi. Bagli kasa ve dosya kayitlari korundu.";
        return RedirectToPage();

    }

    private async Task<bool> VerileriYukleAsync(int firmaId)
    {
        if (!await ListeKapsamiGecerliAsync(firmaId))
            return false;

        HesapSecenekleri = await KasaHesapService.SeceneklerAsync(_db, firmaId);
        Cariler = await _db.CariKartlar
            .Where(x => x.FirmaId == firmaId && x.AktifMi)
            .OrderBy(x => x.Unvan)
            .ToListAsync();

        Faturalar = await FiltreliFaturaSorgusu(firmaId)
            .Include(x => x.CariKart)
            .Include(x => x.Kalemler)
            .OrderByDescending(x => x.Tarih)
            .ThenByDescending(x => x.Id)
            .ToListAsync();

        if (Faturalar.Any(x => x.CariKartId != null && x.CariKart?.FirmaId != firmaId))
            return false;

        var aktifFaturalar = Faturalar.Where(x => x.Durum != FaturaDurumu.Iptal).ToList();
        ToplamSatis = aktifFaturalar.Where(x => x.Tip == FaturaTipi.Satis).Sum(x => x.GenelToplam);
        ToplamAlis = aktifFaturalar.Where(x => x.Tip == FaturaTipi.Alis).Sum(x => x.GenelToplam);
        BekleyenTahsilat = aktifFaturalar.Where(x => x.Tip == FaturaTipi.Satis).Sum(x => Math.Max(0, x.KalanTutar));
        BekleyenOdeme = aktifFaturalar.Where(x => x.Tip == FaturaTipi.Alis).Sum(x => Math.Max(0, x.KalanTutar));

        return true;
    }

    public async Task<IActionResult> OnGetDisaAktarAsync()
    {
        var firmaId = AccountingPageContextFilter.CompanyId(HttpContext);

        if (!await ListeKapsamiGecerliAsync(firmaId))
            return StatusCode(403);

        var faturalar = await FiltreliFaturaSorgusu(firmaId)
            .Include(x => x.CariKart)
            .OrderByDescending(x => x.Tarih)
            .ThenByDescending(x => x.Id)
            .ToListAsync();

        if (faturalar.Any(x => x.CariKartId != null && x.CariKart?.FirmaId != firmaId))
            return StatusCode(403);

        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Faturalar");

        var basliklar = new[]
        {
            "Tarih", "Fatura No", "Tip", "Cari", "Durum",
            "Ara Toplam", "KDV", "Genel Toplam", "Ödenen", "Kalan", "Vade", "Açıklama", "Sistem Kayıt No", "Tedarikçi Fatura No", "Resmî Belge No"
        };

        for (var i = 0; i < basliklar.Length; i++)
            ws.Cell(1, i + 1).Value = basliklar[i];

        var header = ws.Range(1, 1, 1, basliklar.Length);
        header.Style.Font.Bold = true;
        header.Style.Fill.BackgroundColor = XLColor.LightGray;

        var row = 2;
        foreach (var fatura in faturalar)
        {
            ws.Cell(row, 1).Value = fatura.Tarih;
            ws.Cell(row, 1).Style.DateFormat.Format = "dd.MM.yyyy";
            ws.Cell(row, 2).Value = fatura.FaturaNo;
            ws.Cell(row, 3).Value = fatura.Tip == FaturaTipi.Satis ? "Satış" : "Alış";
            ws.Cell(row, 4).Value = fatura.CariKart?.Unvan ?? "";
            ws.Cell(row, 5).Value = fatura.Durum.Metin();
            ws.Cell(row, 6).Value = fatura.AraToplam;
            ws.Cell(row, 7).Value = fatura.KdvToplam;
            ws.Cell(row, 8).Value = fatura.GenelToplam;
            ws.Cell(row, 9).Value = fatura.OdenenToplam;
            ws.Cell(row, 10).Value = Math.Max(0, fatura.KalanTutar);
            if (fatura.VadeTarihi.HasValue)
            {
                ws.Cell(row, 11).Value = fatura.VadeTarihi.Value;
                ws.Cell(row, 11).Style.DateFormat.Format = "dd.MM.yyyy";
            }
            ws.Cell(row, 12).Value = fatura.Aciklama;
            if (fatura.SistemKayitNo is { } sistemNo)
                ws.Cell(row, 13).Value = sistemNo;
            ws.Cell(row, 14).Value = fatura.GorunenTedarikciFaturaNo ?? "";
            ws.Cell(row, 15).Value = fatura.ResmiElektronikMi ? fatura.FaturaNo : "";
            ws.Range(row, 6, row, 10).Style.NumberFormat.Format = "#,##0.00";
            row++;
        }

        ws.Columns().AdjustToContents();
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);

        return File(
            stream.ToArray(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"faturalar_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx");
    }

    private async Task<bool> ListeKapsamiGecerliAsync(int firmaId)
    {
        var ct = HttpContext.RequestAborted;
        if ((FiltreCariId is int filtre && await CariScope.ForeignCardAsync(_db, firmaId, filtre, ct)) ||
            (CariId is int cari && await CariScope.ForeignCardAsync(_db, firmaId, cari, ct)))
            return false;

        return await InvoiceScope.RelationsValidAsync(_db, FiltreliFaturaSorgusu(firmaId), firmaId, ct);
    }

    private IQueryable<Fatura> FiltreliFaturaSorgusu(int firmaId)
    {
        var sorgu = _db.Faturalar
            .AsNoTracking()
            .Where(x => x.FirmaId == firmaId && x.AktifMi);

        if (FiltreBaslangicTarihi.HasValue)
        {
            var baslangic = ToUtcDate(FiltreBaslangicTarihi.Value);
            sorgu = sorgu.Where(x => x.Tarih >= baslangic);
        }

        if (FiltreBitisTarihi.HasValue)
        {
            var bitis = ToUtcDate(FiltreBitisTarihi.Value).AddDays(1);
            sorgu = sorgu.Where(x => x.Tarih < bitis);
        }

        if (FiltreCariId.HasValue && FiltreCariId.Value > 0)
            sorgu = sorgu.Where(x => x.CariKartId == FiltreCariId.Value);

        if (FiltreDurum.HasValue)
            sorgu = sorgu.Where(x => x.Durum == FiltreDurum.Value);

        if (!string.IsNullOrWhiteSpace(FiltreFaturaNo))
        {
            var faturaNo = FiltreFaturaNo.Trim().ToLower();
            sorgu = sorgu.Where(x => x.FaturaNo.ToLower().Contains(faturaNo)
                || (x.TedarikciFaturaNo != null && x.TedarikciFaturaNo.ToLower().Contains(faturaNo)));
        }

        if (Tip.HasValue && Enum.IsDefined(Tip.Value))
            sorgu = sorgu.Where(x => x.Tip == Tip.Value);

        if (!string.IsNullOrWhiteSpace(Arama))
        {
            var arama = Arama.Trim().ToLowerInvariant();
            sorgu = sorgu.Where(x => x.FaturaNo.ToLower().Contains(arama)
                || (x.TedarikciFaturaNo != null && x.TedarikciFaturaNo.ToLower().Contains(arama))
                || (x.CariKart != null && x.CariKart.Unvan.ToLower().Contains(arama)));
        }

        return sorgu;
    }

    internal static List<FaturaKalemForm> TemizKalemler(IEnumerable<FaturaKalemForm> kalemler)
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

    internal static void KalemleriDogrula(Microsoft.AspNetCore.Mvc.ModelBinding.ModelStateDictionary ModelState, List<FaturaKalemForm> kalemler)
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

    internal static List<FaturaKalem> FaturaKalemleriOlustur(IEnumerable<FaturaKalemForm> kalemler)
    {
        return kalemler.Select(kalem =>
        {
            var araToplam = kalem.Miktar * kalem.BirimFiyat;
            var kdvTutar = araToplam * kalem.KdvOrani / 100m;
            var genelToplam = araToplam + kdvTutar;

            return new FaturaKalem
            {
                Aciklama = kalem.Aciklama ?? "",
                Miktar = kalem.Miktar,
                BirimFiyat = kalem.BirimFiyat,
                KdvOrani = kalem.KdvOrani,
                AraToplam = araToplam,
                KdvTutar = kdvTutar,
                GenelToplam = genelToplam
            };
        }).ToList();
    }

    internal static DateTime ToUtcDate(DateTime value)
    {
        return DateTime.SpecifyKind(value.Date, DateTimeKind.Utc);
    }

    public class FaturaKalemForm
    {
        public int? Id { get; set; }
        public string? Aciklama { get; set; }
        public decimal Miktar { get; set; } = 1;
        public decimal BirimFiyat { get; set; }
        public decimal KdvOrani { get; set; } = 20;
    }

    public class OdemeForm
    {
        public int? KasaHesapId { get; set; }
        public Guid IstekId { get; set; }
        public bool DetayaDon { get; set; }
        public int FaturaId { get; set; }
        public decimal Tutar { get; set; }
        public DateTime Tarih { get; set; } = DateTime.UtcNow.Date;
    }
}
