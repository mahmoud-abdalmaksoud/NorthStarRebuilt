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
            result = await users.AddToRoleAsync(user, role);
            if (!result.Succeeded) return result;

            if (login is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    result = await users.AddLoginAsync(user, login);
                }
                catch (DbUpdateException exception) when (IsUniqueViolation(exception))
                {
                    return IdentityResult.Failed(new IdentityErrorDescriber().LoginAlreadyAssociated());
                }
                if (!result.Succeeded) return result;
            }

            await transaction.CommitAsync(cancellationToken);
            committed = true;
            return result;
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
