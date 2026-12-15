using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MuhasebeTakip2.App.Data;
using MuhasebeTakip2.App.Helpers;
using MuhasebeTakip2.App.Models;
using MuhasebeTakip2.App.Pages.Faturalar;
using MuhasebeTakip2.App.Services;

var postgres = args.Contains("--postgres-fixture");
var migrationOnly = args.Contains("--migration-only");
var preview = args is ["--preview-fixture"];
var file = preview ? "/preview/invoice-integration.db" : Path.Combine(Path.GetTempPath(), $"firmova-invoice-{Guid.NewGuid():N}.db");
if (!postgres && File.Exists(file)) throw new InvalidOperationException("Fixture already exists.");
AppDbContext Open() => postgres
    ? new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
        .UseNpgsql("Host=127.0.0.1;Port=5432;Database=invoice_fixture;Username=invoice_fixture;Password=invoice_fixture;Pooling=false").Options)
    : new SqliteAppDbContext(new DbContextOptionsBuilder<SqliteAppDbContext>().UseSqlite($"Data Source={file};Pooling=false").Options);

await using var db = Open();
Check(await db.Database.EnsureCreatedAsync(), "fresh isolated database");
var firms = new[] { new Firma { FirmaAdi = "Fatura Önizleme" }, new Firma { FirmaAdi = "Ayrı Firma" } };
db.AddRange(firms);
await db.SaveChangesAsync();
var company = firms[0].Id;
var foreign = firms[1].Id;
var customer = new CariKart { FirmaId = company, Tip = CariTip.HerIkisi, Unvan = "Örnek Cari", OlusturmaTarihi = DateTime.UtcNow };
var cash = new KasaHesap { FirmaId = company, Ad = "Test Nakit" };
var bank = new KasaHesap { FirmaId = company, Ad = "Test Banka", Tur = KasaHesapTuru.Banka };
var foreignAccount = new KasaHesap { FirmaId = foreign, Ad = "Yabancı Banka", Tur = KasaHesapTuru.Banka };
db.AddRange(customer, cash, bank, foreignAccount);
var user = new Kullanici { FirmaId = company, KullaniciAdi = "fatura-onizleme", Email = "fatura-onizleme@example.test", Rol = "Admin" };
user.Sifre = PasswordHelper.Hash(user, "Firmova-Onizleme!2026");
db.Add(user);
await db.SaveChangesAsync();

T Page<T>(AppDbContext context, Func<IIslemGecmisiService, T> factory, int? firm = null) where T : PageModel
{
    var http = new DefaultHttpContext { Session = new TestSession() };
    http.Session.SetInt32("FirmaId", firm ?? company);
    http.Session.SetInt32("KullaniciId", user.Id);
    // Exercise the handlers with the same admitted company item used by the page filter.
    var key = typeof(AccountingPageContextFilter).GetField("Key", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
    var active = firm ?? company;
    var current = new AccountingRequestContext(new AccountingActor(user.Id, user.KullaniciAdi, "Admin", active), active, Guid.NewGuid());
    http.Items[key] = current;
    var cashKey = typeof(KasaRequestContext).GetField("Key", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
    http.Items[cashKey] = current;
    var page = factory(new IslemGecmisiService(context, new HttpContextAccessor { HttpContext = http }));
    page.PageContext = new PageContext { HttpContext = http };
    page.TempData = new TempDataDictionary(http, new TestTempData());
    return page;
}

async Task<IActionResult> Create(FaturaTipi tip)
{
    await using var db = Open();
    var page = Page(db, audit => new YeniModel(db, audit));
    page.Yeni = new() { Tip = tip, CariKartId = customer.Id,
        Kalemler = [new() { Aciklama = "Hizmet", Miktar = 1, BirimFiyat = 100, KdvOrani = 20 }] };
    return await page.OnPostEkleAsync();
}

async Task<IActionResult> Pay(int invoice, int account, decimal amount, Guid key)
{
    await using var db = Open();
    var page = Page(db, audit => new IndexModel(db, audit));
    page.Odeme = new() { FaturaId = invoice, KasaHesapId = account, Tutar = amount, IstekId = key,
        Tarih = DateTime.UtcNow.Date, DetayaDon = true };
    return await page.OnPostOdemeAsync();
}

async Task<Fatura> Legacy(string number, decimal paid, decimal movementAmount)
{
    var invoice = new Fatura { FaturaNo = number, FirmaId = company, CariKartId = customer.Id, Tip = FaturaTipi.Satis,
        GenelToplam = 120m, OdenenToplam = paid, Durum = FaturaDurumu.KismenOdendi };
    db.Add(new KasaHareket { Fatura = invoice, FirmaId = company, CariKartId = customer.Id, KasaHesapId = cash.Id,
        Tarih = DateTime.UtcNow.Date, Tip = HareketTipi.Giris, Tutar = movementAmount });
    await db.SaveChangesAsync();
    return invoice;
}

var consistent = await Legacy("ESKI-1", 40, 40);
var inconsistent = await Legacy("ESKI-2", 45, 40);

if (preview)
{
    Check(await Create(FaturaTipi.Satis) is RedirectToPageResult && await Create(FaturaTipi.Alis) is RedirectToPageResult, "preview invoices");
    var newInvoices = await db.Faturalar.AsNoTracking().Where(x => x.SistemKayitNo.HasValue).OrderBy(x => x.Id).ToListAsync();
    await Pay(newInvoices[0].Id, cash.Id, 40, Guid.NewGuid());
    await Pay(newInvoices[1].Id, bank.Id, 40, Guid.NewGuid());
    Console.WriteLine($"Preview invoice IDs: {string.Join(", ", newInvoices.Select(x => x.Id))}; legacy IDs: {consistent.Id}, {inconsistent.Id}");
    return;
}

try
{
    if (postgres) Check(!db.Database.HasPendingModelChanges(), "PostgreSQL snapshot matches target model");
    if (migrationOnly)
    {
        cash.AcilisBakiyesi = 1200;
        bank.AcilisBakiyesi = 900;
        db.FaturaNumaraAyarlari.Add(new FaturaNumaraAyari { FirmaId = company, SonNumara = 100 });
        db.Faturalar.Add(new Fatura { FirmaId = company, CariKartId = customer.Id, FaturaNo = "00095",
            AktifMi = false, ArsivTarihi = DateTime.UtcNow, ArsivNotu = "Geçmiş", GenelToplam = 200 });
        await db.SaveChangesAsync();
    }
    async Task<string> HistoricalState()
    {
        var invoices = await db.Faturalar.AsNoTracking().OrderBy(x => x.Id).Select(x => new {
            x.Id, x.FirmaId, x.FaturaNo, x.CariKartId, x.OdenenToplam, x.GenelToplam, x.Durum, x.AktifMi, x.ArsivTarihi, x.ArsivNotu
        }).ToListAsync();
        var movements = await db.KasaHareketleri.AsNoTracking().OrderBy(x => x.Id).Select(x => new {
            x.Id, x.FaturaId, x.CariKartId, x.KasaHesapId, x.FirmaId, x.Tutar, x.Tip, x.Tarih, x.Aciklama
        }).ToListAsync();
        var balances = (await KasaHesapService.BakiyelerAsync(db, company)).OrderBy(x => x.Hesap.Id)
            .Select(x => new { x.Hesap.Id, x.Bakiye }).ToList();
        var counters = await db.FaturaNumaraAyarlari.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.FirmaId, x.SonNumara }).ToListAsync();
        return System.Text.Json.JsonSerializer.Serialize(new { invoices, movements, balances, counters });
    }
    var beforeMigration = await HistoricalState();

    // Reproduce the old invoice schema only in this fresh, disposable test database.
    await db.Database.ExecuteSqlRawAsync("""
        DROP INDEX "IX_Faturalar_Firma_SistemKayitNo";
        DROP INDEX "IX_Faturalar_TedarikciFaturaNo";
        DROP INDEX "IX_Faturalar_AktifManuelSatisNo";
        DROP INDEX "IX_Faturalar_AktifManuelAlisNo";
        DROP INDEX "IX_Faturalar_ResmiElektronikNo";
        ALTER TABLE "Faturalar" DROP COLUMN "SistemKayitNo";
        ALTER TABLE "Faturalar" DROP COLUMN "TedarikciFaturaNo";
        ALTER TABLE "Faturalar" DROP COLUMN "ResmiElektronikMi";
        CREATE UNIQUE INDEX "IX_Faturalar_FirmaId_FaturaNo" ON "Faturalar" ("FirmaId", "FaturaNo");
        CREATE TABLE "__EFMigrationsHistory" ("MigrationId" varchar(150) PRIMARY KEY, "ProductVersion" varchar(32) NOT NULL);
        """);
    var sql = postgres
        ? db.GetService<IMigrator>().GenerateScript("20261119160000_PreserveEmployeeSalaryIdentity", "20261208130000_OrtakFaturaNumarasi")
        : db.GetService<IMigrator>().GenerateScript("20261106090000_AddAdminCompanyTransitions", "20261208130000_OrtakFaturaNumarasiSqlite");
    await db.Database.ExecuteSqlRawAsync(sql);
    Check(await db.Faturalar.AnyAsync(x => x.Id == consistent.Id && x.FaturaNo == "ESKI-1" && x.SistemKayitNo == null && x.OdenenToplam == 40)
        && await db.KasaHareketleri.AnyAsync(x => x.FaturaId == consistent.Id && x.KasaHesapId == cash.Id),
        "migration preserves historic invoice and bank/cash link");
    Check(await HistoricalState() == beforeMigration, "migration keeps invoice IDs and numbers, archives, customer/payment/cash links, balances, counters and mismatched legacy rows");
    if (migrationOnly)
    {
        Check(await Create(FaturaTipi.Satis) is RedirectToPageResult && await Create(FaturaTipi.Alis) is RedirectToPageResult, "post-migration numbering accepts both invoice types");
        var allocated = await db.Faturalar.Where(x => x.SistemKayitNo.HasValue).OrderBy(x => x.SistemKayitNo).Select(x => x.SistemKayitNo).ToListAsync();
        Check(allocated.SequenceEqual(new int?[] { 101, 102 }), "shared sequence continues above legacy numbers and existing counter");
        return;
    }
    var creates = await Task.WhenAll(Task.Run(() => Create(FaturaTipi.Satis)), Task.Run(() => Create(FaturaTipi.Alis)));
    for (var i = 0; i < creates.Length; i++)
        if (creates[i] is not RedirectToPageResult)
            Check(await Create(i == 0 ? FaturaTipi.Satis : FaturaTipi.Alis) is RedirectToPageResult, "number allocation retry");
    var invoices = await db.Faturalar.AsNoTracking().Where(x => x.SistemKayitNo.HasValue).OrderBy(x => x.SistemKayitNo).ToListAsync();
    Check(invoices.Select(x => x.SistemKayitNo).SequenceEqual(new int?[] { 1, 2 }), "mixed concurrent allocations use one sequence");

    foreach (var invoice in invoices)
    {
        var account = invoice.Tip == FaturaTipi.Satis ? cash.Id : bank.Id;
        Check(await Pay(invoice.Id, foreignAccount.Id, 40, Guid.NewGuid()) is StatusCodeResult { StatusCode: 403 },
            "foreign bank account rejected");
        var key = Guid.NewGuid();
        Check(await Pay(invoice.Id, account, 40, key) is RedirectToPageResult { PageName: "./Detay" }, "partial payment returns to detail");
        await Pay(invoice.Id, account, 40, key);
        var movement = await db.KasaHareketleri.AsNoTracking().SingleAsync(x => x.FaturaId == invoice.Id);
        Check(movement.KasaHesapId == account && movement.CariKartId == customer.Id && movement.Tutar == 40 &&
            movement.Tip == (invoice.Tip == FaturaTipi.Satis ? HareketTipi.Giris : HareketTipi.Cikis), "replay, customer, direction and account preserved");
    }

    async Task<IActionResult> Change(int id, int movementId, bool cancel, int? firm = null)
    {
        await using var context = Open();
        var detail = Page(context, audit => new DetayModel(context, null!, audit), firm);
        return cancel ? await detail.OnPostOdemeIptalAsync(id, movementId)
            : await detail.OnPostOdemeDuzenleAsync(id, movementId, 30, DateTime.UtcNow.Date, "Düzeltme");
    }

    foreach (var item in new[] { consistent, inconsistent })
    {
        await using var context = Open();
        var page = Page(context, audit => new DetayModel(context, null!, audit));
        Check(await page.OnGetAsync(item.Id) is PageResult && page.OdemeHareketleriMutabik == (item.Id == consistent.Id),
            "detail eligibility handles legacy amount discrepancies");
        var movement = await db.KasaHareketleri.AsNoTracking().SingleAsync(x => x.FaturaId == item.Id);
        Check(await Change(item.Id, movement.Id, false, foreign) is StatusCodeResult { StatusCode: 403 }, "other firm cannot mutate report");
        await Change(item.Id, movement.Id, false);
        var observed = await db.KasaHareketleri.AsNoTracking().SingleAsync(x => x.Id == movement.Id);
        Check(observed.Tutar == (item.Id == consistent.Id ? 30 : 40), "inconsistent edit blocked");
        await Change(item.Id, movement.Id, true);
        Check(await db.KasaHareketleri.AnyAsync(x => x.Id == movement.Id) == (item.Id == inconsistent.Id), "inconsistent cancel blocked");
        var after = await db.Faturalar.AsNoTracking().SingleAsync(x => x.Id == item.Id);
        Check(after.OdenenToplam == (item.Id == consistent.Id ? 0 : 45), "invoice amount preserved or updated as applicable");
    }

    var active = invoices[0];
    var linked = await db.KasaHareketleri.AsNoTracking().SingleAsync(x => x.FaturaId == active.Id);
    var cashPage = Page(db, audit => new MuhasebeTakip2.App.Pages.Kasa.HareketDuzenleModel(db, audit));
    cashPage.Hareket = new() { Id = linked.Id, Tutar = 10, CariKartId = customer.Id,
        KasaHesapId = linked.KasaHesapId, Tip = linked.Tip, Tarih = DateTime.UtcNow.Date };
    Check(await cashPage.OnPostAsync() is StatusCodeResult { StatusCode: 409 }, "cash-side edit blocked");
    Check(await KasaMovementDeletion.DeleteAsync(db,
        new IslemGecmisiService(db, new HttpContextAccessor { HttpContext = cashPage.HttpContext }), company, linked.Id) != null,
        "cash-side deletion blocked");
    var attempts = await Task.WhenAll(Task.Run(() => Change(active.Id, linked.Id, true)), Task.Run(() => Change(active.Id, linked.Id, true)));
    Check(attempts.Count(x => x is RedirectToPageResult) == 1 && !await db.KasaHareketleri.AnyAsync(x => x.Id == linked.Id),
        "concurrent cancellation changes ledger once");
    Check(await db.IslemGecmisleri.AnyAsync(x => x.FirmaId == company && x.Modul == "Kasa" && x.IslemTuru == "İptal" && x.EskiDeger != null),
        "cancelled movement remains in scoped audit");
}
finally
{
    if (!postgres) File.Delete(file);
}

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    Console.WriteLine("PASS " + message);
}

sealed class TestSession : ISession
{
    private readonly Dictionary<string, byte[]> items = new();
    public bool IsAvailable => true;
    public string Id => "invoice-integration";
    public IEnumerable<string> Keys => items.Keys;
    public void Clear() => items.Clear();
    public void Remove(string key) => items.Remove(key);
    public void Set(string key, byte[] value) => items[key] = value;
    public bool TryGetValue(string key, out byte[] value) => items.TryGetValue(key, out value!);
    public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}

sealed class TestTempData : ITempDataProvider
{
    public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
    public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
}
