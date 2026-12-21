using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace NorthStar.Infrastructure.Auth;

internal static class IdentityAccountCreation
{
    internal static IdentityUser NewUser(string email)
    {
        var user = new IdentityUser { Email = email };
        user.UserName = user.Id;
        return user;
    }

    internal static async Task<IdentityResult> CreateWithRoleAsync(AuthDbContext database, UserManager<IdentityUser> users,
        IdentityUser user, string? password, string role, CancellationToken cancellationToken, UserLoginInfo? login = null)
    {
        var normalizedRole = users.NormalizeName(role);
        var roleId = await database.Roles.AsNoTracking()
            .Where(entity => entity.NormalizedName == normalizedRole)
            .Select(entity => entity.Id)
            .SingleOrDefaultAsync(cancellationToken);
        if (roleId is null)
            return IdentityResult.Failed(new IdentityError { Code = "RoleNotFound" });

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var committed = false;
        try
        {
            IdentityResult result;
            try
            {
                result = password is null ? await users.CreateAsync(user) : await users.CreateAsync(user, password);
            }
            catch (DbUpdateException exception) when (IsUniqueViolation(exception))
            {
                return IdentityResult.Failed(new IdentityError { Code = nameof(IdentityErrorDescriber.DuplicateEmail) });
            }

            if (!result.Succeeded) return result;
            cancellationToken.ThrowIfCancellationRequested();

            // Persist role and external login directly instead of calling UserManager.AddToRoleAsync/AddLoginAsync,
            // which call UpdateUserAsync -> UserValidator -> SELECT on auth.AspNetUsers while holding X locks from INSERT
            // and deadlock under SQL Server READ COMMITTED during concurrent registrations.
            database.UserRoles.Add(new IdentityUserRole<string> { UserId = user.Id, RoleId = roleId });
            if (login is not null)
            {
                database.UserLogins.Add(new IdentityUserLogin<string>
                {
                    UserId = user.Id,
                    LoginProvider = login.LoginProvider,
                    ProviderKey = login.ProviderKey,
                    ProviderDisplayName = login.ProviderDisplayName
                });
            }

            try
            {
                await database.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (login is not null && IsUniqueViolation(exception))
            {
                return IdentityResult.Failed(new IdentityErrorDescriber().LoginAlreadyAssociated());
            }

            await transaction.CommitAsync(cancellationToken);
            committed = true;
            return IdentityResult.Success;
        }
        finally
        {
            if (!committed)
            {
                foreach (var link in database.ChangeTracker.Entries<IdentityUserRole<string>>()
                             .Where(entry => entry.Entity.UserId == user.Id).ToArray())
                    link.State = EntityState.Detached;
                foreach (var link in database.ChangeTracker.Entries<IdentityUserLogin<string>>()
                             .Where(entry => entry.Entity.UserId == user.Id).ToArray())
                    link.State = EntityState.Detached;
                database.Entry(user).State = EntityState.Detached;
            }
        }
    }

    internal static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is SqlException { Number: 2601 or 2627 };
}
