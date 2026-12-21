using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace NorthStarRebuilt.Logging.Persistence;

internal sealed class ApplicationLogConfiguration : IEntityTypeConfiguration<ApplicationLog>
{
    public const string TableName = "ApplicationLogs";
    public const string SchemaName = "dbo";

    public void Configure(EntityTypeBuilder<ApplicationLog> builder)
    {
        builder.ToTable(TableName, SchemaName);

        builder.HasKey(log => log.Id);
        builder.Property(log => log.Id)
            .HasColumnType("bigint")
            .UseIdentityColumn();

        builder.Property(log => log.Timestamp)
            .HasColumnType("datetime2(7)")
            .IsRequired();

        builder.Property(log => log.Level)
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(log => log.Message)
            .HasColumnType("nvarchar(max)");

        builder.Property(log => log.MessageTemplate)
            .HasColumnType("nvarchar(max)");

        builder.Property(log => log.Exception)
            .HasColumnType("nvarchar(max)");

        builder.Property(log => log.SourceContext)
            .HasMaxLength(256);

        builder.Property(log => log.Application)
            .HasMaxLength(128);

        builder.Property(log => log.Environment)
            .HasMaxLength(64);

        builder.Property(log => log.MachineName)
            .HasMaxLength(128);

        builder.Property(log => log.ThreadId)
            .HasColumnType("int");

        builder.Property(log => log.UserId)
            .HasMaxLength(128);

        builder.Property(log => log.CorrelationId)
            .HasMaxLength(128);

        builder.Property(log => log.TraceId)
            .HasMaxLength(64);

        builder.Property(log => log.RequestPath)
            .HasMaxLength(512);

        builder.Property(log => log.RequestMethod)
            .HasMaxLength(16);

        builder.Property(log => log.StatusCode)
            .HasColumnType("int");

        builder.Property(log => log.ElapsedMilliseconds)
            .HasColumnType("float");

        builder.Property(log => log.Properties)
            .HasColumnType("nvarchar(max)");

        builder.HasIndex(log => log.Timestamp)
            .HasDatabaseName("IX_ApplicationLogs_Timestamp");

        builder.HasIndex(log => log.Level)
            .HasDatabaseName("IX_ApplicationLogs_Level");

        builder.HasIndex(log => log.CorrelationId)
            .HasDatabaseName("IX_ApplicationLogs_CorrelationId");

        builder.HasIndex(log => log.UserId)
            .HasDatabaseName("IX_ApplicationLogs_UserId");
    }
}
