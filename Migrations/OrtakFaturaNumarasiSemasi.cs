using Microsoft.EntityFrameworkCore.Migrations;

namespace MuhasebeTakip2.App.Migrations;

internal static class OrtakFaturaNumarasiSemasi
{
    public static void Ekle(MigrationBuilder migration)
    {
        migration.AddColumn<int>("SistemKayitNo", "Faturalar", nullable: true);
        migration.AddColumn<string>("TedarikciFaturaNo", "Faturalar", nullable: true);
        migration.CreateIndex("IX_Faturalar_Firma_SistemKayitNo", "Faturalar",
            new[] { "FirmaId", "SistemKayitNo" }, unique: true, filter: "\"SistemKayitNo\" IS NOT NULL");
        migration.CreateIndex("IX_Faturalar_TedarikciFaturaNo", "Faturalar",
            new[] { "FirmaId", "CariKartId", "TedarikciFaturaNo" }, unique: true,
            filter: "\"AktifMi\" AND NOT \"ResmiElektronikMi\" AND \"Tip\" = 2 AND \"TedarikciFaturaNo\" IS NOT NULL");
    }
}
