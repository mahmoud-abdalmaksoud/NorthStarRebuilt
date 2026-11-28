using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Domain.Inventory;
using NorthStar.Domain.Inventory.ValueObjects;

namespace NorthStar.Persistence.Inventory.Configurations;

internal sealed class WarehouseConfiguration : IEntityTypeConfiguration<Warehouse>
{
    public void Configure(EntityTypeBuilder<Warehouse> builder)
    {
        builder.ToTable("Warehouses", table =>
        {
            table.HasCheckConstraint("CK_Warehouses_Id", "[Id] <> '00000000-0000-0000-0000-000000000000'");
        });

        builder.HasKey(w => w.Id);
        builder.Property(w => w.Id).HasConversion(InventoryConverters.WarehouseId).ValueGeneratedNever();
        builder.Property(w => w.Code).HasConversion(InventoryConverters.WarehouseCode)
            .HasMaxLength(WarehouseCode.MaxLength).IsUnicode(false).IsRequired();
        builder.Property(w => w.Name).HasConversion(InventoryConverters.WarehouseName)
            .HasMaxLength(WarehouseName.MaxLength).IsRequired();
        builder.Property(w => w.IsActive).IsRequired();
        builder.Property(w => w.CreatedAt).HasConversion(InventoryConverters.UtcDateTime).HasPrecision(7).IsRequired();
        builder.Property(w => w.UpdatedAt).HasConversion(InventoryConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property<byte[]>("RowVersion").IsRowVersion().IsRequired();

        builder.OwnsOne(w => w.Location, location =>
        {
            location.Property(l => l.AddressLine).HasColumnName("AddressLine")
                .HasMaxLength(WarehouseLocation.AddressLineMaxLength).IsRequired();
            location.Property(l => l.City).HasColumnName("City")
                .HasMaxLength(WarehouseLocation.CityMaxLength).IsRequired();
            location.Property(l => l.StateOrProvince).HasColumnName("StateOrProvince")
                .HasMaxLength(WarehouseLocation.StateOrProvinceMaxLength);
            location.Property(l => l.PostalCode).HasColumnName("PostalCode")
                .HasMaxLength(WarehouseLocation.PostalCodeMaxLength);
            location.Property(l => l.Country).HasColumnName("Country")
                .HasMaxLength(WarehouseLocation.CountryMaxLength).IsRequired();
        });
        builder.Navigation(w => w.Location).IsRequired();

        builder.HasIndex(w => w.Code).IsUnique().HasDatabaseName("UX_Warehouses_Code");
        builder.HasIndex(w => w.IsActive).HasDatabaseName("IX_Warehouses_IsActive");
        builder.Ignore(w => w.DomainEvents);
    }
}
