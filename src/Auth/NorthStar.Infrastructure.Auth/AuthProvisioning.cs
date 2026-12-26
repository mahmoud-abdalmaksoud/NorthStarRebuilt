using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Auth;
using NorthStar.Application.Auth.Staff;
using NorthStar.Application.Common.Security;
using NorthStar.Infrastructure.Auth.Staff;

namespace NorthStar.Infrastructure.Auth;

public sealed class AuthProvisioning(
    AuthDbContext database,
    UserManager<IdentityUser> users,
    RoleManager<IdentityRole> roles,
    IDataProtectionProvider dataProtection,
    TimeProvider timeProvider)
{
    private const string TotpProtectorPurpose = "NorthStar.Auth.StaffTotp.v1";

    public async Task ProvisionRolesAsync(CancellationToken cancellationToken)
    {
        await EnsureRoleAsync(AuthRoles.Admin, cancellationToken);
        await EnsureRoleAsync(AuthRoles.Customer, cancellationToken);
    }

    public async Task ProvisionAdminAsync(string email, string password, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        email = email.Trim();
        if (email.Length > 256)
            throw new ArgumentException("The administrator email may contain at most 256 characters.", nameof(email));

        cancellationToken.ThrowIfCancellationRequested();
        if (!await roles.RoleExistsAsync(AuthRoles.Admin))
            throw new InvalidOperationException("Provision the built-in roles before creating an administrator.");

        var user = IdentityAccountCreation.NewUser(email);
        var result = await IdentityAccountCreation.CreateWithRoleAsync(database, users, user, password, AuthRoles.Admin, cancellationToken);
        RequireSuccess(result, "Administrator creation");
    }

    public async Task<(Guid StaffProfileId, string UserId, string? TotpSecret, IReadOnlyList<string> RecoveryCodes)> ProvisionStaffAsync(
        string email,
        string password,
        string displayName,
        IReadOnlyList<string>? staffRoles = null,
        string? totpSecretOverride = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        email = email.Trim();
        displayName = displayName.Trim();

        var rolesToAssign = (staffRoles is { Count: > 0 } ? staffRoles : [StaffRoles.SuperAdmin])
            .Where(StaffRoles.IsValid)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (rolesToAssign.Length == 0)
            throw new ArgumentException("At least one valid predefined staff role is required.", nameof(staffRoles));

        var user = await users.FindByEmailAsync(email);
        var userExisted = user is not null;
        if (user is null)
        {
            user = IdentityAccountCreation.NewUser(email);
            var createResult = await users.CreateAsync(user, password);
            RequireSuccess(createResult, "Staff user creation");
        }

        var now = timeProvider.GetUtcNow();
        var existingProfile = await database.StaffProfiles
            .Include(p => p.Roles)
            .SingleOrDefaultAsync(p => p.UserId == user.Id, cancellationToken);

        if (userExisted && existingProfile is null)
            throw new InvalidOperationException("Refusing to promote an existing non-staff account to staff; use a distinct staff email address.");

        var protector = dataProtection.CreateProtector(TotpProtectorPurpose);
        var enrollNow = !string.IsNullOrWhiteSpace(totpSecretOverride);
        string? plainSecret = enrollNow ? totpSecretOverride!.Trim().ToUpperInvariant() : null;
        IReadOnlyList<string> recoveryCodes = [];

        if (existingProfile is null)
        {
            existingProfile = new StaffProfile
            {
                Id = Guid.CreateVersion7(),
                UserId = user.Id,
                DisplayName = displayName.Length > 120 ? displayName[..120] : displayName,
                Status = enrollNow ? StaffAccountStatus.Active : StaffAccountStatus.PendingEnrollment,
                MfaEnrolled = enrollNow,
                TotpSecretProtected = enrollNow ? protector.Protect(plainSecret!) : null,
                PermissionVersion = 1,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            database.StaffProfiles.Add(existingProfile);
        }
        else if (enrollNow && !existingProfile.MfaEnrolled)
        {
            existingProfile.TotpSecretProtected = protector.Protect(plainSecret!);
            existingProfile.MfaEnrolled = true;
            existingProfile.Status = StaffAccountStatus.Active;
            existingProfile.UpdatedAtUtc = now;
        }

        foreach (var roleName in rolesToAssign)
        {
            if (!existingProfile.Roles.Any(r => r.RoleName == roleName))
            {
                existingProfile.Roles.Add(new StaffRoleAssignment
                {
                    StaffProfileId = existingProfile.Id,
                    RoleName = roleName,
                    AssignedAtUtc = now,
                    AssignedBy = "operator-bootstrap"
                });
            }
        }

        if (enrollNow)
        {
            var hasCodes = await database.StaffRecoveryCodes.AnyAsync(c => c.StaffProfileId == existingProfile.Id, cancellationToken);
            if (!hasCodes)
            {
                recoveryCodes = TotpService.GenerateRecoveryCodes(8);
                foreach (var code in recoveryCodes)
                {
                    database.StaffRecoveryCodes.Add(new StaffRecoveryCode
                    {
                        Id = Guid.CreateVersion7(),
                        StaffProfileId = existingProfile.Id,
                        CodeHash = TotpService.HashRecoveryCode(code),
                        CreatedAtUtc = now
                    });
                }
            }
        }

        await database.SaveChangesAsync(cancellationToken);
        return (existingProfile.Id, user.Id, plainSecret, recoveryCodes);
    }

    private async Task EnsureRoleAsync(string name, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (await roles.RoleExistsAsync(name)) return;

        var role = new IdentityRole(name);
        try
        {
            var result = await roles.CreateAsync(role);
            if (result.Succeeded || await roles.RoleExistsAsync(name)) return;
            RequireSuccess(result, "Built-in role creation");
        }
        catch (DbUpdateException exception) when (IdentityAccountCreation.IsUniqueViolation(exception))
        {
            // Another deployment process can commit the same role after the existence check.
            database.Entry(role).State = EntityState.Detached;
            cancellationToken.ThrowIfCancellationRequested();
            if (!await roles.RoleExistsAsync(name)) throw;
        }
    }

    private static void RequireSuccess(IdentityResult result, string operation)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException($"{operation} failed ({string.Join(", ", result.Errors.Select(error => error.Code))}).");
    }
}
