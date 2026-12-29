using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace VspcKastenPlugin.Kasten;

/// <summary>
/// Reads the state of a cluster. The field names come from the Kasten API documentation and were
/// checked on Kasten 9.0.13 (docs/data-sources.md). Every field is optional: a missing one is null.
/// </summary>
public sealed class ClusterStatusReader(KastenApiClient api, IOptions<KastenOptions> options, TimeProvider time)
{
    private const int MaxFailures = 20;
    private const int MaxErrorLength = 1000;
    internal const int MaxRestorePointNamespaces = 200;
    private const int MaxPoliciesPerNamespace = 20;
    private const string PolicyNameLabel = "k10.kasten.io/policyName";
    private const string PolicyNamespaceLabel = "k10.kasten.io/policyNamespace";
    private const string AppNamespaceLabel = "k10.kasten.io/appNamespace";

    public async Task<ClusterStatus> ReadAsync(KastenCluster cluster, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var now = time.GetUtcNow();
        var since = now.AddHours(-settings.ActionsWindowHours);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(settings.StatusDeadlineSeconds));

        var policies = ListAsync(cluster, KastenResource.Policies, deadline.Token);
        var profiles = ListAsync(cluster, KastenResource.Profiles, deadline.Token);
        var reports = ListAsync(cluster, KastenResource.Reports, deadline.Token);
        var runs = ListAsync(cluster, KastenResource.RunActions, deadline.Token);
        var backups = ListAsync(cluster, KastenResource.BackupActions, deadline.Token);
        var exports = ListAsync(cluster, KastenResource.ExportActions, deadline.Token);
        var restorePoints = ListAsync(cluster, KastenResource.RestorePoints, deadline.Token);
        await Task.WhenAll(policies, profiles, reports, runs, backups, exports, restorePoints);

        return new ClusterStatus(
            cluster.Id,
            cluster.Name ?? string.Empty,
            now,
            TokenExpiry.Describe(cluster, settings, now),
            ToReport(await reports),
            ToPolicies(await policies, await runs, cluster.KastenNamespace),
            Map(await profiles, ToProfile),
            [
                ToActions("run", await runs, since),
                ToActions("backup", await backups, since),
                ToActions("export", await exports, since),
            ],
            ToRestorePoints(await restorePoints, TimeSpan.FromHours(settings.RestorePointMaxAgeHours), now));
    }

    private async Task<(KastenList? List, ReadError? Error)> ListAsync(
        KastenCluster cluster, KastenResource resource, CancellationToken cancellationToken)
    {
        try
        {
            return (await api.ListAsync(cluster, resource, cancellationToken), null);
        }
        catch (KastenReadException error)
        {
            return (null, error.Error);
        }
        catch (OperationCanceledException)
        {
            return (null, new ReadError(ReadErrorKind.Timeout));
        }
    }

    private static Section<T> Map<T>((KastenList? List, ReadError? Error) read, Func<JsonElement, T> map) =>
        read.List is null
            ? new Section<T>(null, false, read.Error)
            : new Section<T>([.. read.List.Items.Select(map)], read.List.Truncated, null);

    internal static Section<PolicyStatus> ToPolicies(
        (KastenList? List, ReadError? Error) policies, (KastenList? List, ReadError? Error) runs, string kastenNamespace)
    {
        var lastRuns = (runs.List?.Items ?? [])
            .Select(run => (Run: run, Policy: PolicyOf(run, kastenNamespace)))
            .Where(entry => entry.Policy is not null)
            .GroupBy(entry => entry.Policy!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.MaxBy(entry => CreatedAt(entry.Run)).Run, StringComparer.Ordinal);

        return Map(policies, policy =>
        {
            var name = Text(policy, "metadata", "name") ?? string.Empty;
            return new PolicyStatus(
                name,
                Text(policy, "spec", "frequency"),
                Find(policy, "spec", "paused") is { ValueKind: JsonValueKind.True },
                Find(policy, "spec", "actions") is { ValueKind: JsonValueKind.Array } actions
                    ? [.. actions.EnumerateArray().Select(action => Text(action, "action")).OfType<string>()]
                    : [],
                Text(policy, "status", "validation"),
                lastRuns.TryGetValue(name, out var run) ? ToRun(run) : null);
        });
    }

    internal static ProfileStatus ToProfile(JsonElement profile) => new(
        Text(profile, "metadata", "name") ?? string.Empty,
        Text(profile, "spec", "type"),
        Text(profile, "status", "validation"));

    internal static ReportSection ToReport((KastenList? List, ReadError? Error) read)
    {
        if (read.List is null)
        {
            return new ReportSection(null, false, read.Error);
        }

        var latest = read.List.Items
            .OrderByDescending(report => Time(report, "spec", "reportTimestamp") ?? CreatedAt(report))
            .Select(report => (JsonElement?)report)
            .FirstOrDefault();
        if (latest is not { } report)
        {
            return new ReportSection(null, read.List.Truncated, null);
        }

        var general = Find(report, "results", "general");
        var licensing = Find(report, "results", "licensing");
        var compliance = Find(report, "results", "compliance");
        return new ReportSection(
            new ReportSummary(
                Text(report, "metadata", "name") ?? string.Empty,
                Time(report, "spec", "reportTimestamp"),
                general is { } g ? Text(g, "k10Version") : null,
                general is { } n ? Text(n, "clusterName") : null,
                licensing is { ValueKind: JsonValueKind.Object } l
                    ? new LicensingSummary(Text(l, "status"), Text(l, "type"), Number(l, "nodeCount"), Number(l, "nodeLimit"), Time(l, "expiry"))
                    : null,
                compliance is { ValueKind: JsonValueKind.Object } c
                    ? new ComplianceSummary(
                        Number(c, "applicationCount"), Number(c, "compliantCount"), Number(c, "nonCompliantCount"), Number(c, "unmanagedCount"))
                    : null),
            read.List.Truncated,
            null);
    }

    internal static ActionSummary ToActions(string kind, (KastenList? List, ReadError? Error) read, DateTimeOffset since)
    {
        if (read.List is null)
        {
            return new ActionSummary(kind, since, null, null, false, read.Error);
        }

        var recent = read.List.Items
            .Where(action => (Time(action, "status", "startTime") ?? CreatedAt(action)) >= since)
            .ToList();
        var byState = recent
            .GroupBy(action => Text(action, "status", "state") ?? "Unknown", StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var failures = recent
            .Where(action => Text(action, "status", "state") == "Failed")
            .OrderByDescending(action => Time(action, "status", "startTime") ?? CreatedAt(action))
            .Take(MaxFailures)
            .Select(action => new ActionFailure(
                Text(action, "metadata", "name") ?? string.Empty,
                Text(action, "metadata", "namespace"),
                Label(action, PolicyNameLabel),
                Label(action, AppNamespaceLabel),
                Time(action, "status", "startTime"),
                ErrorMessage(action)))
            .ToList();
        return new ActionSummary(kind, since, byState, failures, read.List.Truncated, null);
    }

    /// <summary>
    /// Summarizes the cluster-wide restore points per application namespace. Only namespaces with at least one
    /// restore point appear: unprotected namespaces are not listed by Kasten for this account (the report only
    /// counts them). The oldest namespaces come first and the list is cut at <see cref="MaxRestorePointNamespaces"/>.
    /// </summary>
    internal static RestorePointSection ToRestorePoints((KastenList? List, ReadError? Error) read, TimeSpan maxAge, DateTimeOffset now)
    {
        if (read.List is null)
        {
            return new RestorePointSection(null, false, false, 0, 0, read.Error);
        }

        var summaries = read.List.Items
            .Select(point => (Point: point, Namespace: Label(point, AppNamespaceLabel) ?? Text(point, "metadata", "namespace")))
            .Where(entry => !string.IsNullOrEmpty(entry.Namespace))
            .GroupBy(entry => entry.Namespace!, StringComparer.Ordinal)
            .Select(group =>
            {
                var newest = group
                    .Select(entry => Time(entry.Point, "status", "actionTime") ?? Time(entry.Point, "metadata", "creationTimestamp"))
                    .Max();
                return new RestorePointNamespace(
                    group.Key,
                    newest,
                    group.Count(),
                    [.. group.Select(entry => Label(entry.Point, PolicyNameLabel)).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(MaxPoliciesPerNamespace)],
                    newest is { } time && time < now - maxAge);
            })
            .OrderBy(summary => summary.Newest is null)
            .ThenBy(summary => summary.Newest)
            .ThenBy(summary => summary.Namespace, StringComparer.Ordinal)
            .ToList();

        return new RestorePointSection(
            [.. summaries.Take(MaxRestorePointNamespaces)],
            read.List.Truncated,
            summaries.Count > MaxRestorePointNamespaces,
            summaries.Count,
            summaries.Count(summary => summary.Stale),
            null);
    }

    private static ActionRun ToRun(JsonElement run) => new(
        Text(run, "status", "state"),
        Time(run, "status", "startTime"),
        Time(run, "status", "endTime"),
        ErrorMessage(run));

    /// <summary>
    /// The policy of a RunAction: the policy labels, else <c>spec.subject</c> when it names a Policy.
    /// Only policies of the Kasten namespace count.
    /// </summary>
    private static string? PolicyOf(JsonElement run, string kastenNamespace)
    {
        if (Label(run, PolicyNameLabel) is { } name)
        {
            var policyNamespace = Label(run, PolicyNamespaceLabel);
            return policyNamespace is null || policyNamespace == kastenNamespace ? name : null;
        }

        return Text(run, "spec", "subject", "kind") == "Policy" && Text(run, "spec", "subject", "namespace") == kastenNamespace
            ? Text(run, "spec", "subject", "name")
            : null;
    }

    /// <summary>
    /// <c>status.error.message</c> per the Kasten documentation, or <c>status.error</c> when it is a plain
    /// string. Not seen on a cluster yet: no action had failed on the test cluster.
    /// </summary>
    private static string? ErrorMessage(JsonElement action)
    {
        var error = Find(action, "status", "error");
        var message = error switch
        {
            { ValueKind: JsonValueKind.String } text => text.GetString(),
            { ValueKind: JsonValueKind.Object } value => Text(value, "message"),
            _ => null,
        };
        return message is { Length: > MaxErrorLength } ? message[..MaxErrorLength] : message;
    }

    private static DateTimeOffset CreatedAt(JsonElement item) => Time(item, "metadata", "creationTimestamp") ?? DateTimeOffset.MinValue;

    private static string? Label(JsonElement item, string label) => Text(item, "metadata", "labels", label);

    private static JsonElement? Find(JsonElement element, params string[] path)
    {
        var current = element;
        foreach (var name in path)
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(name, out current))
            {
                return null;
            }
        }

        return current;
    }

    private static string? Text(JsonElement element, params string[] path) =>
        Find(element, path) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static long? Number(JsonElement element, params string[] path) =>
        Find(element, path) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out var number) ? number : null;

    private static DateTimeOffset? Time(JsonElement element, params string[] path) =>
        Text(element, path) is { } text
        && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var value)
            ? value
            : null;
}
