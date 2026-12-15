using Microsoft.EntityFrameworkCore;
using MuhasebeTakip2.App.Data;
using MuhasebeTakip2.App.Models;
namespace MuhasebeTakip2.App.Services;

public static class KasaMovementDeletion
{
    public static Task<string?> DeleteAsync(AppDbContext db, IIslemGecmisiService audit, int company, int id, CancellationToken ct = default)
        => InvoicePaymentTransaction.RunAsync(db, () => DeleteCoreAsync(db, audit, company, id, ct), ct);

    private static async Task<string?> DeleteCoreAsync(AppDbContext db, IIslemGecmisiService audit, int company, int id, CancellationToken ct)
    {
        var movement = await db.KasaHareketleri.SingleOrDefaultAsync(x => x.Id == id && x.FirmaId == company);
        if (movement == null) return "Silinecek hareket bulunamadı.";
        if (movement.FaturaId.HasValue) return "Faturaya bağlı hareketi fatura detayından iptal edin.";
        db.KasaHareketleri.Remove(movement);
        await db.SaveChangesWithAuditAsync(async () =>
        {
            await audit.KaydetAsync("Kasa", "Silme", $"Kasa hareketi silindi (ID: {movement.Id}).", eskiDeger: IslemGecmisiSnapshots.KasaHareket(movement));
        }, false, ct);
        return null;
    }
}
