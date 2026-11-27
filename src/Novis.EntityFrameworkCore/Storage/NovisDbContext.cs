using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

using Novis.Storage;

namespace Novis.EntityFrameworkCore.Storage;

/// <summary>
/// Novis's own context: its tables in their own schema (<c>novis</c>), with its own migrations and
/// migrations history table, so it never touches the host's model or migrations. One subclass per
/// supported provider, in that provider's package (Novis.EntityFrameworkCore.SqlServer and so on),
/// carries that provider's migrations and the little SQL that differs.
/// </summary>
internal abstract class NovisDbContext(DbContextOptions options) : DbContext(options)
{
    /// <summary>The schema on providers that have schemas.</summary>
    public const string Schema = "novis";

    /// <summary>The migrations history table, kept apart from the host's own.</summary>
    public const string MigrationsHistoryTable = "__NovisMigrationsHistory";

    // Lengths of the identifier columns; long enough for a type name or "host:pid".
    private const int NameLength = 200;

    public DbSet<JobRow> Jobs => Set<JobRow>();

    public DbSet<RunRow> Runs => Set<RunRow>();

    public DbSet<EventRow> Events => Set<EventRow>();

    public DbSet<OutputRow> Output => Set<OutputRow>();

    public DbSet<HistoryRow> History => Set<HistoryRow>();

    public DbSet<ServerRow> Servers => Set<ServerRow>();

    public DbSet<CounterRow> Counters => Set<CounterRow>();

    /// <summary>The schema of the tables, or <see langword="null"/> where the provider has none.</summary>
    protected internal virtual string? TableSchema => Schema;

    /// <summary>Prefixes table names, where there is no schema to keep them apart from the host's.</summary>
    protected internal virtual string TablePrefix => "";

    /// <summary>The filter of the unique index that allows one exclusive run per job.</summary>
    protected internal abstract string ExclusiveRunFilter { get; }

    /// <summary>
    /// The collation of name columns, so names compare and sort ordinally (case-sensitive), as
    /// they do in the in-memory store; <see langword="null"/> where that is already the default.
    /// </summary>
    protected internal virtual string? NameCollation => null;

    /// <summary>
    /// Locks and returns up to <see cref="RunClaimRequest.MaxCount"/> claimable runs, oldest first,
    /// skipping runs another transaction holds. Called inside the claiming transaction; the rows
    /// come back tracked so the caller can mark them running.
    /// </summary>
    public abstract Task<List<RunRow>> LockClaimableRunsAsync(RunClaimRequest request, CancellationToken cancellationToken);

    /// <summary>Prepares the database before migrating (settings that can't run inside a migration).</summary>
    public virtual Task PrepareDatabaseAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Instants are stored in UTC as the provider's date-time type, so they compare and sort in
        // the database on every provider (SQLite can't order DateTimeOffset).
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcDateTimeConverter>();

        // Durations as ticks: SQL Server's time type stops at 24 hours.
        configurationBuilder.Properties<TimeSpan>().HaveConversion<long>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<JobRow>(job =>
        {
            Table(job, "Jobs");
            job.HasKey(j => j.Name);
            Name(job.Property(j => j.Name));
            Name(job.Property(j => j.Queue));
            job.Property(j => j.Cron).HasMaxLength(NameLength);
            job.Property(j => j.TimeZoneId).HasMaxLength(NameLength);
            job.Property(j => j.JobType).HasMaxLength(1000);
            job.Property(j => j.OverrideCron).HasMaxLength(NameLength);
            job.Property(j => j.OverrideTimeZoneId).HasMaxLength(NameLength);
            job.HasIndex(j => j.NextRunAt).HasDatabaseName("IX_Jobs_NextRunAt");
        });

        modelBuilder.Entity<RunRow>(run =>
        {
            Table(run, "Runs");
            run.HasKey(r => r.Id);
            Name(run.Property(r => r.JobName));
            Name(run.Property(r => r.Queue));
            run.Property(r => r.WorkerId).HasMaxLength(NameLength);

            // Claiming: pending runs that are due, oldest first.
            run.HasIndex(r => new { r.Status, r.DueAt, r.EnqueuedAt }).HasDatabaseName("IX_Runs_Claim");

            // Lease recovery: running runs by lease expiry.
            run.HasIndex(r => new { r.Status, r.LeaseExpiresAt }).HasDatabaseName("IX_Runs_Lease");

            // Active runs of a job, and the overlap check.
            run.HasIndex(r => r.JobName).HasDatabaseName("IX_Runs_JobName");

            // No self-overlap, enforced by the database: one exclusive run per job.
            run.HasIndex(r => r.JobName, "UX_Runs_ExclusiveJob").IsUnique().HasFilter(ExclusiveRunFilter);
        });

        modelBuilder.Entity<EventRow>(e =>
        {
            Table(e, "Events");
            e.HasKey(x => x.Position);
            e.Property(x => x.Position).ValueGeneratedNever();
            Name(e.Property(x => x.JobName), required: false);
            e.Property(x => x.WorkerId).HasMaxLength(NameLength);
            e.HasIndex(x => x.Timestamp).HasDatabaseName("IX_Events_Timestamp");
        });

        modelBuilder.Entity<OutputRow>(o =>
        {
            Table(o, "RunOutput");
            o.HasKey(x => x.Sequence);
            o.Property(x => x.Sequence).ValueGeneratedOnAdd();
            o.Property(x => x.Category).HasMaxLength(1000);
            o.HasIndex(x => new { x.RunId, x.Sequence }).HasDatabaseName("IX_RunOutput_Run");
            o.HasIndex(x => x.Timestamp).HasDatabaseName("IX_RunOutput_Timestamp");
        });

        modelBuilder.Entity<HistoryRow>(h =>
        {
            Table(h, "History");
            h.HasKey(x => x.Id);
            h.Property(x => x.Id).ValueGeneratedOnAdd();
            Name(h.Property(x => x.JobName));
            Name(h.Property(x => x.Queue));
            h.Property(x => x.WorkerId).HasMaxLength(NameLength);
            h.Property(x => x.ErrorType).HasMaxLength(1000);
            h.HasIndex(x => new { x.RunId, x.Attempt }).IsUnique().HasDatabaseName("UX_History_RunAttempt");

            // Paging newest first, overall and per job (which also serves the latest record per job).
            h.HasIndex(x => new { x.CompletedAt, x.Id }).HasDatabaseName("IX_History_Completed");
            h.HasIndex(x => new { x.JobName, x.CompletedAt, x.Id }).HasDatabaseName("IX_History_Job");
        });

        modelBuilder.Entity<ServerRow>(s =>
        {
            Table(s, "Servers");
            s.HasKey(x => x.Id);
            Name(s.Property(x => x.Id));
            s.Property(x => x.HostName).HasMaxLength(NameLength);
        });

        modelBuilder.Entity<CounterRow>(c =>
        {
            Table(c, "Counters");
            c.HasKey(x => x.Name);
            c.Property(x => x.Name).HasMaxLength(50);
            c.HasData(new CounterRow { Name = CounterRow.Events, Value = 0 });
        });
    }

    private void Table<T>(EntityTypeBuilder<T> entity, string name)
        where T : class =>
        entity.ToTable(TablePrefix + name, TableSchema);

    private void Name(PropertyBuilder property, bool required = true)
    {
        // Ordinal in EF Core's change tracker too (SQL Server's provider compares keys case-insensitively).
        property.HasMaxLength(NameLength).IsRequired(required);
        property.Metadata.SetValueComparer(OrdinalComparer);
        if (NameCollation is not null)
        {
            property.UseCollation(NameCollation);
        }
    }

    private static readonly ValueComparer<string?> OrdinalComparer = new(
        (a, b) => string.Equals(a, b, StringComparison.Ordinal),
        v => v == null ? 0 : v.GetHashCode(StringComparison.Ordinal),
        v => v);

    /// <summary>Stores a <see cref="DateTimeOffset"/> as a UTC <see cref="DateTime"/>.</summary>
    private sealed class UtcDateTimeConverter() : ValueConverter<DateTimeOffset, DateTime>(
        v => v.UtcDateTime,
        v => new DateTimeOffset(DateTime.SpecifyKind(v, DateTimeKind.Utc)));
}
