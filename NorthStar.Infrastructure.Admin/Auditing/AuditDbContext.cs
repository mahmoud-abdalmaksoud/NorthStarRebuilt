using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace NorthStar.Infrastructure.Admin.Auditing;

public sealed class AuditEventRecord
{
    public Guid Id { get; set; }
    public DateTimeOffset OccurredAtUtc { get; set; }
    public string ActorId { get; set; } = string.Empty;
    public string? ActorDisplayName { get; set; }
    public string? StaffSessionId { get; set; }
    public string Action { get; set; } = string.Empty;
    public string EntityType { get; set; } = string.Empty;
    public string EntityId { get; set; } = string.Empty;
    public string Result { get; set; } = string.Empty;
    public string? Reason { get; set; }
    public string? BeforeJson { get; set; }
    public string? AfterJson { get; set; }
    public string? OperationId { get; set; }
    public string? CorrelationId { get; set; }
    public string? TraceId { get; set; }
}

public sealed class AuditDbContext(DbContextOptions<AuditDbContext> options) : DbContext(options)
{
    public DbSet<AuditEventRecord> AuditEvents => Set<AuditEventRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema("audit");

        modelBuilder.Entity<AuditEventRecord>(entity =>
        {
            entity.ToTable("AuditEvents");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.OccurredAtUtc).IsRequired();
            entity.Property(e => e.ActorId).HasMaxLength(128).IsRequired();
            entity.Property(e => e.ActorDisplayName).HasMaxLength(160);
            entity.Property(e => e.StaffSessionId).HasMaxLength(64);
            entity.Property(e => e.Action).HasMaxLength(120).IsRequired();
            entity.Property(e => e.EntityType).HasMaxLength(80).IsRequired();
            entity.Property(e => e.EntityId).HasMaxLength(128).IsRequired();
            entity.Property(e => e.Result).HasMaxLength(32).IsRequired();
            entity.Property(e => e.Reason).HasMaxLength(500);
            entity.Property(e => e.BeforeJson).HasMaxLength(8000);
            entity.Property(e => e.AfterJson).HasMaxLength(8000);
            entity.Property(e => e.OperationId).HasMaxLength(128);
            entity.Property(e => e.CorrelationId).HasMaxLength(128);
            entity.Property(e => e.TraceId).HasMaxLength(128);

            entity.HasIndex(e => e.OccurredAtUtc).IsDescending().HasDatabaseName("IX_AuditEvents_OccurredAtUtc");
            entity.HasIndex(e => new { e.ActorId, e.OccurredAtUtc }).IsDescending(false, true).HasDatabaseName("IX_AuditEvents_Actor_OccurredAt");
            entity.HasIndex(e => new { e.Action, e.OccurredAtUtc }).IsDescending(false, true).HasDatabaseName("IX_AuditEvents_Action_OccurredAt");
            entity.HasIndex(e => new { e.EntityType, e.EntityId, e.OccurredAtUtc }).IsDescending(false, false, true).HasDatabaseName("IX_AuditEvents_Entity_OccurredAt");
            entity.HasIndex(e => e.TraceId).HasFilter("[TraceId] IS NOT NULL").HasDatabaseName("IX_AuditEvents_TraceId");
            entity.HasIndex(e => e.OperationId).HasFilter("[OperationId] IS NOT NULL").HasDatabaseName("IX_AuditEvents_OperationId");
        });
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EnforceAppendOnly();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        EnforceAppendOnly();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void EnforceAppendOnly()
    {
        var mutated = ChangeTracker.Entries<AuditEventRecord>()
            .Any(e => e.State is EntityState.Modified or EntityState.Deleted);
        if (mutated)
            throw new InvalidOperationException("Audit events are append-only and cannot be modified or deleted through SaveChanges.");
    }
}

public sealed class AuditDbContextFactory : IDesignTimeDbContextFactory<AuditDbContext>
{
    public AuditDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Catalog")
            ?? "Server=(localdb)\\TestDB;Database=NorthStarClothingDev;Integrated Security=True;TrustServerCertificate=True";
        var options = new DbContextOptionsBuilder<AuditDbContext>();
        DependencyInjection.ConfigureAuditDatabase(options, connectionString);
        return new AuditDbContext(options.Options);
    }
}
