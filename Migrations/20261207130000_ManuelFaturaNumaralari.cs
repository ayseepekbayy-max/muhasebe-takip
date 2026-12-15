using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MuhasebeTakip2.App.Data;

namespace MuhasebeTakip2.App.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261207130000_ManuelFaturaNumaralari")]
public sealed class ManuelFaturaNumaralari : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE "Faturalar" ADD COLUMN "ResmiElektronikMi" boolean NOT NULL DEFAULT FALSE;
            """);
        migrationBuilder.Sql(FaturaNumarasiIndeksleri.Olustur);
        migrationBuilder.DropIndex("IX_Faturalar_FirmaId_FaturaNo", "Faturalar");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The original uniqueness rule may refuse a rollback after numbers have been reused.
        migrationBuilder.CreateIndex("IX_Faturalar_FirmaId_FaturaNo", "Faturalar",
            new[] { "FirmaId", "FaturaNo" }, unique: true);
        migrationBuilder.DropIndex("IX_Faturalar_AktifManuelSatisNo", "Faturalar");
        migrationBuilder.DropIndex("IX_Faturalar_AktifManuelAlisNo", "Faturalar");
        migrationBuilder.DropIndex("IX_Faturalar_ResmiElektronikNo", "Faturalar");
        migrationBuilder.DropColumn("ResmiElektronikMi", "Faturalar");
    }
}
