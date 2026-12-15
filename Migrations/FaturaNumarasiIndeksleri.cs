namespace MuhasebeTakip2.App.Migrations;

internal static class FaturaNumarasiIndeksleri
{
    internal const string Olustur = """
        CREATE UNIQUE INDEX "IX_Faturalar_AktifManuelSatisNo"
            ON "Faturalar" ("FirmaId", "FaturaNo")
            WHERE "AktifMi" AND NOT "ResmiElektronikMi" AND "Tip" = 1;
        CREATE UNIQUE INDEX "IX_Faturalar_AktifManuelAlisNo"
            ON "Faturalar" ("FirmaId", "CariKartId", "FaturaNo")
            WHERE "AktifMi" AND NOT "ResmiElektronikMi" AND "Tip" = 2;
        CREATE UNIQUE INDEX "IX_Faturalar_ResmiElektronikNo"
            ON "Faturalar" ("FirmaId", "FaturaNo")
            WHERE "ResmiElektronikMi";
        """;
}
