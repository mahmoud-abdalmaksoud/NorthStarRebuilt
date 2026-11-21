# Authentication database and provisioning

`AuthDbContext` uses the SQL Server database configured by `ConnectionStrings:Catalog`.
It owns the Identity tables in the `auth` schema and tracks migrations in
`dbo.__AuthMigrationsHistory`. Normal host startup leaves schema changes and role
provisioning to deployment.

Generate an idempotent deployment script from the repository root. The design-time
factory requires a connection setting to select the SQL Server provider. Script
generation can use a placeholder target because it does not open a connection.

```powershell
dotnet tool restore
$env:ConnectionStrings__Catalog = 'Server=unused;Database=AuthMigrationDesign;Integrated Security=True'
dotnet tool run dotnet-ef migrations script --idempotent --project NorthStar.Infrastructure.Auth --startup-project NorthStar.Infrastructure.Auth --context AuthDbContext
```

Apply the reviewed script to the intended database using a schema-management
identity. Replace the placeholder `ConnectionStrings__Catalog` value with the
intended database connection from your deployment configuration, then provision
the built-in roles. The command can be run again safely and exits after the
operation.

```powershell
dotnet run --project NorthStarRebuilt --no-launch-profile -- --provision-auth-roles
```

To create the first administrator, supply `NORTHSTAR_AUTH_ADMIN_EMAIL` and
`NORTHSTAR_AUTH_ADMIN_PASSWORD` through the provisioning process's environment.
Use an operator-controlled mailbox and inject the password from the deployment
secret provider. The command creates a new account and assigns `Admin` in one
transaction. An email already present in Identity is rejected.

```powershell
dotnet run --project NorthStarRebuilt --no-launch-profile -- --provision-auth-admin
```
