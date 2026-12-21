using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using NorthStar.Domain.Products.Common;

namespace NorthStar.Persistence.Catalog.Configurations;

internal static class EntityConfiguration
{
    internal static void ConfigureEntity<TEntity, TId>(this EntityTypeBuilder<TEntity> builder,
        ValueConverter<TId, Guid> idConverter)
        where TEntity : Entity<TId>
        where TId : notnull
    {
        builder.HasBaseType((Type?)null);
        builder.HasKey(entity => entity.Id);
        builder.Property(entity => entity.Id).HasConversion(idConverter).ValueGeneratedNever();
        builder.Property(entity => entity.CreatedAt).HasConversion(CatalogConverters.UtcDateTime)
            .HasPrecision(7).ValueGeneratedNever().IsRequired();
        builder.Property(entity => entity.UpdatedAt).HasConversion(CatalogConverters.UtcDateTime)
            .HasPrecision(7).ValueGeneratedNever().IsRequired(false);
        builder.Property(entity => entity.CreatedBy).IsRequired(false);
        builder.Property(entity => entity.UpdatedBy).IsRequired(false);
    }
}
