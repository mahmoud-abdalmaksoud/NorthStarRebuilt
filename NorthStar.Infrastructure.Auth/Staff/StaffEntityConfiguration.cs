using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace NorthStar.Infrastructure.Auth.Staff;

internal static class StaffEntityConfiguration
{
    internal static void Configure(ModelBuilder builder)
    {
        builder.Entity<StaffProfile>(entity =>
        {
            entity.ToTable("StaffProfiles");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.UserId).HasMaxLength(128).IsRequired();
            entity.Property(e => e.DisplayName).HasMaxLength(120).IsRequired();
            entity.Property(e => e.Status).HasConversion<int>().IsRequired();
            entity.Property(e => e.TotpSecretProtected).HasMaxLength(1024);
            entity.Property(e => e.SuspendedBy).HasMaxLength(128);
            entity.Property(e => e.SuspensionReason).HasMaxLength(500);
            entity.Property(e => e.RowVersion).IsRowVersion().IsRequired();

            entity.HasIndex(e => e.UserId).IsUnique().HasDatabaseName("UX_StaffProfiles_UserId");
            entity.HasIndex(e => e.Status).HasDatabaseName("IX_StaffProfiles_Status");
            entity.HasOne<IdentityUser>()
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<StaffRoleAssignment>(entity =>
        {
            entity.ToTable("StaffRoleAssignments");
            entity.HasKey(e => new { e.StaffProfileId, e.RoleName });
            entity.Property(e => e.RoleName).HasMaxLength(64).IsRequired();
            entity.Property(e => e.AssignedBy).HasMaxLength(128).IsRequired();
            entity.HasIndex(e => e.RoleName).HasDatabaseName("IX_StaffRoleAssignments_RoleName");

            entity.HasOne(e => e.StaffProfile)
                .WithMany(p => p.Roles)
                .HasForeignKey(e => e.StaffProfileId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<StaffRecoveryCode>(entity =>
        {
            entity.ToTable("StaffRecoveryCodes");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.CodeHash).HasColumnType("binary(32)").IsRequired();
            entity.HasIndex(e => e.StaffProfileId).HasDatabaseName("IX_StaffRecoveryCodes_StaffProfileId");

            entity.HasOne(e => e.StaffProfile)
                .WithMany(p => p.RecoveryCodes)
                .HasForeignKey(e => e.StaffProfileId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<StaffSession>(entity =>
        {
            entity.ToTable("StaffSessions");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.UserId).HasMaxLength(128).IsRequired();
            entity.Property(e => e.RefreshTokenHash).HasColumnType("binary(32)").IsRequired();
            entity.Property(e => e.RevocationReason).HasMaxLength(200);
            entity.Property(e => e.IpAddress).HasMaxLength(64);
            entity.Property(e => e.UserAgent).HasMaxLength(300);
            entity.Property(e => e.RowVersion).IsRowVersion().IsRequired();

            entity.HasIndex(e => e.RefreshTokenHash).IsUnique().HasDatabaseName("UX_StaffSessions_RefreshTokenHash");
            entity.HasIndex(e => new { e.StaffProfileId, e.RevokedAtUtc }).HasDatabaseName("IX_StaffSessions_Staff_Revoked");
            entity.HasIndex(e => e.AbsoluteExpiresAtUtc).HasDatabaseName("IX_StaffSessions_AbsoluteExpiresAt");

            entity.HasOne(e => e.StaffProfile)
                .WithMany(p => p.Sessions)
                .HasForeignKey(e => e.StaffProfileId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<StaffMfaChallenge>(entity =>
        {
            entity.ToTable("StaffMfaChallenges");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Purpose).HasConversion<int>().IsRequired();
            entity.Property(e => e.PendingTotpSecretProtected).HasMaxLength(1024);
            entity.HasIndex(e => e.ExpiresAtUtc).HasDatabaseName("IX_StaffMfaChallenges_ExpiresAt");

            entity.HasOne(e => e.StaffProfile)
                .WithMany()
                .HasForeignKey(e => e.StaffProfileId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<StaffInvitation>(entity =>
        {
            entity.ToTable("StaffInvitations");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Email).HasMaxLength(256).IsRequired();
            entity.Property(e => e.NormalizedEmail).HasMaxLength(256).IsRequired();
            entity.Property(e => e.DisplayName).HasMaxLength(120).IsRequired();
            entity.Property(e => e.RolesJson).HasMaxLength(500).IsRequired();
            entity.Property(e => e.TokenHash).HasColumnType("binary(32)").IsRequired();
            entity.Property(e => e.InvitedByUserId).HasMaxLength(128).IsRequired();

            entity.HasIndex(e => e.TokenHash).IsUnique().HasDatabaseName("UX_StaffInvitations_TokenHash");
            entity.HasIndex(e => e.NormalizedEmail).HasDatabaseName("IX_StaffInvitations_NormalizedEmail");
        });

        builder.Entity<CustomerProfile>(entity =>
        {
            entity.ToTable("CustomerProfiles");
            entity.HasKey(e => e.UserId);
            entity.Property(e => e.UserId).HasMaxLength(128).IsRequired();
            entity.Property(e => e.FullName).HasMaxLength(160);
            entity.Property(e => e.Status).HasConversion<int>().IsRequired();
            entity.Property(e => e.SuspendedBy).HasMaxLength(128);
            entity.Property(e => e.SuspensionReason).HasMaxLength(500);
            entity.Property(e => e.RowVersion).IsRowVersion().IsRequired();

            entity.HasIndex(e => e.Status).HasDatabaseName("IX_CustomerProfiles_Status");
            entity.HasIndex(e => e.RegisteredAtUtc).HasDatabaseName("IX_CustomerProfiles_RegisteredAtUtc");

            entity.HasOne<IdentityUser>()
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<CustomerStatusHistory>(entity =>
        {
            entity.ToTable("CustomerStatusHistory");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.UserId).HasMaxLength(128).IsRequired();
            entity.Property(e => e.PreviousStatus).HasConversion<int>().IsRequired();
            entity.Property(e => e.NewStatus).HasConversion<int>().IsRequired();
            entity.Property(e => e.Reason).HasMaxLength(500).IsRequired();
            entity.Property(e => e.ActorId).HasMaxLength(128).IsRequired();

            entity.HasIndex(e => new { e.UserId, e.OccurredAtUtc }).IsDescending(false, true).HasDatabaseName("IX_CustomerStatusHistory_User_OccurredAt");

            entity.HasOne<IdentityUser>()
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
