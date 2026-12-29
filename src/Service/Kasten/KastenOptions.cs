namespace VspcKastenPlugin.Kasten;

/// <summary>Configuration section <c>Kasten</c>.</summary>
public sealed class KastenOptions
{
    public const string Section = "Kasten";

    /// <summary>Lifetime assumed for a token that carries no <c>exp</c> claim, from the day it was saved.</summary>
    public int TokenLifetimeDays { get; set; } = 90;

    /// <summary>A token that expires within this many days is reported as expiring soon.</summary>
    public int TokenWarningDays { get; set; } = 14;

    /// <summary>The window of the action summary, back from now.</summary>
    public int ActionsWindowHours { get; set; } = 24;

    /// <summary>A newest Kasten report older than this is reported (Kasten writes one a day by default).</summary>
    public int ReportMaxAgeHours { get; set; } = 48;

    /// <summary>An application namespace whose newest restore point is older than this is reported as stale.</summary>
    public int RestorePointMaxAgeHours { get; set; } = 48;

    /// <summary>Clusters read at the same time by the status job.</summary>
    public int ParallelReads { get; set; } = 4;

    /// <summary>Days of read history kept in the plugin-local SQLite file. The trends offer 7 and 30 days.</summary>
    public int HistoryDays { get; set; } = 30;

    public int MaxClusters { get; set; } = 50;

    /// <summary>Objects asked for in one list request (Kubernetes <c>limit</c>).</summary>
    public int PageSize { get; set; } = 500;

    /// <summary>List requests per resource before the result is marked truncated.</summary>
    public int MaxPages { get; set; } = 20;

    /// <summary>Time for a whole status read, below the 30 seconds VSPC waits for a proxied request.</summary>
    public int StatusDeadlineSeconds { get; set; } = 25;
}
