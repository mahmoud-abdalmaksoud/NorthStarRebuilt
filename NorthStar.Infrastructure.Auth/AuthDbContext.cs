using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using NorthStar.Infrastructure.Auth.Tokens;

namespace NorthStar.Infrastructure.Auth;

public sealed class AuthDbContext(DbContextOptions<AuthDbContext> options) : IdentityDbContext<IdentityUser>(options)
{
    private const int KeyLength = 128;

    internal DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    internal DbSet<RefreshTokenFamily> RefreshTokenFamilies => Set<RefreshTokenFamily>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.HasDefaultSchema("auth");

        // Keep Identity's composite keys within SQL Server's clustered index limit.
        builder.Entity<IdentityUser>(user =>
        {
            user.Property(entity => entity.Id).HasMaxLength(KeyLength);
            user.HasIndex(entity => entity.NormalizedEmail).IsUnique();
        });
        builder.Entity<IdentityRole>().Property(role => role.Id).HasMaxLength(KeyLength);
        builder.Entity<IdentityUserLogin<string>>(login =>
        {
            login.Property(entity => entity.LoginProvider).HasMaxLength(KeyLength);
            login.Property(entity => entity.ProviderKey).HasMaxLength(KeyLength);
        });
        builder.Entity<IdentityUserToken<string>>(token =>
        {
            token.Property(entity => entity.LoginProvider).HasMaxLength(KeyLength);
            token.Property(entity => entity.Name).HasMaxLength(KeyLength);
        });
        RefreshTokenConfiguration.Configure(builder);
    }
}
