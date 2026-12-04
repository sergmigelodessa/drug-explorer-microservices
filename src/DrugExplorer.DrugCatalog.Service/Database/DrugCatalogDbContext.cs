using DrugExplorer.DrugCatalog.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace DrugExplorer.DrugCatalog.Service.Database;

public sealed class DrugCatalogDbContext(DbContextOptions<DrugCatalogDbContext> options) : DbContext(options)
{
    public DbSet<CatalogDrug> Drugs => Set<CatalogDrug>();

    public DbSet<CatalogOutboxMessage> OutboxMessages => Set<CatalogOutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CatalogDrug>(entity =>
        {
            entity.ToTable("Drugs", "DrugCatalog");
            entity.HasKey(drug => drug.Id);
            entity.Property(drug => drug.OpenFdaId).HasMaxLength(256);
            entity.Property(drug => drug.SetId).HasMaxLength(256);
            entity.Property(drug => drug.EffectiveTime).HasMaxLength(32);
            entity.Property(drug => drug.Version).HasMaxLength(32);
            entity.Property(drug => drug.BrandName).HasMaxLength(512);
            entity.Property(drug => drug.GenericName).HasMaxLength(512);
            entity.Property(drug => drug.ManufacturerName).HasMaxLength(512);
            entity.Property(drug => drug.DosageForm).HasMaxLength(256);
            entity.Property(drug => drug.Route).HasMaxLength(256);
            entity.Property(drug => drug.ProductNdc).HasMaxLength(256);
            entity.Property(drug => drug.PackageNdc).HasMaxLength(256);
            entity.Property(drug => drug.ProductType).HasMaxLength(256);
            entity.Property(drug => drug.SubstanceName).HasMaxLength(512);
            entity.Property(drug => drug.Rxcui).HasMaxLength(256);
            entity.Property(drug => drug.SplId).HasMaxLength(256);
            entity.Property(drug => drug.SplSetId).HasMaxLength(256);
            entity.Property(drug => drug.PharmClassMoa).HasMaxLength(1024);
            entity.Property(drug => drug.PharmClassCs).HasMaxLength(1024);
            entity.Property(drug => drug.PharmClassEpc).HasMaxLength(1024);
            entity.Property(drug => drug.Unii).HasMaxLength(256);
            entity.Property(drug => drug.CreatedAt).IsRequired().HasDefaultValueSql("GETUTCDATE()");
            entity.Property(drug => drug.UpdatedAt).IsRequired().HasDefaultValueSql("GETUTCDATE()");
            entity.HasIndex(drug => drug.SetId).HasDatabaseName("IX_DrugCatalog_Drugs_SetId");
            entity.HasIndex(drug => drug.OpenFdaId)
                .IsUnique()
                .HasFilter("[OpenFdaId] IS NOT NULL")
                .HasDatabaseName("IX_DrugCatalog_Drugs_OpenFdaId");
        });

        modelBuilder.Entity<CatalogOutboxMessage>(entity =>
        {
            entity.ToTable("DrugIngestedOutboxMessages", "DrugCatalog");
            entity.HasKey(message => message.Id);
            entity.Property(message => message.DrugKey).IsRequired().HasMaxLength(512);
            entity.Property(message => message.OccurredAtUtc).IsRequired();
            entity.HasIndex(message => new { message.PublishedAtUtc, message.OccurredAtUtc })
                .HasDatabaseName("IX_DrugCatalog_DrugIngestedOutboxMessages_PublishedAtUtc");
        });
    }
}
