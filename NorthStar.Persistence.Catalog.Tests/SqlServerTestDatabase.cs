using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Catalog;
using Xunit;

namespace NorthStar.Persistence.Catalog.Tests;

internal sealed class SqlServerTestDatabase : IAsyncDisposable
{
    private const string DatabasePrefix = "NorthStarCatalogTests_";
    // Database creation/removal can outlast SqlClient's 30-second default on LocalDB.
    // This affects fixture DDL only, not application command/query timeouts.
    private const int DatabaseDdlTimeoutSeconds = 120;
    private const string LocalDbProbeConnection =
        "Server=(localdb)\\MSSQLLocalDB;Database=master;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=10";
    private const string LocalDbConnection =
        "Server=(localdb)\\MSSQLLocalDB;Database=master;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=60";

    private static readonly Lazy<bool> LocalDbAvailable = new(() =>
    {
        try
        {
            using var connection = new SqlConnection(LocalDbProbeConnection);
            connection.Open();
            return true;
        }
        catch (Exception exception) when (exception is SqlException or InvalidOperationException or PlatformNotSupportedException)
        {
            return false;
        }
    });

    private readonly string _databaseName = DatabasePrefix + Guid.NewGuid().ToString("N");
    private readonly string _masterConnectionString;
    private readonly string _connectionString;
    private bool _ownsDatabase;

    internal string ConnectionString => _connectionString;

    private SqlServerTestDatabase()
    {
        var supplied = Environment.GetEnvironmentVariable("NORTHSTAR_TEST_SQLSERVER");
        var settings = new SqlConnectionStringBuilder(string.IsNullOrWhiteSpace(supplied) ? LocalDbConnection : supplied);
        if (!string.IsNullOrEmpty(settings.AttachDBFilename))
        {
            throw new ArgumentException("Test connections must not specify AttachDbFilename.");
        }

        settings.InitialCatalog = "master";
        _masterConnectionString = settings.ConnectionString;
        settings.InitialCatalog = _databaseName;
        _connectionString = settings.ConnectionString;
    }

    internal static string? SkipReason =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NORTHSTAR_TEST_SQLSERVER")) || LocalDbAvailable.Value
            ? null
            : "SQL Server integration test unavailable: LocalDB cannot be opened. Set NORTHSTAR_TEST_SQLSERVER to a test server connection.";

    internal static async Task<SqlServerTestDatabase> CreateAsync(bool initializeSchema = true)
    {
        var database = new SqlServerTestDatabase();
        try
        {
            await using var connection = new SqlConnection(database._masterConnectionString);
            await connection.OpenAsync();
            await using var create = connection.CreateCommand();
            create.CommandTimeout = DatabaseDdlTimeoutSeconds;
            // The name is generated here, never read from an external connection string.
            create.CommandText = $"CREATE DATABASE [{database._databaseName}]";
            await create.ExecuteNonQueryAsync();
            database._ownsDatabase = true;

            if (initializeSchema)
            {
                await using var context = database.CreateContext();
                await context.Database.EnsureCreatedAsync();
            }
            return database;
        }
        catch
        {
            await database.DisposeAsync();
            throw;
        }
    }

    internal CatalogDbContext CreateContext() => new(
        new DbContextOptionsBuilder<CatalogDbContext>().UseSqlServer(_connectionString).Options);

    internal ServiceProvider CreateApplicationProvider()
    {
        var services = new ServiceCollection();
        services.AddCatalogApplication();
        services.AddCatalogPersistence(_connectionString);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    public async ValueTask DisposeAsync()
    {
        if (!_ownsDatabase) return;
        if (!_databaseName.StartsWith(DatabasePrefix, StringComparison.Ordinal) ||
            new SqlConnectionStringBuilder(_connectionString).InitialCatalog != _databaseName)
        {
            throw new InvalidOperationException("Refusing to delete a database not owned by this test.");
        }

        await using var connection = new SqlConnection(_masterConnectionString);
        await connection.OpenAsync();
        await using var drop = connection.CreateCommand();
        drop.CommandTimeout = DatabaseDdlTimeoutSeconds;
        drop.CommandText = $"ALTER DATABASE [{_databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_databaseName}]";
        await drop.ExecuteNonQueryAsync();
        _ownsDatabase = false;
    }
}

public sealed class SqlServerFactAttribute : FactAttribute
{
    public SqlServerFactAttribute() => Skip = SqlServerTestDatabase.SkipReason;
}

public sealed class SqlServerTheoryAttribute : TheoryAttribute
{
    public SqlServerTheoryAttribute() => Skip = SqlServerTestDatabase.SkipReason;
}
