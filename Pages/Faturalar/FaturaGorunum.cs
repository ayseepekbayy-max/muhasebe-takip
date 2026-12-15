using System.Globalization;

namespace MuhasebeTakip2.App.Pages.Faturalar;

internal static class FaturaGorunum
{
    private static readonly CultureInfo Turkce = CultureInfo.GetCultureInfo("tr-TR");

    public static string Para(decimal tutar) => tutar.ToString("N2", Turkce) + " ₺";
}
