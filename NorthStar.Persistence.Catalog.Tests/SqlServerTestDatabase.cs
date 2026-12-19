using System.Collections.Concurrent;
using System.Text;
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
        if (!OperatingSystem.IsWindows())
            return false;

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
    private readonly ConcurrentDictionary<string, string> _resetScripts = new(StringComparer.OrdinalIgnoreCase);
    private bool _ownsDatabase;

    private const int ModelLockErrorNumber = 1807;
    private const int ClientTimeoutErrorNumber = -2;
    private const int WaitTimeoutErrorNumber = 258;
    private const int MaxCreateRetries = 12;
    private static readonly Lazy<Task> ProcessSqlSlot = new(AcquireProcessSqlSlotAsync);

    private static Task AcquireProcessSqlSlotAsync()
    {
        if (!OperatingSystem.IsWindows())
            return Task.CompletedTask;

        // Limit simultaneous heavy SQL Server testhost processes to avoid saturating LocalDB and RAM/swap
        // when MSBuild launches all test projects in parallel. Each testhost acquires at most one slot once
        // on a dedicated background thread (preserving Mutex thread affinity) and the OS kernel automatically
        // releases the slot on process exit or crash (zero deadlock, zero leaked slots).
        var configured = Environment.GetEnvironmentVariable("NORTHSTAR_TEST_MAX_SQL_PROCESSES");
        var maxSlots = int.TryParse(configured, out var parsed) && parsed is >= 1 and <= 16
            ? parsed
            : Math.Clamp(Environment.ProcessorCount / 2, 2, 3);

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSignal = new ManualResetEventSlim(false);
        var ownerThread = new Thread(() =>
        {
            var mutexes = new Mutex[maxSlots];
            var acquiredIndex = -1;
            try
            {
                for (var i = 0; i < maxSlots; i++)
                    mutexes[i] = new Mutex(false, $@"Local\NorthStar_SqlTestProcessSlot_{i}");

                try
                {
                    acquiredIndex = WaitHandle.WaitAny(mutexes);
                }
                catch (AbandonedMutexException ex)
                {
                    acquiredIndex = ex.MutexIndex;
                }

                tcs.TrySetResult();
                releaseSignal.Wait();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
            finally
            {
                if (acquiredIndex >= 0 && acquiredIndex < mutexes.Length)
                {
                    try { mutexes[acquiredIndex].ReleaseMutex(); }
                    catch (ApplicationException) { }
                }
                foreach (var mutex in mutexes)
                    mutex?.Dispose();
                releaseSignal.Dispose();
            }
        })
        {
            IsBackground = true,
            Name = "NorthStar.SqlTestSlotOwner"
        };

        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { releaseSignal.Set(); }
            catch (ObjectDisposedException) { }
        };

        ownerThread.Start();
        return tcs.Task;
    }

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
        settings.ConnectTimeout = Math.Max(settings.ConnectTimeout, 60);
        settings.PoolBlockingPeriod = PoolBlockingPeriod.NeverBlock;
        _masterConnectionString = settings.ConnectionString;
        settings.InitialCatalog = _databaseName;
        _connectionString = settings.ConnectionString;
    }

    internal static bool IsRequiredInEnvironment =>
        string.Equals(Environment.GetEnvironmentVariable("NORTHSTAR_REQUIRE_SQLSERVER"), "true", StringComparison.OrdinalIgnoreCase);

    internal static string? SkipReason =>
        IsRequiredInEnvironment || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NORTHSTAR_TEST_SQLSERVER")) || LocalDbAvailable.Value
            ? null
            : "SQL Server integration test unavailable: LocalDB cannot be opened. Set NORTHSTAR_TEST_SQLSERVER to a test server connection.";

    internal static async Task<SqlServerTestDatabase> CreateAsync(bool initializeSchema = true)
    {
        var database = new SqlServerTestDatabase();
        try
        {
            await CreateDatabaseWithRetryAsync(database._masterConnectionString, database._databaseName);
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

    internal static void EnsureHeavyProcessSlot() => ProcessSqlSlot.Value.GetAwaiter().GetResult();

    internal static async Task CreateDatabaseWithRetryAsync(string masterConnectionString, string databaseName)
    {
        await ProcessSqlSlot.Value;

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var connection = new SqlConnection(masterConnectionString);
                await connection.OpenAsync();
                await using var create = connection.CreateCommand();
                create.CommandTimeout = DatabaseDdlTimeoutSeconds;
                // The name is generated internally, never read from an external connection string.
                // Ephemeral test databases never need crash-recovery fsync durability across power loss;
                // DELAYED_DURABILITY = FORCED preserves 100% of SQL Server ACID/locking/isolation semantics
                // while eliminating WRITELOG NTFS flush storms under parallel LocalDB test execution.
                create.CommandText = $"""
                    CREATE DATABASE [{databaseName}];
                    ALTER DATABASE [{databaseName}] SET RECOVERY SIMPLE, DELAYED_DURABILITY = FORCED;
                    """;
                await create.ExecuteNonQueryAsync();
                return;
            }
            catch (SqlException ex) when (
                (ex.Number is ModelLockErrorNumber or ClientTimeoutErrorNumber or WaitTimeoutErrorNumber) &&
                attempt < MaxCreateRetries)
            {
                // Concurrent CREATE DATABASE calls contend for an exclusive lock on SQL Server's 'model' database.
                var delayMs = Math.Min(1000, 150 * attempt) + Random.Shared.Next(25, 150);
                await Task.Delay(delayMs);
            }
        }
    }

    internal async Task ResetSchemaAsync()
    {
        _resetScripts.Clear();
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandTimeout = DatabaseDdlTimeoutSeconds;
        command.CommandText = """
            DECLARE @sql NVARCHAR(MAX) = N'';
            SELECT @sql += N'ALTER TABLE ' + QUOTENAME(OBJECT_SCHEMA_NAME(parent_object_id)) + N'.' + QUOTENAME(OBJECT_NAME(parent_object_id))
                + N' DROP CONSTRAINT ' + QUOTENAME(name) + N';' + CHAR(10)
            FROM sys.foreign_keys;
            IF LEN(@sql) > 0 EXEC sp_executesql @sql;

            SET @sql = N'';
            SELECT @sql += N'DROP TABLE ' + QUOTENAME(s.name) + N'.' + QUOTENAME(t.name) + N';' + CHAR(10)
            FROM sys.tables t
            INNER JOIN sys.schemas s ON t.schema_id = s.schema_id
            WHERE t.is_ms_shipped = 0;
            IF LEN(@sql) > 0 EXEC sp_executesql @sql;

            SET @sql = N'';
            SELECT @sql += N'DROP SCHEMA ' + QUOTENAME(name) + N';' + CHAR(10)
            FROM sys.schemas
            WHERE principal_id = 1 AND name <> N'dbo';
            IF LEN(@sql) > 0 EXEC sp_executesql @sql;
            """;
        await command.ExecuteNonQueryAsync();
    }

    internal async Task ResetDataAsync(params string[] preservedTables)
    {
        var cacheKey = preservedTables.Length == 0
            ? string.Empty
            : string.Join("|", preservedTables.OrderBy(static t => t, StringComparer.OrdinalIgnoreCase));

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        if (!_resetScripts.TryGetValue(cacheKey, out var script))
        {
            script = await BuildResetScriptAsync(connection, preservedTables);
            _resetScripts[cacheKey] = script;
        }

        if (string.IsNullOrEmpty(script))
            return;

        await using var command = connection.CreateCommand();
        command.CommandTimeout = DatabaseDdlTimeoutSeconds;
        command.CommandText = script;
        await command.ExecuteNonQueryAsync();
    }

    internal static async Task<string> BuildResetScriptAsync(SqlConnection openConnection, IReadOnlyCollection<string> preservedTables)
    {
        var preserved = new HashSet<string>(preservedTables, StringComparer.OrdinalIgnoreCase);
        var tables = new Dictionary<int, (string Schema, string Name)>();

        await using (var discover = openConnection.CreateCommand())
        {
            discover.CommandTimeout = DatabaseDdlTimeoutSeconds;
            discover.CommandText = """
                SELECT t.object_id, s.name, t.name
                FROM sys.tables t
                INNER JOIN sys.schemas s ON t.schema_id = s.schema_id
                WHERE t.is_ms_shipped = 0
                  AND t.name NOT LIKE '%MigrationsHistory%'
                ORDER BY s.name, t.name;
                """;
            await using var reader = await discover.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var objectId = reader.GetInt32(0);
                var schema = reader.GetString(1);
                var name = reader.GetString(2);
                var fullName = $"{schema}.{name}";
                if (preserved.Contains(fullName) || preserved.Contains(name))
                    continue;
                tables[objectId] = (schema, name);
            }
        }

        if (tables.Count == 0)
            return string.Empty;

        // Discover foreign-key graph to compute a pure DML topological delete order (zero ALTER TABLE DDL / Sch-M locks).
        var parentsByChild = tables.Keys.ToDictionary(static id => id, static _ => new HashSet<int>());
        var inDegree = tables.Keys.ToDictionary(static id => id, static _ => 0);
        var selfRefColumns = new Dictionary<int, List<string>>();

        await using (var fkCmd = openConnection.CreateCommand())
        {
            fkCmd.CommandTimeout = DatabaseDdlTimeoutSeconds;
            fkCmd.CommandText = """
                SELECT fk.parent_object_id, fk.referenced_object_id, c.name
                FROM sys.foreign_keys fk
                INNER JOIN sys.foreign_key_columns fkc ON fk.object_id = fkc.constraint_object_id
                INNER JOIN sys.columns c ON fkc.parent_object_id = c.object_id AND fkc.parent_column_id = c.column_id;
                """;
            await using var reader = await fkCmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var childId = reader.GetInt32(0);
                var parentId = reader.GetInt32(1);
                var colName = reader.GetString(2);

                if (!tables.ContainsKey(childId))
                    continue;

                if (childId == parentId)
                {
                    if (!selfRefColumns.TryGetValue(childId, out var cols))
                    {
                        cols = [];
                        selfRefColumns[childId] = cols;
                    }
                    if (!cols.Contains(colName, StringComparer.OrdinalIgnoreCase))
                        cols.Add(colName);
                    continue;
                }

                if (tables.ContainsKey(parentId) && parentsByChild[childId].Add(parentId))
                {
                    inDegree[parentId]++;
                }
            }
        }

        var ordered = new List<int>(tables.Count);
        var queue = new Queue<int>(inDegree.Where(static kv => kv.Value == 0).Select(static kv => kv.Key));
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            ordered.Add(current);
            foreach (var parentId in parentsByChild[current])
            {
                if (--inDegree[parentId] == 0)
                    queue.Enqueue(parentId);
            }
        }

        var cyclic = tables.Keys.Where(id => inDegree[id] > 0).ToList();

        var sb = new StringBuilder();
        sb.AppendLine("SET NOCOUNT ON;");
        sb.AppendLine("SET XACT_ABORT ON;");
        sb.AppendLine("BEGIN TRANSACTION;");

        foreach (var id in ordered)
        {
            var (schema, name) = tables[id];
            var qualified = $"[{schema}].[{name}]";
            if (selfRefColumns.TryGetValue(id, out var cols))
            {
                foreach (var col in cols)
                {
                    sb.Append("IF EXISTS (SELECT 1 FROM ").Append(qualified)
                        .Append(" WHERE [").Append(col).Append("] IS NOT NULL) UPDATE ").Append(qualified)
                        .Append(" SET [").Append(col).AppendLine("] = NULL;");
                }
            }
            sb.Append("IF EXISTS (SELECT 1 FROM ").Append(qualified)
                .Append(") DELETE FROM ").Append(qualified).AppendLine(";");
        }

        if (cyclic.Count > 0)
        {
            foreach (var id in cyclic)
            {
                var (schema, name) = tables[id];
                sb.Append("ALTER TABLE [").Append(schema).Append("].[").Append(name).AppendLine("] NOCHECK CONSTRAINT ALL;");
            }
            foreach (var id in cyclic)
            {
                var (schema, name) = tables[id];
                var qualified = $"[{schema}].[{name}]";
                sb.Append("IF EXISTS (SELECT 1 FROM ").Append(qualified)
                    .Append(") DELETE FROM ").Append(qualified).AppendLine(";");
            }
            foreach (var id in cyclic)
            {
                var (schema, name) = tables[id];
                sb.Append("ALTER TABLE [").Append(schema).Append("].[").Append(name).AppendLine("] WITH CHECK CHECK CONSTRAINT ALL;");
            }
        }

        sb.AppendLine("COMMIT TRANSACTION;");
        return sb.ToString();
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

        await using (var poolConn = new SqlConnection(_connectionString))
        {
            SqlConnection.ClearPool(poolConn);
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

public sealed class ReusableSqlDatabaseFixture : IAsyncLifetime
{
    private SqlServerTestDatabase? _database;

    internal SqlServerTestDatabase Database =>
        _database ?? throw new InvalidOperationException("SQL Server test database is not initialized.");

    public async Task InitializeAsync()
    {
        if (SqlServerTestDatabase.SkipReason is not null)
            return;

        _database = await SqlServerTestDatabase.CreateAsync(initializeSchema: false);
    }

    internal async Task<SqlServerTestDatabase> GetCleanEmptyDatabaseAsync()
    {
        await Database.ResetSchemaAsync();
        return Database;
    }

    internal async Task<SqlServerTestDatabase> GetCleanCatalogDatabaseAsync()
    {
        await Database.ResetSchemaAsync();
        await using var context = Database.CreateContext();
        await context.Database.EnsureCreatedAsync();
        return Database;
    }

    public async Task DisposeAsync()
    {
        if (_database is not null)
            await _database.DisposeAsync();
    }
}
