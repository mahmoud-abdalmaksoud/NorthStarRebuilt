using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace NorthStarRebuilt.Logging.Persistence;

public sealed class LoggingDbContext(DbContextOptions<LoggingDbContext> options) : DbContext(options)
{
    public const string MigrationsHistoryTableName = "__LoggingMigrationsHistory";

    public DbSet<ApplicationLog> ApplicationLogs => Set<ApplicationLog>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfiguration(new ApplicationLogConfiguration());
    }

    public static void ConfigureSqlServer(SqlServerDbContextOptionsBuilder options) =>
        options.MigrationsAssembly(typeof(LoggingDbContext).Assembly.GetName().Name)
            .MigrationsHistoryTable(MigrationsHistoryTableName, ApplicationLogConfiguration.SchemaName);
}
