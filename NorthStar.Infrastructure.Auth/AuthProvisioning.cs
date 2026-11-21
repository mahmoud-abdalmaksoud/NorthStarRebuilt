using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Auth;

namespace NorthStar.Infrastructure.Auth;

public sealed class AuthProvisioning(AuthDbContext database, UserManager<IdentityUser> users, RoleManager<IdentityRole> roles)
{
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
