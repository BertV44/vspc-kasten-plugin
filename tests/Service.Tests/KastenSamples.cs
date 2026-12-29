using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;

namespace VspcKastenPlugin.Tests;

/// <summary>
/// Kubernetes list answers shaped like what Kasten 9.0.13 returned on an OpenShift 4.22 cluster
/// (docs/data-sources.md), with made-up names. The failed actions are shaped after the Kasten
/// documentation only: no action had failed on that cluster.
/// </summary>
public static class KastenSamples
{
    public const string PoliciesPath = "/apis/config.kio.kasten.io/v1alpha1/namespaces/kasten-io/policies";
    public const string ProfilesPath = "/apis/config.kio.kasten.io/v1alpha1/namespaces/kasten-io/profiles";
    public const string ReportsPath = "/apis/reporting.kio.kasten.io/v1alpha1/namespaces/kasten-io/reports";
    public const string RunActionsPath = "/apis/actions.kio.kasten.io/v1alpha1/runactions";
    public const string BackupActionsPath = "/apis/actions.kio.kasten.io/v1alpha1/backupactions";
    public const string ExportActionsPath = "/apis/actions.kio.kasten.io/v1alpha1/exportactions";
    public const string RestorePointsPath = "/apis/apps.kio.kasten.io/v1alpha1/restorepoints";

    /// <summary>A token that carries the exp claim, as `oc create token` gives.</summary>
    public static string Token(DateTimeOffset expires)
    {
        static string Segment(string json) =>
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        return $"{Segment("{\"alg\":\"RS256\",\"kid\":\"test\"}")}.{Segment($"{{\"aud\":[\"https://kubernetes.default.svc\"],\"exp\":{expires.ToUnixTimeSeconds()},\"sub\":\"system:serviceaccount:kasten-io:vspc-kasten-reader\"}}")}.c2lnbmF0dXJl";
    }

    public static JsonArray Policies() =>
    [
        Policy("daily-apps", "@daily", paused: null, ["backup", "export"]),
        Policy("paused-apps", "@hourly", paused: true, ["backup"]),
        Policy("k10-system-reports-policy", "@daily", paused: null, ["report"]),
    ];

    public static JsonArray Profiles() =>
    [
        Node(new { metadata = new { name = "object-store", @namespace = "kasten-io" }, spec = new { type = "Location" }, status = new { hash = 1, validation = "Success" } }),
        Node(new { metadata = new { name = "vsphere", @namespace = "kasten-io" }, spec = new { type = "Infra" }, status = new { hash = 2, validation = "Failed" } }),
    ];

    public static JsonArray Reports(DateTimeOffset now) =>
    [
        Report("scheduled-old", now.AddDays(-2), "9.0.12"),
        Report("scheduled-new", new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero), "9.0.13"),
    ];

    public static JsonArray RunActions(DateTimeOffset now) =>
    [
        Action("run-1", "kasten-io", "Complete", now.AddHours(-30), policy: "daily-apps", app: null),
        Action("run-2", "kasten-io", "Complete", now.AddHours(-6), policy: "daily-apps", app: null, subject: "daily-apps"),
        Action("run-3", "kasten-io", "Skipped", now.AddHours(-5), policy: "paused-apps", app: null),
    ];

    public static JsonArray BackupActions(DateTimeOffset now) =>
    [
        Action("backup-1", "shop", "Complete", now.AddHours(-6), policy: "daily-apps", app: "shop"),
        Action("backup-2", "billing", "Failed", now.AddHours(-6), policy: "daily-apps", app: "billing",
            error: "Failed to snapshot volume"),
        Action("backup-old", "shop", "Complete", now.AddHours(-40), policy: "daily-apps", app: "shop"),
    ];

    public static JsonArray ExportActions(DateTimeOffset now, int count = 3) =>
        [.. Enumerable.Range(1, count).Select(i => Action($"export-{i}", "shop", "Complete", now.AddHours(-i), policy: "daily-apps", app: "shop"))];

    /// <summary>
    /// Restore points shaped like Kasten 9.0.13 returned them: in the namespace of the application, with the
    /// labels of the policy and of the run action, and a scheduled and an action time. Every namespace is fresh.
    /// </summary>
    public static JsonArray RestorePoints(DateTimeOffset now) =>
    [
        RestorePoint("shop-1", "shop", now.AddHours(-30), "daily-apps"),
        RestorePoint("shop-2", "shop", now.AddHours(-5), "daily-apps"),
        RestorePoint("billing-1", "billing", now.AddHours(-6), "daily-apps"),
        RestorePoint("mysql-1", "k10-test-mysql", now.AddHours(-12), "daily-apps"),
    ];

    /// <summary>One restore point. <paramref name="appNamespace"/> null leaves the label out: the namespace of the object is used.</summary>
    public static JsonNode RestorePoint(string name, string ns, DateTimeOffset at, string? policy, string? appNamespace = "", bool withActionTime = true)
    {
        var labels = new JsonObject
        {
            ["k10.kasten.io/appType"] = "namespace",
            ["k10.kasten.io/runActionName"] = $"scheduled-{name}",
            ["k10.kasten.io/runActionNamespace"] = "kasten-io",
        };
        if (appNamespace is not null)
        {
            labels["k10.kasten.io/appName"] = appNamespace.Length == 0 ? ns : appNamespace;
            labels["k10.kasten.io/appNamespace"] = appNamespace.Length == 0 ? ns : appNamespace;
        }

        if (policy is not null)
        {
            labels["k10.kasten.io/policyName"] = policy;
            labels["k10.kasten.io/policyNamespace"] = "kasten-io";
        }

        var status = new JsonObject { ["scheduledTime"] = Iso(at.AddMinutes(-1)) };
        if (withActionTime)
        {
            status["actionTime"] = Iso(at);
        }

        return new JsonObject
        {
            ["metadata"] = new JsonObject
            {
                ["name"] = name,
                ["namespace"] = ns,
                // Created a little after the action time, as the objects were.
                ["creationTimestamp"] = Iso(at.AddMinutes(2)),
                ["labels"] = labels,
            },
            ["spec"] = Node(new { restorePointContentRef = new { name = $"content-{name}" } }),
            ["status"] = status,
        };
    }

    /// <summary>Answers a list the way the API server does, three objects per page with a continue token.</summary>
    public static async Task WriteListAsync(HttpContext context, JsonArray items, int pageSize = 3)
    {
        var start = int.TryParse(context.Request.Query["continue"], out var from) ? from : 0;
        var page = new JsonArray([.. items.Skip(start).Take(pageSize).Select(item => item!.DeepClone())]);
        var metadata = new JsonObject { ["resourceVersion"] = "1" };
        if (start + pageSize < items.Count)
        {
            metadata["continue"] = (start + pageSize).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(new JsonObject { ["apiVersion"] = "v1", ["kind"] = "List", ["metadata"] = metadata, ["items"] = page }.ToJsonString());
    }

    /// <summary>The whole Kasten read, as a healthy cluster answers it.</summary>
    public static Func<HttpContext, Task> Cluster(DateTimeOffset now) => context => context.Request.Path.Value switch
    {
        PoliciesPath => WriteListAsync(context, Policies()),
        ProfilesPath => WriteListAsync(context, Profiles()),
        ReportsPath => WriteListAsync(context, Reports(now)),
        RunActionsPath => WriteListAsync(context, RunActions(now)),
        BackupActionsPath => WriteListAsync(context, BackupActions(now)),
        ExportActionsPath => WriteListAsync(context, ExportActions(now, 7)),
        RestorePointsPath => WriteListAsync(context, RestorePoints(now)),
        _ => Status(context, 404),
    };

    public static Task Status(HttpContext context, int status)
    {
        context.Response.StatusCode = status;
        return Task.CompletedTask;
    }

    private static JsonNode Policy(string name, string frequency, bool? paused, string[] actions)
    {
        var spec = new JsonObject
        {
            ["frequency"] = frequency,
            ["actions"] = new JsonArray([.. actions.Select(action => (JsonNode)new JsonObject { ["action"] = action })]),
        };
        if (paused is not null)
        {
            spec["paused"] = paused;
        }

        return new JsonObject
        {
            ["metadata"] = Node(new { name, @namespace = "kasten-io" }),
            ["spec"] = spec,
            ["status"] = Node(new { hash = 1, specModifiedTime = "2026-12-22T12:00:00Z", validation = "Success" }),
        };
    }

    private static JsonNode Report(string name, DateTimeOffset at, string version) => Node(new
    {
        metadata = new { name, @namespace = "kasten-io", creationTimestamp = Iso(at) },
        spec = new { reportTimestamp = Iso(at), statsIntervalDays = 1 },
        results = new
        {
            general = new { clusterId = "00000000-0000-0000-0000-000000000001", clusterName = "lab", k10Version = version, k10namespace = "kasten-io" },
            licensing = new { expiry = (string?)null, nodeCount = 1, nodeLimit = 505, status = "Valid", type = "" },
            compliance = new { applicationCount = 76, compliantCount = 3, nonCompliantCount = 0, unmanagedCount = 73 },
        },
    });

    public static JsonNode Action(
        string name, string ns, string state, DateTimeOffset start, string? policy, string? app, string? subject = null, string? error = null)
    {
        var labels = new JsonObject();
        if (policy is not null)
        {
            labels["k10.kasten.io/policyName"] = policy;
            labels["k10.kasten.io/policyNamespace"] = "kasten-io";
        }

        if (app is not null)
        {
            labels["k10.kasten.io/appNamespace"] = app;
        }

        var spec = new JsonObject();
        if (subject is not null)
        {
            spec["subject"] = Node(new { apiVersion = "config.kio.kasten.io/v1alpha1", kind = "Policy", name = subject, @namespace = "kasten-io" });
        }

        return new JsonObject
        {
            ["metadata"] = new JsonObject { ["name"] = name, ["namespace"] = ns, ["creationTimestamp"] = Iso(start), ["labels"] = labels },
            ["spec"] = spec,
            ["status"] = new JsonObject
            {
                ["state"] = state,
                ["startTime"] = Iso(start),
                ["endTime"] = Iso(start.AddMinutes(1)),
                ["error"] = error is null ? null : new JsonObject { ["message"] = error },
            },
        };
    }

    public static string Iso(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);

    private static JsonNode Node(object value) => JsonSerializer.SerializeToNode(value)!;
}
