using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MuhasebeTakip2.App.Data;

namespace MuhasebeTakip2.App.Migrations.Sqlite;

[DbContext(typeof(SqliteAppDbContext))]
[Migration("20261207130000_ManuelFaturaNumaralariSqlite")]
public sealed class ManuelFaturaNumaralariSqlite : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // The tracked SQLite chain ends before the first invoice migration.
        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS "Faturalar" (
                "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "FirmaId" INTEGER REFERENCES "Firmalar" ("Id"),
                "CariKartId" INTEGER REFERENCES "CariKartlar" ("Id"),
                "FaturaNo" TEXT NOT NULL,
                "Tip" INTEGER NOT NULL,
                "Tarih" TEXT NOT NULL,
                "VadeTarihi" TEXT,
                "AraToplam" TEXT NOT NULL,
                "KdvToplam" TEXT NOT NULL,
                "GenelToplam" TEXT NOT NULL,
                "OdenenToplam" TEXT NOT NULL,
                "Durum" INTEGER NOT NULL,
                "Aciklama" TEXT NOT NULL,
                "OlusturmaTarihi" TEXT NOT NULL,
                "AktifMi" INTEGER NOT NULL DEFAULT 1,
                "ArsivTarihi" TEXT,
                "ArsivNotu" TEXT
            );
            ALTER TABLE "Faturalar" ADD COLUMN "ResmiElektronikMi" INTEGER NOT NULL DEFAULT 0;
            CREATE INDEX IF NOT EXISTS "IX_Faturalar_FirmaId" ON "Faturalar" ("FirmaId");
            CREATE INDEX IF NOT EXISTS "IX_Faturalar_CariKartId" ON "Faturalar" ("CariKartId");

            CREATE TABLE IF NOT EXISTS "FaturaKalemleri" (
                "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "FaturaId" INTEGER NOT NULL REFERENCES "Faturalar" ("Id") ON DELETE CASCADE,
                "Aciklama" TEXT NOT NULL,
                "Miktar" TEXT NOT NULL,
                "BirimFiyat" TEXT NOT NULL,
                "KdvOrani" TEXT NOT NULL,
                "AraToplam" TEXT NOT NULL,
                "KdvTutar" TEXT NOT NULL,
                "GenelToplam" TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_FaturaKalemleri_FaturaId" ON "FaturaKalemleri" ("FaturaId");

            CREATE TABLE IF NOT EXISTS "FaturaNumaraAyarlari" (
                "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "FirmaId" INTEGER NOT NULL REFERENCES "Firmalar" ("Id") ON DELETE CASCADE,
                "Prefix" TEXT NOT NULL,
                "SonNumara" INTEGER NOT NULL,
                "SiraUzunlugu" INTEGER NOT NULL,
                "YilEkle" INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_FaturaNumaraAyarlari_FirmaId" ON "FaturaNumaraAyarlari" ("FirmaId");
            """);

        migrationBuilder.Sql(FaturaNumarasiIndeksleri.Olustur);
        migrationBuilder.Sql("""DROP INDEX IF EXISTS "IX_Faturalar_FirmaId_FaturaNo";""");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        throw new NotSupportedException("SQLite fatura tabloları kayıt içerebilir. Geri dönüş için migration öncesi yedeği kullanın.");
    }
}
