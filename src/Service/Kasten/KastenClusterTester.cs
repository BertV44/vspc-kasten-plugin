using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using VspcKastenPlugin.Localized;

namespace VspcKastenPlugin.Kasten;

/// <summary>The answer of a connection test. <see cref="Message"/> follows the portal language and never holds the token.</summary>
/// <param name="Error">Null when no request was made, or when the test passed.</param>
public sealed record ClusterTestResult(bool Succeeded, string Message, ReadError? Error = null);

/// <summary>
/// Reads the Kasten policies of one cluster, the read the ServiceAccount must be allowed. It stores
/// nothing: the caller decides whether the cluster is saved.
/// </summary>
/// <remarks>
/// The candidate CA is not trusted yet, so the test never touches what saved clusters use: it has its own
/// <see cref="HttpClient"/>, with its own connection, validated against the candidate CA only, and disposed
/// at the end. The shared client, its connection pool and <see cref="ClusterTrust"/> never see the candidate
/// (docs/sdk-deviations.md).
/// </remarks>
public sealed class KastenClusterTester(KastenApiClient api)
{
    /// <summary>The same budget as a status read, inside the 30 seconds that VSPC waits for a proxied request.</summary>
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(25);

    /// <summary>The timeout of the shared cluster client, with no retry.</summary>
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    public async Task<ClusterTestResult> TestAsync(KastenCluster cluster, CancellationToken cancellationToken)
    {
        if (!cluster.IsComplete)
        {
            return new ClusterTestResult(false, Resources.TestFailedNoToken);
        }

        X509Certificate2Collection? anchors;
        try
        {
            anchors = string.IsNullOrWhiteSpace(cluster.CaCertificatePem) ? null : ClusterTrust.ParsePem(cluster.CaCertificatePem);
        }
        catch (FormatException)
        {
            return Failed(new ReadError(ReadErrorKind.CertificateUntrusted));
        }

        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, chain, errors) => Validate(certificate, chain, errors, anchors);
        using var guard = new ReadOnlyGuardHandler { InnerHandler = handler };
        using var client = new HttpClient(guard, disposeHandler: false) { Timeout = RequestTimeout };

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Budget);
        try
        {
            await api.ListAsync(client, cluster, KastenResource.Policies, limit.Token);
            return new ClusterTestResult(true, ResourcesTemplates.TestSucceeded.Format(endpoint: cluster.Endpoint));
        }
        catch (KastenReadException error)
        {
            return Failed(error.Error);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failed(new ReadError(ReadErrorKind.Timeout));
        }
    }

    /// <summary>The trust store first, else a chain to the candidate CA. A name mismatch is never accepted.</summary>
    private static bool Validate(X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors, X509Certificate2Collection? anchors) =>
        errors == SslPolicyErrors.None
        || (errors == SslPolicyErrors.RemoteCertificateChainErrors && certificate is not null && anchors is not null
            && ClusterTrust.ChainsTo(certificate, chain, anchors));

    private static ClusterTestResult Failed(ReadError error) => new(false, error.Kind switch
    {
        ReadErrorKind.TokenRejected => Resources.TestFailedTokenRejected,
        ReadErrorKind.Forbidden => Resources.TestFailedForbidden,
        ReadErrorKind.NotFound => Resources.TestFailedNotFound,
        ReadErrorKind.CertificateUntrusted => Resources.TestFailedCertificate,
        ReadErrorKind.RedirectRefused => Resources.TestFailedRedirect,
        ReadErrorKind.Unreachable => Resources.TestFailedUnreachable,
        ReadErrorKind.Timeout => Resources.TestFailedTimeout,
        _ => Resources.TestFailedUnexpected,
    }, error);
}
