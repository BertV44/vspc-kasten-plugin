using System.Text.RegularExpressions;

namespace VspcKastenPlugin.Kasten;

public enum KastenResource
{
    Policies,
    Profiles,
    Reports,
    RunActions,
    BackupActions,
    ExportActions,
    RestorePoints,
}

/// <summary>
/// The only Kubernetes paths the plugin reads. Policies, profiles and reports are read in the Kasten
/// namespace; actions are read in every namespace, because backup and export actions live in the
/// namespace of the application. Restore points are read cluster-wide, one list, because they too live in
/// the namespace of the application.
/// </summary>
public static partial class KastenPaths
{
    private static readonly IReadOnlyDictionary<KastenResource, (string Group, string Plural, bool Namespaced)> Resources =
        new Dictionary<KastenResource, (string, string, bool)>
        {
            [KastenResource.Policies] = ("config.kio.kasten.io", "policies", true),
            [KastenResource.Profiles] = ("config.kio.kasten.io", "profiles", true),
            [KastenResource.Reports] = ("reporting.kio.kasten.io", "reports", true),
            [KastenResource.RunActions] = ("actions.kio.kasten.io", "runactions", false),
            [KastenResource.BackupActions] = ("actions.kio.kasten.io", "backupactions", false),
            [KastenResource.ExportActions] = ("actions.kio.kasten.io", "exportactions", false),
            [KastenResource.RestorePoints] = ("apps.kio.kasten.io", "restorepoints", false),
        };

    private static readonly Regex[] Allowed = [.. Resources.Values.Select(resource => new Regex(
        $"^/apis/{Regex.Escape(resource.Group)}/v1alpha1/"
        + (resource.Namespaced ? "namespaces/[a-z0-9]([-a-z0-9]*[a-z0-9])?/" : string.Empty)
        + $"{resource.Plural}$",
        RegexOptions.CultureInvariant))];

    public static bool IsNamespaceName(string? name) => name is { Length: > 0 and <= 63 } && NamespaceName().IsMatch(name);

    public static string ListPath(KastenResource resource, string kastenNamespace)
    {
        if (!IsNamespaceName(kastenNamespace))
        {
            throw new ArgumentException("Not a namespace name.", nameof(kastenNamespace));
        }

        var (group, plural, namespaced) = Resources[resource];
        return namespaced
            ? $"/apis/{group}/v1alpha1/namespaces/{kastenNamespace}/{plural}"
            : $"/apis/{group}/v1alpha1/{plural}";
    }

    /// <summary>True for a GET on a listed path, with no query parameter other than limit and continue.</summary>
    public static bool IsAllowed(HttpMethod method, Uri uri)
    {
        if (method != HttpMethod.Get || !uri.IsAbsoluteUri || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        var query = uri.Query.TrimStart('?');
        var keys = query.Length == 0 ? [] : query.Split('&').Select(pair => pair.Split('=')[0]);
        return keys.All(key => key is "limit" or "continue")
            && Allowed.Any(pattern => pattern.IsMatch(uri.AbsolutePath));
    }

    [GeneratedRegex("^[a-z0-9]([-a-z0-9]*[a-z0-9])?$", RegexOptions.CultureInvariant)]
    private static partial Regex NamespaceName();
}
