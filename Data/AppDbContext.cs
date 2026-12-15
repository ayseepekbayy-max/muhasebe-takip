using Microsoft.EntityFrameworkCore;
using MuhasebeTakip2.App.Models;

namespace MuhasebeTakip2.App.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions options) : base(options)
    {
    }

    // Request-scoped, server-side tenant established by the /api/ai middleware.
    // This is runtime context only; it is not part of the EF model.
    public int? AuthenticatedAiFirmaId { get; set; }

    public DbSet<Firma> Firmalar { get; set; } = default!;
    public DbSet<Kullanici> Kullanicilar { get; set; } = default!;
    public DbSet<CariKart> CariKartlar { get; set; } = default!;
    public DbSet<KasaHesap> KasaHesaplar { get; set; } = default!;
    public DbSet<KasaTransfer> KasaTransferler { get; set; } = default!;
    public DbSet<KasaHareket> KasaHareketleri { get; set; } = default!;
    public DbSet<Fatura> Faturalar { get; set; } = default!;
    public DbSet<FaturaKalem> FaturaKalemleri { get; set; } = default!;
    public DbSet<FaturaNumaraAyari> FaturaNumaraAyarlari { get; set; } = default!;
    public DbSet<Calisan> Calisanlar { get; set; } = default!;
    public DbSet<CalisanAvans> CalisanAvanslari { get; set; } = default!;
    public DbSet<Musteri> Musteriler { get; set; } = default!;
    public DbSet<MusteriIs> MusteriIsler { get; set; } = default!;
    public DbSet<MusteriMasraf> MusteriMasraflar { get; set; } = default!;
    public DbSet<StokUrun> StokUrunler { get; set; } = default!;
    public DbSet<StokHareket> StokHareketleri { get; set; } = default!;
    public DbSet<Cek> Cekler { get; set; } = default!;
    public DbSet<CalisanPuantaj> CalisanPuantajlari { get; set; } = default!;
    public DbSet<CalisanMaasArsiv> CalisanMaasArsivleri { get; set; } = default!;
    public DbSet<MaliyetKaydi> MaliyetKayitlari { get; set; } = default!;
    public DbSet<EkDosya> EkDosyalar { get; set; } = default!;
    public DbSet<IslemGecmisi> IslemGecmisleri { get; set; } = default!;
    public DbSet<AdminCompanyTransition> AdminCompanyTransitions { get; set; } = default!;
    public DbSet<OdemePlani> OdemePlanlari { get; set; } = default!;
    public DbSet<OdemeHareketi> OdemeHareketleri { get; set; } = default!;
    public DbSet<OdemeBildirimGecmisi> OdemeBildirimGecmisleri { get; set; } = default!;
    public DbSet<OdemeBildirimGizleme> OdemeBildirimGizlemeleri { get; set; } = default!;
    public DbSet<YoneticiNotu> YoneticiNotlari { get; set; } = default!;
    public DbSet<PrivateMessage> PrivateMessages { get; set; } = default!;
    public DbSet<PrivatePresence> PrivatePresences { get; set; } = default!;
    public DbSet<PrivateMessageHidden> PrivateMessageHiddens { get; set; } = default!;

    public DbSet<PrivateMediaContent> PrivateMediaContents => Set<PrivateMediaContent>();
    public DbSet<PrivateMediaQuota> PrivateMediaQuotas => Set<PrivateMediaQuota>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<PrivateMediaContent>(e => {
            e.HasKey(x => x.MessageId);
            e.HasIndex(x => x.MediaKey).IsUnique();
            e.HasIndex(x => x.ExpiresAtUtc);
            e.HasOne<PrivateMessage>().WithMany().HasForeignKey(x => x.MessageId).OnDelete(DeleteBehavior.Cascade);
            if (Database.IsNpgsql()) e.ToTable("PrivateMediaContents", t => {
                t.HasCheckConstraint("CK_PrivateMediaContent_Size", "octet_length(\"Payload\") BETWEEN 1 AND 16777216");
                t.HasCheckConstraint("CK_PrivateMediaContent_Key", "\"MediaKey\" ~ '^[0-9a-f]{32}$'");
                t.HasCheckConstraint("CK_PrivateMediaContent_Expiry", "\"ExpiresAtUtc\" - \"CreatedAtUtc\" = interval '24 hours'");
            });
        });
        modelBuilder.Entity<PrivateMediaQuota>(e => {
            e.HasKey(x => x.Id);
            e.HasData(new PrivateMediaQuota { Id = 1, UsedBytes = 0 });
            e.ToTable("PrivateMediaQuotas", t => t.HasCheckConstraint("CK_PrivateMediaQuota_Limit", "\"Id\" = 1 AND \"UsedBytes\" BETWEEN 0 AND 104857600"));
        });

        modelBuilder.Entity<PrivateMessageHidden>(entity =>
        {
            entity.HasIndex(x => new { x.PersonNumber, x.PrivateMessageId }).IsUnique();
            entity.HasOne<PrivateMessage>().WithMany().HasForeignKey(x => x.PrivateMessageId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.ToTable("PrivateMessageHidden", table =>
                table.HasCheckConstraint("CK_PrivateMessageHidden_PersonNumber", "\"PersonNumber\" IN (1, 2)"));
        });

        modelBuilder.Entity<PrivatePresence>(entity =>
        {
            entity.HasIndex(x => x.PersonNumber).IsUnique();
            entity.ToTable("PrivatePresence", table =>
                table.HasCheckConstraint("CK_PrivatePresence_PersonNumber", "\"PersonNumber\" IN (1, 2)"));
        });

        modelBuilder.Entity<PrivateMessage>(entity =>
        {
            entity.HasIndex(x => x.CreatedAtUtc);
            entity.HasOne<PrivateMessage>().WithMany().HasForeignKey(x => x.ReplyToMessageId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.ToTable("PrivateMessages", table =>
                table.HasCheckConstraint("CK_PrivateMessages_SenderPerson", "\"SenderPerson\" IN (1, 2)"));
        });

        modelBuilder.Entity<Kullanici>(entity =>
        {
            entity.Property(x => x.OdemeEmailBildirimiAktifMi).HasDefaultValue(true);
            entity.Property(x => x.EmailDogrulandiMi).HasDefaultValue(false);
        });

        modelBuilder.Entity<IslemGecmisi>(entity =>
        {
            entity.HasIndex(x => new { x.FirmaId, x.Tarih });
            entity.HasIndex(x => new { x.FirmaId, x.Modul });

            entity.HasOne(x => x.Firma)
                .WithMany()
                .HasForeignKey(x => x.FirmaId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<KasaHesap>(entity =>
        {
            entity.HasAlternateKey(x => new { x.Id, x.FirmaId });
            entity.HasIndex(x => new { x.FirmaId, x.Ad }).IsUnique();
            entity.Property(x => x.AcilisBakiyesi).HasPrecision(18, 2);
            entity.HasOne(x => x.Firma).WithMany().HasForeignKey(x => x.FirmaId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<KasaHareket>(entity =>
        {
            entity.HasOne(x => x.KasaHesap).WithMany()
                .HasForeignKey(x => new { x.KasaHesapId, x.FirmaId })
                .HasPrincipalKey(x => new { x.Id, x.FirmaId }).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<KasaTransfer>(entity =>
        {
            entity.Property(x => x.Tutar).HasPrecision(18, 2);
            entity.HasIndex(x => new { x.FirmaId, x.Tarih });
            entity.HasOne(x => x.Firma).WithMany().HasForeignKey(x => x.FirmaId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.KaynakHesap).WithMany()
                .HasForeignKey(x => new { x.KaynakHesapId, x.FirmaId })
                .HasPrincipalKey(x => new { x.Id, x.FirmaId }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.HedefHesap).WithMany()
                .HasForeignKey(x => new { x.HedefHesapId, x.FirmaId })
                .HasPrincipalKey(x => new { x.Id, x.FirmaId }).OnDelete(DeleteBehavior.Restrict);
            entity.ToTable("KasaTransferler", table =>
            {
                table.HasCheckConstraint("CK_KasaTransfer_Tutar", "\"Tutar\" > 0");
                table.HasCheckConstraint("CK_KasaTransfer_Hesaplar", "\"KaynakHesapId\" <> \"HedefHesapId\"");
            });
        });

        modelBuilder.Entity<Fatura>(entity =>
        {
            entity.Property(x => x.ResmiElektronikMi).HasDefaultValue(false);
            entity.HasIndex(x => new { x.FirmaId, x.SistemKayitNo }, "IX_Faturalar_Firma_SistemKayitNo")
                .IsUnique().HasFilter("\"SistemKayitNo\" IS NOT NULL");
            entity.HasIndex(x => new { x.FirmaId, x.CariKartId, x.TedarikciFaturaNo }, "IX_Faturalar_TedarikciFaturaNo")
                .IsUnique().HasFilter("\"AktifMi\" AND NOT \"ResmiElektronikMi\" AND \"Tip\" = 2 AND \"TedarikciFaturaNo\" IS NOT NULL");
            entity.HasIndex(x => new { x.FirmaId, x.FaturaNo }, "IX_Faturalar_AktifManuelSatisNo")
                .IsUnique().HasFilter("\"AktifMi\" AND NOT \"ResmiElektronikMi\" AND \"Tip\" = 1");
            entity.HasIndex(x => new { x.FirmaId, x.CariKartId, x.FaturaNo }, "IX_Faturalar_AktifManuelAlisNo")
                .IsUnique().HasFilter("\"AktifMi\" AND NOT \"ResmiElektronikMi\" AND \"Tip\" = 2");
            entity.HasIndex(x => new { x.FirmaId, x.FaturaNo }, "IX_Faturalar_ResmiElektronikNo")
                .IsUnique().HasFilter("\"ResmiElektronikMi\"");
        });

        modelBuilder.Entity<OdemePlani>(entity =>
        {
            entity.HasIndex(x => x.FirmaId);
            entity.HasIndex(x => new { x.FirmaId, x.AktifMi, x.SonrakiOdemeTarihi });
            entity.Property(x => x.AylikOdemeTutari).HasPrecision(18, 2);
            entity.Property(x => x.TamamlandiMi).HasDefaultValue(false);

            entity.HasOne(x => x.Firma)
                .WithMany()
                .HasForeignKey(x => x.FirmaId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<OdemeHareketi>(entity =>
        {
            entity.HasIndex(x => x.FirmaId);
            entity.HasIndex(x => new { x.FirmaId, x.OdemePlaniId, x.OdemeTarihi });
            entity.Property(x => x.Tutar).HasPrecision(18, 2);

            entity.HasOne(x => x.Firma)
                .WithMany()
                .HasForeignKey(x => x.FirmaId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(x => x.OdemePlani)
                .WithMany(x => x.Hareketler)
                .HasForeignKey(x => x.OdemePlaniId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OdemeBildirimGecmisi>(entity =>
        {
            entity.HasIndex(x => x.FirmaId);
            entity.HasIndex(x => new { x.FirmaId, x.KullaniciId, x.OdemePlaniId, x.BildirimTuru, x.OdemeDonemi });
            entity.HasIndex(x => new { x.FirmaId, x.OdemePlaniId, x.BildirimTarihi });

            entity.HasOne(x => x.Firma)
                .WithMany()
                .HasForeignKey(x => x.FirmaId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(x => x.Kullanici)
                .WithMany()
                .HasForeignKey(x => x.KullaniciId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(x => x.OdemePlani)
                .WithMany()
                .HasForeignKey(x => x.OdemePlaniId)
                .OnDelete(DeleteBehavior.Restrict);
        });


        modelBuilder.Entity<OdemeBildirimGizleme>(entity =>
        {
            entity.HasIndex(x => x.FirmaId);
            entity.HasIndex(x => new { x.FirmaId, x.KullaniciId, x.OdemePlaniId, x.GizlemeTarihi })
                .IsUnique();

            entity.HasOne(x => x.Firma)
                .WithMany()
                .HasForeignKey(x => x.FirmaId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(x => x.Kullanici)
                .WithMany()
                .HasForeignKey(x => x.KullaniciId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(x => x.OdemePlani)
                .WithMany()
                .HasForeignKey(x => x.OdemePlaniId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<YoneticiNotu>(entity =>
        {
            entity.HasIndex(x => new { x.FirmaId, x.SonKullanmaTarihi });
            entity.Property(x => x.NotMetni).HasMaxLength(500).IsRequired();

            entity.HasOne(x => x.Firma)
                .WithMany()
                .HasForeignKey(x => x.FirmaId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(x => x.Kullanici)
                .WithMany()
                .HasForeignKey(x => x.KullaniciId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        CompanyFileModel.Configure(modelBuilder);
        EmployeeIdentityModel.Configure(modelBuilder);
    }
}
