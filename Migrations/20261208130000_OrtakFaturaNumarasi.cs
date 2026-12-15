using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MuhasebeTakip2.App.Data;

namespace MuhasebeTakip2.App.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261208130000_OrtakFaturaNumarasi")]
public sealed class OrtakFaturaNumarasi : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => OrtakFaturaNumarasiSemasi.Ekle(migrationBuilder);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Sistem ve tedarikçi numaraları korunmalıdır. Geri dönüş için migration öncesi yedeği kullanın.");
}
