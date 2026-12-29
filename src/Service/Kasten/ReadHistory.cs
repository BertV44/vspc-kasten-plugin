using Microsoft.EntityFrameworkCore;
using Veeam.VSPC.Plugin.SDK.Data;

namespace VspcKastenPlugin.Kasten;

/// <summary>
/// One read of one cluster, as the history keeps it: counts and names only. No token, no policy or
/// application name, no error text.
/// </summary>
public sealed class ReadRecord
{
    public long Id { get; set; }

    public Guid ClusterId { get; set; }

    public DateTimeOffset ReadAt { get; set; }

    public HealthState Health { get; set; }

    /// <summary>The <see cref="HealthReason"/> names of the read, in the order of the health rules.</summary>
    public IReadOnlyList<HealthReason> Reasons { get; set; } = [];

    // Counts of the actions window per kind and state. Null when the actions of that kind could not be read.
    public int? RunFailed { get; set; }
    public int? RunCompleted { get; set; }
    public int? RunSkipped { get; set; }
    public int? BackupFailed { get; set; }
    public int? BackupCompleted { get; set; }
    public int? BackupSkipped { get; set; }
    public int? ExportFailed { get; set; }
    public int? ExportCompleted { get; set; }
    public int? ExportSkipped { get; set; }

    /// <summary>Null when the policies could not be read.</summary>
    public int? PolicyCount { get; set; }

    public int? PausedPolicyCount { get; set; }

    public string? K10Version { get; set; }

    /// <summary>True when a section of the read had an error (including a cluster that could not be read at all).</summary>
    public bool HadSectionErrors { get; set; }

    /// <summary>Failed actions over the three kinds, or null when no kind could be read.</summary>
    public int? FailedTotal => Sum(RunFailed, BackupFailed, ExportFailed);

    public int? CompletedTotal => Sum(RunCompleted, BackupCompleted, ExportCompleted);

    private static int? Sum(params int?[] values) => values.All(value => value is null) ? null : values.Sum();

    /// <summary>The record of a read. <paramref name="health"/> is the evaluation of the same read.</summary>
    public static ReadRecord From(ClusterStatus status, ClusterHealth health)
    {
        int? Count(string kind, string state) =>
            status.Actions.FirstOrDefault(summary => summary.Kind == kind)?.ByState is { } byState
                ? byState.GetValueOrDefault(state)
                : null;

        var errors = new[] { status.Policies.Error, status.Profiles.Error, status.Report.Error }
            .Concat(status.Actions.Select(actions => actions.Error))
            .Append(status.RestorePoints?.Error);
        return new ReadRecord
        {
            ClusterId = status.Id,
            ReadAt = status.CheckedAt,
            Health = health.State,
            Reasons = health.Reasons,
            RunFailed = Count("run", "Failed"),
            RunCompleted = Count("run", "Complete"),
            RunSkipped = Count("run", "Skipped"),
            BackupFailed = Count("backup", "Failed"),
            BackupCompleted = Count("backup", "Complete"),
            BackupSkipped = Count("backup", "Skipped"),
            ExportFailed = Count("export", "Failed"),
            ExportCompleted = Count("export", "Complete"),
            ExportSkipped = Count("export", "Skipped"),
            PolicyCount = status.Policies.Items?.Count,
            PausedPolicyCount = status.Policies.Items?.Count(policy => policy.Paused),
            K10Version = status.Report.Latest?.K10Version is { Length: > 0 } version ? Truncate(version, MaxVersionLength) : null,
            HadSectionErrors = errors.Any(error => error is not null),
        };
    }

    public const int MaxVersionLength = 64;

    private static string Truncate(string value, int length) => value.Length <= length ? value : value[..length];
}

/// <summary>
/// The plugin-local SQLite file of the read history. It is not a configuration part and not in the
/// backup: it is history, and the reads fill it again.
/// </summary>
public sealed class ReadHistoryDbContext(DbContextOptions<ReadHistoryDbContext> options) : DbContext(options)
{
    public const string FileName = "kasten-history.db";

    public DbSet<ReadRecord> Reads => Set<ReadRecord>();

    /// <summary>SQLite cannot sort or compare a DateTimeOffset; this stores it as UTC text that sorts.</summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder builder) =>
        builder.UseUtcTextDateTimeOffset();

    protected override void OnModelCreating(ModelBuilder builder) =>
        builder.Entity<ReadRecord>(entity =>
        {
            entity.ToTable("Reads");
            entity.HasKey(read => read.Id);
            entity.Ignore(read => read.FailedTotal).Ignore(read => read.CompletedTotal);

            entity.Property(read => read.Health)
                .HasConversion(state => HistoryNames.ToStored(state), stored => HistoryNames.ParseHealth(stored))
                .HasMaxLength(16);
            entity.Property(read => read.Reasons)
                .HasConversion(reasons => HistoryNames.ToStored(reasons), stored => HistoryNames.ParseReasons(stored))
                .Metadata.SetValueComparer(new Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<IReadOnlyList<HealthReason>>(
                    (left, right) => left!.SequenceEqual(right!),
                    list => list.Aggregate(0, (hash, reason) => HashCode.Combine(hash, reason)),
                    list => list.ToList()));
            entity.Property(read => read.Reasons).HasMaxLength(512);
            entity.Property(read => read.K10Version).HasMaxLength(ReadRecord.MaxVersionLength);

            // The trend reads one cluster over a time range; the retention prune reads a time range of all
            // clusters. The id comes last: it breaks ties in index order.
            entity.HasIndex(read => new { read.ClusterId, read.ReadAt, read.Id });
            entity.HasIndex(read => new { read.ReadAt, read.Id });
        });
}

/// <summary>
/// What is on disk for an enum is written by hand, a case per member, and a value that is not known
/// throws: renaming a member cannot change a stored row, and a file written by a newer build fails
/// loudly instead of being misread.
/// </summary>
public static class HistoryNames
{
    public static string ToStored(HealthState state) => state switch
    {
        HealthState.Unknown => "unknown",
        HealthState.Healthy => "healthy",
        HealthState.Warning => "warning",
        HealthState.Critical => "critical",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown health state."),
    };

    public static HealthState ParseHealth(string stored) => stored switch
    {
        "unknown" => HealthState.Unknown,
        "healthy" => HealthState.Healthy,
        "warning" => HealthState.Warning,
        "critical" => HealthState.Critical,
        _ => throw new FormatException($"Unknown stored health state '{stored}'."),
    };

    public static string ToStored(HealthReason reason) => reason switch
    {
        HealthReason.TokenRejected => "token-rejected",
        HealthReason.TokenExpiringSoon => "token-expiring-soon",
        HealthReason.ClusterUnreadable => "cluster-unreadable",
        HealthReason.ReadIncomplete => "read-incomplete",
        HealthReason.ActionsFailed => "actions-failed",
        HealthReason.ActionsRetrying => "actions-retrying",
        HealthReason.PolicyInvalid => "policy-invalid",
        HealthReason.ProfileInvalid => "profile-invalid",
        HealthReason.LicenseNotValid => "license-not-valid",
        HealthReason.ReportMissingOrOld => "report-missing-or-old",
        HealthReason.RestorePointsStale => "restore-points-stale",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown health reason."),
    };

    public static HealthReason ParseReason(string stored) => stored switch
    {
        "token-rejected" => HealthReason.TokenRejected,
        "token-expiring-soon" => HealthReason.TokenExpiringSoon,
        "cluster-unreadable" => HealthReason.ClusterUnreadable,
        "read-incomplete" => HealthReason.ReadIncomplete,
        "actions-failed" => HealthReason.ActionsFailed,
        "actions-retrying" => HealthReason.ActionsRetrying,
        "policy-invalid" => HealthReason.PolicyInvalid,
        "profile-invalid" => HealthReason.ProfileInvalid,
        "license-not-valid" => HealthReason.LicenseNotValid,
        "report-missing-or-old" => HealthReason.ReportMissingOrOld,
        "restore-points-stale" => HealthReason.RestorePointsStale,
        _ => throw new FormatException($"Unknown stored health reason '{stored}'."),
    };

    /// <summary>Comma separated names; empty text for no reason.</summary>
    public static string ToStored(IReadOnlyList<HealthReason> reasons) => string.Join(',', reasons.Select(ToStored));

    public static IReadOnlyList<HealthReason> ParseReasons(string stored) =>
        stored.Length == 0 ? [] : [.. stored.Split(',').Select(ParseReason)];
}
