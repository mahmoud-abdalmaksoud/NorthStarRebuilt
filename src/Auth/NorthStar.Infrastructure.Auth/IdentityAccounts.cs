using System.Buffers.Text;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Auth;
using NorthStar.Application.Auth.Abstractions;
using NorthStar.Application.Auth.Staff;
using NorthStar.Application.Common;
using NorthStar.Infrastructure.Auth.Staff;

namespace NorthStar.Infrastructure.Auth;

internal sealed class IdentityAccounts(AuthDbContext database, UserManager<IdentityUser> users,
    RoleManager<IdentityRole> roles, SignInManager<IdentityUser> signIn, TimeProvider timeProvider) : IAuthAccounts
{
    private static readonly IdentityUser UnknownUser = new();
    private static readonly ConditionalWeakTable<IPasswordHasher<IdentityUser>, string> DummyHashes = new();

    public async Task<Result<AuthUser>> RegisterAsync(string email, string password, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!await roles.RoleExistsAsync(AuthRoles.Customer))
            return Result<AuthUser>.Failure(AuthErrors.RegistrationUnavailable);

        var user = IdentityAccountCreation.NewUser(email);
        var result = await IdentityAccountCreation.CreateWithRoleAsync(database, users, user, password, AuthRoles.Customer, cancellationToken);
        if (result.Succeeded)
        {
            await EnsureCustomerProfileAsync(user.Id, fullName: null, timeProvider.GetUtcNow(), cancellationToken);
            return Result<AuthUser>.Success(new AuthUser(user.Id, email, [AuthRoles.Customer]));
        }
        if (HasError(result, nameof(IdentityErrorDescriber.DuplicateEmail))) return Result<AuthUser>.Failure(AuthErrors.EmailConflict);
        if (HasError(result, nameof(IdentityErrorDescriber.InvalidEmail))) return Result<AuthUser>.Failure(AuthErrors.InvalidEmail);
        if (HasPasswordPolicyError(result)) return Result<AuthUser>.Failure(AuthErrors.InvalidPassword);
        return Result<AuthUser>.Failure(AuthErrors.RegistrationUnavailable);
    }

    public async Task<AuthenticatedAccount?> AuthenticateAsync(string email, string password, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var user = await users.FindByEmailAsync(email);
        cancellationToken.ThrowIfCancellationRequested();
        if (user is null || user.TwoFactorEnabled || await IsCustomerSuspendedOrStaffOnlyAsync(user.Id, cancellationToken))
        {
            VerifyDummyPassword(password);
            return null;
        }

        var result = await signIn.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true);
        if (result.IsLockedOut || result.IsNotAllowed) VerifyDummyPassword(password);
        if (!result.Succeeded) return null;

        var account = await ToAuthUserAsync(user, cancellationToken);
        return new AuthenticatedAccount(account, user.SecurityStamp);
    }

    public async Task<Result<AuthenticatedAccount>> AuthenticateExternalAsync(string provider, ExternalIdentity identity,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Identity's SQL key is length-limited and uses a case-insensitive collation. Provider subjects are case-sensitive.
        var providerKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.Subject)));
        var user = await users.FindByLoginAsync(provider, providerKey);
        if (user is null)
        {
            if (!await roles.RoleExistsAsync(AuthRoles.Customer))
                return Result<AuthenticatedAccount>.Failure(AuthErrors.RegistrationUnavailable);

            user = IdentityAccountCreation.NewUser(identity.Email);
            var login = new UserLoginInfo(provider, providerKey, provider);
            var result = await IdentityAccountCreation.CreateWithRoleAsync(database, users, user, password: null,
                AuthRoles.Customer, cancellationToken, login);
            if (result.Succeeded)
            {
                await EnsureCustomerProfileAsync(user.Id, fullName: null, timeProvider.GetUtcNow(), cancellationToken);
            }
            else
            {
                var emailConflict = HasError(result, nameof(IdentityErrorDescriber.DuplicateEmail));
                if (!emailConflict && !HasError(result, nameof(IdentityErrorDescriber.LoginAlreadyAssociated)))
                    return Result<AuthenticatedAccount>.Failure(AuthErrors.RegistrationUnavailable);

                // A concurrent sign-in may have created this login. Only the same provider subject can use it.
                user = await users.FindByLoginAsync(provider, providerKey);
                if (user is null)
                    return Result<AuthenticatedAccount>.Failure(emailConflict ? AuthErrors.EmailConflict : AuthErrors.Concurrency);
            }
        }

        if (user.TwoFactorEnabled || !await signIn.CanSignInAsync(user) || await users.IsLockedOutAsync(user) ||
            await IsCustomerSuspendedOrStaffOnlyAsync(user.Id, cancellationToken))
            return Result<AuthenticatedAccount>.Failure(AuthErrors.InvalidOAuthCredentials);

        var account = await ToAuthUserAsync(user, cancellationToken);
        return Result<AuthenticatedAccount>.Success(new AuthenticatedAccount(account, user.SecurityStamp));
    }

    public async Task<AuthUser?> FindAsync(string userId, CancellationToken cancellationToken, string? requiredSecurityStamp = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var user = await users.FindByIdAsync(userId);
        if (user is null) return null;
        var profile = await ToAuthUserAsync(user, cancellationToken);
        if (requiredSecurityStamp is null) return profile;

        if (user.TwoFactorEnabled || await users.IsLockedOutAsync(user) || !await signIn.CanSignInAsync(user) ||
            await IsCustomerSuspendedOrStaffOnlyAsync(user.Id, cancellationToken))
            return null;

        // Check after loading roles so a concurrent privilege grant cannot benefit an older refresh session.
        var currentStamp = await database.Users.Where(entity => entity.Id == userId)
            .Select(entity => entity.SecurityStamp).SingleOrDefaultAsync(cancellationToken);
        return string.Equals(currentStamp, requiredSecurityStamp, StringComparison.Ordinal) ? profile : null;
    }

    public async Task<Result<Unit>> ChangePasswordAsync(string userId, string currentPassword, string newPassword,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var user = await users.FindByIdAsync(userId);
        if (user is null) return Result<Unit>.Failure(AuthErrors.UserNotFound);
        cancellationToken.ThrowIfCancellationRequested();
        var result = await users.ChangePasswordAsync(user, currentPassword, newPassword);
        if (result.Succeeded)
            await RevokeStaffStateForUserAsync(user.Id, "PasswordChanged", cancellationToken);
        return PasswordResult(result, AuthErrors.InvalidCurrentPassword);
    }

    public async Task<PasswordResetMessage?> CreatePasswordResetAsync(string email, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var user = await users.FindByEmailAsync(email);
        if (user?.Email is not { } recipient ||
            !await users.HasPasswordAsync(user) ||
            await IsCustomerSuspendedOrStaffOnlyAsync(user.Id, cancellationToken))
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var token = await users.GeneratePasswordResetTokenAsync(user);
        return new PasswordResetMessage(recipient, Base64Url.EncodeToString(Encoding.UTF8.GetBytes(token)));
    }

    public async Task<Result<Unit>> ResetPasswordAsync(string email, string code, string newPassword, CancellationToken cancellationToken)
    {
        string token;
        try { token = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(code)); }
        catch (FormatException) { return Result<Unit>.Failure(AuthErrors.InvalidResetCode); }

        cancellationToken.ThrowIfCancellationRequested();
        var user = await users.FindByEmailAsync(email);
        if (user is null ||
            !await users.HasPasswordAsync(user) ||
            await IsCustomerSuspendedOrStaffOnlyAsync(user.Id, cancellationToken))
        {
            return Result<Unit>.Failure(AuthErrors.InvalidResetCode);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var result = await users.ResetPasswordAsync(user, token, newPassword);
        if (result.Succeeded)
            await RevokeStaffStateForUserAsync(user.Id, "PasswordReset", cancellationToken);
        return PasswordResult(result, AuthErrors.InvalidResetCode);
    }

    private async Task RevokeStaffStateForUserAsync(string userId, string reason, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var profileId = await database.StaffProfiles
            .Where(p => p.UserId == userId)
            .Select(p => (Guid?)p.Id)
            .SingleOrDefaultAsync(cancellationToken);
        if (profileId is null) return;

        await database.StaffSessions
            .Where(s => s.StaffProfileId == profileId.Value && s.RevokedAtUtc == null)
            .ExecuteUpdateAsync(updates => updates
                .SetProperty(s => s.RevokedAtUtc, now)
                .SetProperty(s => s.RevocationReason, reason), cancellationToken);

        await database.StaffMfaChallenges
            .Where(c => c.StaffProfileId == profileId.Value && c.ConsumedAtUtc == null && c.ExpiresAtUtc > now)
            .ExecuteUpdateAsync(updates => updates
                .SetProperty(c => c.ConsumedAtUtc, now), cancellationToken);
    }

    public async Task<Result<Unit>> AssignRoleAsync(string userId, string role, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var user = await users.FindByIdAsync(userId);
        if (user is null) return Result<Unit>.Failure(AuthErrors.UserNotFound);
        cancellationToken.ThrowIfCancellationRequested();
        var existing = await roles.FindByNameAsync(role);
        if (existing?.Name is not { } roleName) return Result<Unit>.Failure(AuthErrors.RoleNotFound);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var committed = false;
        try
        {
            var result = await users.AddToRoleAsync(user, roleName);
            if (HasError(result, nameof(IdentityErrorDescriber.UserAlreadyInRole))) return Result<Unit>.Success(Unit.Value);
            if (!result.Succeeded) return Result<Unit>.Failure(AuthErrors.Concurrency);

            // A previous session must authenticate again before it can acquire newly granted privileges.
            cancellationToken.ThrowIfCancellationRequested();
            if (!(await users.UpdateSecurityStampAsync(user)).Succeeded) return Result<Unit>.Failure(AuthErrors.Concurrency);

            await transaction.CommitAsync(cancellationToken);
            committed = true;
            return Result<Unit>.Success(Unit.Value);
        }
        catch (DbUpdateException exception) when (IdentityAccountCreation.IsUniqueViolation(exception))
        {
            return Result<Unit>.Failure(AuthErrors.Concurrency);
        }
        finally
        {
            if (!committed)
            {
                var assignment = database.ChangeTracker.Entries<IdentityUserRole<string>>().SingleOrDefault(entry =>
                    entry.Entity.UserId == user.Id && entry.Entity.RoleId == existing.Id);
                if (assignment is not null) assignment.State = EntityState.Detached;
                database.Entry(user).State = EntityState.Detached;
            }
        }
    }

    public async Task<Result<Unit>> RevokeAllSessionsAsync(string userId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var user = await users.FindByIdAsync(userId);
        if (user is null) return Result<Unit>.Failure(AuthErrors.UserNotFound);

        cancellationToken.ThrowIfCancellationRequested();
        var result = await users.UpdateSecurityStampAsync(user);
        return result.Succeeded
            ? Result<Unit>.Success(Unit.Value)
            : Result<Unit>.Failure(AuthErrors.Concurrency);
    }

    private async Task EnsureCustomerProfileAsync(string userId, string? fullName, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var exists = await database.CustomerProfiles.AsNoTracking().AnyAsync(p => p.UserId == userId, cancellationToken);
        if (exists) return;

        database.CustomerProfiles.Add(new CustomerProfile
        {
            UserId = userId,
            FullName = fullName,
            RegisteredAtUtc = now,
            Status = CustomerAccountStatus.Active,
            UpdatedAtUtc = now
        });

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (IdentityAccountCreation.IsUniqueViolation(ex))
        {
            database.ChangeTracker.Clear();
        }
    }

    private async Task<bool> IsCustomerSuspendedOrStaffOnlyAsync(string userId, CancellationToken cancellationToken)
    {
        var isSuspended = await database.CustomerProfiles
            .AsNoTracking()
            .AnyAsync(p => p.UserId == userId && p.Status == CustomerAccountStatus.Suspended, cancellationToken);
        if (isSuspended) return true;

        return await database.StaffProfiles
            .AsNoTracking()
            .AnyAsync(p => p.UserId == userId, cancellationToken);
    }

    private async Task<AuthUser> ToAuthUserAsync(IdentityUser user, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var assigned = await users.GetRolesAsync(user);
        return new AuthUser(user.Id, user.Email ?? string.Empty, assigned.Order(StringComparer.Ordinal).ToArray());
    }

    private void VerifyDummyPassword(string password)
    {
        var dummyHash = DummyHashes.GetValue(
            users.PasswordHasher,
            static hasher => hasher.HashPassword(UnknownUser, Guid.NewGuid().ToString("N")));
        users.PasswordHasher.VerifyHashedPassword(UnknownUser, dummyHash, password);
    }

    private static Result<Unit> PasswordResult(IdentityResult result, Error invalidProof)
    {
        if (result.Succeeded) return Result<Unit>.Success(Unit.Value);
        if (HasError(result, nameof(IdentityErrorDescriber.ConcurrencyFailure))) return Result<Unit>.Failure(AuthErrors.Concurrency);
        if (HasPasswordPolicyError(result)) return Result<Unit>.Failure(AuthErrors.InvalidPassword);
        return Result<Unit>.Failure(invalidProof);
    }

    private static bool HasPasswordPolicyError(IdentityResult result) =>
        result.Errors.Any(error => error.Code.StartsWith("Password", StringComparison.Ordinal) &&
                                   error.Code != nameof(IdentityErrorDescriber.PasswordMismatch));

    private static bool HasError(IdentityResult result, string code) => result.Errors.Any(error => error.Code == code);
}
