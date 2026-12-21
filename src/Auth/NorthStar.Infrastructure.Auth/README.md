# Authentication configuration and provisioning

## JWT access tokens

The API validates `Jwt:Issuer`, `Jwt:Audience`, `Jwt:SecretKey`, and
`Jwt:AccessTokenExpirationMinutes` at startup. The configured lifetime defaults to
15 minutes and accepts 1 to 60 minutes. Set `Jwt__SecretKey` through your deployment's
secret provider. Generate at least 32 cryptographically random bytes and encode them
as Base64 for the HS256 signing key. Use a different key in each environment.

For local development, generate and save the key through ASP.NET Core user secrets.
Run this once from the repository root before starting the rebuilt API.

```powershell
$jwtSigningBytes = New-Object byte[] 32
$jwtRandom = [System.Security.Cryptography.RandomNumberGenerator]::Create()
try { $jwtRandom.GetBytes($jwtSigningBytes) } finally { $jwtRandom.Dispose() }
@{ 'Jwt:SecretKey' = [Convert]::ToBase64String($jwtSigningBytes) } |
    ConvertTo-Json -Compress | dotnet user-secrets set --project NorthStarRebuilt
```

## Refresh token sessions

Set `RefreshTokens:LifetimeDays` (or `RefreshTokens__LifetimeDays`) to a value
from 1 to 90 days. The default is 30 days from initial issuance. Rotation keeps
the original session expiration. SQL Server stores the SHA-256 hash of each
opaque token and a separate session record with its user and expiration.

Each successful rotation consumes one token and stores the hash of its
replacement in a single transaction. Reusing a consumed token revokes its
session, including the replacement. Clients should serialize refresh requests
for the same session. Logout revokes the caller's matching session. A password
change, password reset, or new role assignment changes the Identity security
stamp so existing sessions require a fresh sign-in.

## Identity database and provisioning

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

## Password reset email

The password reset use case requires an `IPasswordResetEmailSender` backed by a
delivery queue or email provider. Register the provider adapter in the host DI
container. The built-in registration reports email delivery as unavailable.
Once an adapter is configured, known and unknown addresses receive the same
successful acknowledgement. The adapter queues codes for existing accounts.

Identity reset codes expire after one hour and become invalid after a successful
password change or reset. For deployment across multiple instances, share a durable,
protected ASP.NET Core Data Protection key ring across the instances.
