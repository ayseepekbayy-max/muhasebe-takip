using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MuhasebeTakip2.App.Data;

namespace MuhasebeTakip2.App.Migrations.Sqlite;

[DbContext(typeof(SqliteAppDbContext))]
[Migration("20261208130000_OrtakFaturaNumarasiSqlite")]
public sealed class OrtakFaturaNumarasiSqlite : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => OrtakFaturaNumarasiSemasi.Ekle(migrationBuilder);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Sistem ve tedarikçi numaraları korunmalıdır. Geri dönüş için migration öncesi yedeği kullanın.");
}
