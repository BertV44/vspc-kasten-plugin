using System.Text.Json.Serialization;
using Veeam.VSPC.Plugin.SDK.Connections;
using Veeam.VSPC.Plugin.SDK.Settings;

namespace VspcKastenPlugin.Kasten;

/// <summary>
/// One Kasten K10 cluster. <see cref="PluginConnection.Endpoint"/> is the Kubernetes API address, for
/// example <c>https://api.cluster.example:6443</c>. The SDK encrypts <see cref="Token"/> at rest.
/// </summary>
public sealed class KastenCluster : PluginConnection
{
    public const string DefaultNamespace = "kasten-io";

    /// <summary>The namespace Kasten is installed in.</summary>
    public string KastenNamespace { get; set; } = DefaultNamespace;

    /// <summary>
    /// PEM certificates of the CA that signs the API server certificate. Not a secret, but the token is
    /// bound to it: a token is never sent to a server validated against another CA than the one it was
    /// entered with. Empty means validation against the trust store of the server only.
    /// </summary>
    [PluginConnectionSecretScope]
    public string? CaCertificatePem { get; set; }

    /// <summary>Bearer token of the read-only ServiceAccount. Never returned to the browser.</summary>
    [PluginSecret]
    public string? Token { get; set; }

    /// <summary>When the token was saved, for a token that carries no expiry of its own.</summary>
    public DateTimeOffset? TokenSavedAt { get; set; }

    /// <summary>
    /// The VSPC company this cluster is linked to, or null. It scopes the alarms and the audit events of the
    /// cluster to the company, and is the company that billing reports the protected namespaces for. It does not
    /// change who sees the plugin pages: Portal Administrators and Portal Operators only.
    /// </summary>
    public Guid? CompanyUid { get; set; }

    /// <summary>
    /// True when <paramref name="current"/> (the cluster as saved now) still has the address, Kasten namespace, CA and token this one was
    /// read with. A read of a cluster that no longer matches is stale: it must not be cached, recorded or alarmed.
    /// </summary>
    public bool IsSameReadTarget(KastenCluster? current) =>
        current is not null && current.Endpoint == Endpoint && current.KastenNamespace == KastenNamespace
        && current.CaCertificatePem == CaCertificatePem && current.Token == Token;

    [JsonIgnore]
    public bool IsComplete => !string.IsNullOrWhiteSpace(Endpoint) && !string.IsNullOrWhiteSpace(Token);
}
