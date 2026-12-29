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

    [JsonIgnore]
    public bool IsComplete => !string.IsNullOrWhiteSpace(Endpoint) && !string.IsNullOrWhiteSpace(Token);
}
