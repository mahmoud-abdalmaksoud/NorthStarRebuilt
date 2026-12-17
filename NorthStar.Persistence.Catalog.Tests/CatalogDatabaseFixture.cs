using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace NorthStar.Persistence.Catalog.Tests;

[CollectionDefinition(Name)]
public sealed class CatalogDatabaseCollection : ICollectionFixture<CatalogDatabaseFixture>
{
    public const string Name = "CatalogDatabase";
}

public sealed class CatalogDatabaseFixture : IAsyncLifetime
{
    private SqlServerTestDatabase? _database;
    private ServiceProvider? _applicationProvider;

    internal SqlServerTestDatabase Database =>
        _database ?? throw new InvalidOperationException("SQL Server test database is not initialized.");

    internal ServiceProvider ApplicationProvider =>
        _applicationProvider ?? throw new InvalidOperationException("Application service provider is not initialized.");

    public async Task InitializeAsync()
    {
        if (SqlServerTestDatabase.SkipReason is not null)
            return;

        _database = await SqlServerTestDatabase.CreateAsync();
        _applicationProvider = _database.CreateApplicationProvider();
    }

    internal async Task<SqlServerTestDatabase> ResetAndGetDatabaseAsync()
    {
        await Database.ResetDataAsync();
        return Database;
    }

    public async Task DisposeAsync()
    {
        if (_applicationProvider is not null)
        {
            await _applicationProvider.DisposeAsync();
            _applicationProvider = null;
        }

        if (_database is not null)
        {
            await _database.DisposeAsync();
            _database = null;
        }
    }
}
