using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace NorthStar.Infrastructure.Auth.Tokens;

internal static class RefreshTokenConfiguration
{
    internal static void Configure(ModelBuilder builder)
    {
        builder.Entity<RefreshTokenFamily>(family =>
        {
            family.ToTable("RefreshTokenFamilies");
            family.HasKey(entity => entity.Id);
            family.Property(entity => entity.Id).ValueGeneratedNever();
            family.Property(entity => entity.SecurityStampHash).HasColumnType("binary(32)");
            family.HasIndex(entity => entity.ExpiresAt);
            family.HasOne<IdentityUser>().WithMany().HasForeignKey(entity => entity.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<RefreshToken>(token =>
        {
            token.ToTable("RefreshTokens");
            token.HasKey(entity => entity.Hash);
            token.Property(entity => entity.Hash).HasColumnType("binary(32)").ValueGeneratedNever();
            token.HasIndex(entity => entity.FamilyId, "IX_RefreshTokens_FamilyId");
            token.HasIndex(entity => entity.FamilyId, "UX_RefreshTokens_FamilyId_Unrotated")
                .IsUnique().HasFilter("[RotatedAt] IS NULL");
            token.HasOne<RefreshTokenFamily>().WithMany().HasForeignKey(entity => entity.FamilyId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
