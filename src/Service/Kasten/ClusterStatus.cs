namespace VspcKastenPlugin.Kasten;

/// <summary>What the browser gets for a cluster. Never the token.</summary>
/// <param name="CaCertificatePem">The saved CA, which is public: the edit form shows it and sends it back.</param>
/// <param name="CompanyUid">The VSPC company the cluster is linked to, or null.</param>
/// <param name="CompanyName">The name of that company; null when VSPC did not answer or does not know the company.</param>
/// <param name="CompanyUnknown">True when VSPC answered with its whole company list and the linked company is not in it.</param>
public sealed record ClusterSummary(
    Guid Id,
    string Name,
    string Endpoint,
    string KastenNamespace,
    bool HasCaCertificate,
    string? CaCertificatePem,
    TokenInfo Token,
    Guid? CompanyUid = null,
    string? CompanyName = null,
    bool CompanyUnknown = false);

/// <summary>
/// The state of one cluster, read live. Each section carries its own error, so a missing permission on
/// one resource does not hide the others.
/// </summary>
public sealed record ClusterStatus(
    Guid Id,
    string Name,
    DateTimeOffset CheckedAt,
    TokenInfo Token,
    ReportSection Report,
    Section<PolicyStatus> Policies,
    Section<ProfileStatus> Profiles,
    IReadOnlyList<ActionSummary> Actions,
    RestorePointSection? RestorePoints = null);

public sealed record Section<T>(IReadOnlyList<T>? Items, bool Truncated, ReadError? Error);

/// <param name="Paused">True when <c>spec.paused</c> is true. Kasten 9.0.13 leaves the field out for an active policy.</param>
/// <param name="LastRun">The newest RunAction of the policy, or null when there is none or the read failed.</param>
public sealed record PolicyStatus(
    string Name,
    string? Frequency,
    bool Paused,
    IReadOnlyList<string> Actions,
    string? Validation,
    ActionRun? LastRun);

public sealed record ProfileStatus(string Name, string? Type, string? Validation);

public sealed record ActionRun(string? State, DateTimeOffset? StartTime, DateTimeOffset? EndTime, string? Error);

/// <param name="Latest">The newest report, or null when there is none (no reporting policy, or none ran).</param>
public sealed record ReportSection(ReportSummary? Latest, bool Truncated, ReadError? Error);

public sealed record ReportSummary(
    string Name,
    DateTimeOffset? ReportTime,
    string? K10Version,
    string? ClusterName,
    LicensingSummary? Licensing,
    ComplianceSummary? Compliance);

public sealed record LicensingSummary(string? Status, string? Type, long? NodeCount, long? NodeLimit, DateTimeOffset? Expiry);

public sealed record ComplianceSummary(long? ApplicationCount, long? CompliantCount, long? NonCompliantCount, long? UnmanagedCount);

/// <summary>The restore points of one application namespace, summarized.</summary>
/// <param name="Namespace">The application namespace (label <c>k10.kasten.io/appNamespace</c>, else the namespace of the object).</param>
/// <param name="Newest">The newest restore point: <c>status.actionTime</c>, else <c>metadata.creationTimestamp</c>. Null when no time was readable.</param>
/// <param name="Stale">True when <paramref name="Newest"/> is older than <c>Kasten:RestorePointMaxAgeHours</c>.</param>
public sealed record RestorePointNamespace(string Namespace, DateTimeOffset? Newest, int Count, IReadOnlyList<string> Policies, bool Stale);

/// <summary>
/// Restore point freshness per application namespace, only for namespaces that have at least one restore
/// point. The list is cut at 200 namespaces, the oldest first, so the stale ones stay.
/// </summary>
/// <param name="Truncated">True when the page budget ran out before the last page: the summary may be incomplete.</param>
/// <param name="Capped">True when there are more namespaces than <paramref name="Items"/>.</param>
/// <param name="NamespaceCount">Namespaces with at least one restore point, before the cut.</param>
/// <param name="StaleCount">Stale namespaces, before the cut.</param>
public sealed record RestorePointSection(
    IReadOnlyList<RestorePointNamespace>? Items,
    bool Truncated,
    bool Capped,
    int NamespaceCount,
    int StaleCount,
    ReadError? Error);

/// <param name="Kind">run, backup or export.</param>
/// <param name="Since">Start of the window: actions that started, or were created, after it.</param>
/// <param name="ByState">Count per <c>status.state</c> in the window, as Kasten names the states.</param>
/// <param name="Failures">The newest failed actions in the window, at most 20.</param>
public sealed record ActionSummary(
    string Kind,
    DateTimeOffset Since,
    IReadOnlyDictionary<string, int>? ByState,
    IReadOnlyList<ActionFailure>? Failures,
    bool Truncated,
    ReadError? Error);

public sealed record ActionFailure(
    string Name,
    string? Namespace,
    string? Policy,
    string? AppNamespace,
    DateTimeOffset? StartTime,
    string? Error);

/// <summary>One row of the overview: the cluster and its health from the last read, without the details.</summary>
/// <param name="CheckedAt">When the cluster was last read; null before the first read.</param>
/// <param name="FromHistory">True when the row is the last recorded read from the history, because the service
/// has not read the cluster since it started. The alarms and the plugin card do not use such a row.</param>
/// <param name="FailedActions">Failed run, backup and export actions in the window.</param>
/// <param name="CompletedActions">Completed run, backup and export actions in the window.</param>
/// <param name="CompanyUid">The VSPC company the cluster is linked to, with its name and whether VSPC no longer knows it (see <see cref="ClusterSummary"/>).</param>
/// <param name="NodeCount">Nodes counted by the license, from the latest Kasten report (<c>licensing.nodeCount</c>), so as old
/// as that report. Null without a report, and on a row from the history, which does not keep it.</param>
/// <param name="NodeLimit">Nodes the license allows (<c>licensing.nodeLimit</c>), with the same limits.</param>
public sealed record ClusterOverview(
    Guid Id,
    string Name,
    string Endpoint,
    TokenInfo Token,
    ClusterHealth Health,
    DateTimeOffset? CheckedAt,
    string? K10Version,
    int? PolicyCount,
    int? PausedPolicyCount,
    int? FailedActions,
    int? CompletedActions,
    bool FromHistory = false,
    Guid? CompanyUid = null,
    string? CompanyName = null,
    bool CompanyUnknown = false,
    long? NodeCount = null,
    long? NodeLimit = null);

/// <param name="Status">The last read of the cluster, with its health; null before the first read, and null when the
/// detail stands on the history (<paramref name="FromHistory"/>), which keeps counts only, not the details.</param>
/// <param name="FromHistory">True when the service has not read the cluster since it started and the health is that of
/// the last recorded read, as in <see cref="ClusterOverview.FromHistory"/>. No alarm uses such a detail.</param>
/// <param name="CheckedAt">When the recorded read was made; set only with <paramref name="FromHistory"/> (a live read carries it in <c>Status</c>).</param>
/// <param name="K10Version">The Kasten version of the recorded read; set only with <paramref name="FromHistory"/>.</param>
public sealed record ClusterDetail(
    ClusterSummary Cluster,
    ClusterHealth Health,
    ClusterStatus? Status,
    bool FromHistory = false,
    DateTimeOffset? CheckedAt = null,
    string? K10Version = null);
