using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MuhasebeTakip2.App.Data;
using MuhasebeTakip2.App.Models;

namespace MuhasebeTakip2.App.Pages.Faturalar;

internal sealed class FaturaNumaralari(AppDbContext db, int firmaId)
{
    private IQueryable<Fatura> FirmaFaturalari => db.Faturalar.Where(x => x.FirmaId == firmaId);
    private IQueryable<FaturaNumaraAyari> Ayarlar => db.FaturaNumaraAyarlari.Where(x => x.FirmaId == firmaId);

    public async Task<int?> SistemNumarasiAyirAsync()
    {
        var ayar = await Ayarlar.OrderByDescending(x => x.SonNumara).ThenBy(x => x.Id).FirstOrDefaultAsync();
        var sistemNumarasi = await FirmaFaturalari.MaxAsync(x => x.SistemKayitNo) ?? 0;
        var gecmisNumaralar = await FirmaFaturalari.Where(x => x.SistemKayitNo == null)
            .Select(x => x.FaturaNo).ToListAsync();
        var sonNumara = Math.Max(Math.Max(ayar?.SonNumara ?? 0, sistemNumarasi),
            gecmisNumaralar.Select(SayisalNumara).DefaultIfEmpty().Max());
        if (sonNumara == int.MaxValue)
            return null;

        var yeniNumara = sonNumara + 1;
        if (ayar == null)
            db.FaturaNumaraAyarlari.Add(new FaturaNumaraAyari { FirmaId = firmaId, SonNumara = yeniNumara });
        else
            ayar.SonNumara = yeniNumara;

        return yeniNumara;
    }

    public Task<bool> TedarikciNumarasiKullaniliyorAsync(int cariId, string numara, int? haricId = null) =>
        FirmaFaturalari.AnyAsync(x => (haricId == null || x.Id != haricId)
            && ((x.ResmiElektronikMi && x.FaturaNo == numara)
                || (x.AktifMi && x.Tip == FaturaTipi.Alis && x.CariKartId == cariId
                    && (x.TedarikciFaturaNo == numara || (x.SistemKayitNo == null && x.FaturaNo == numara)))));

    private static int SayisalNumara(string numara)
    {
        var sayi = numara.Trim().TrimStart('0');
        if (sayi.Length == 0 || sayi.Any(x => !char.IsAsciiDigit(x)))
            return 0;
        return int.TryParse(sayi, NumberStyles.None, CultureInfo.InvariantCulture, out var deger)
            ? deger : int.MaxValue;
    }

    public static string Bicimlendir(int numara) => numara.ToString(CultureInfo.InvariantCulture);
}
