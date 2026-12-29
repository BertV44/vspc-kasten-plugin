using System.Collections.Concurrent;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace VspcKastenPlugin.Kasten;

/// <summary>
/// Server certificate validation for the cluster API. A certificate that the server's trust store accepts
/// passes. Otherwise it passes only when its chain ends at the CA saved for that host name, and the name
/// matches. There is no switch to accept anything else.
/// </summary>
/// <remarks>
/// The SDK pins one SHA-256 thumbprint of a server certificate per HTTP client. An OpenShift API
/// certificate lives 30 days (measured on OpenShift 4.22), so a pin would break at each renewal, and one
/// client serves every cluster. See docs/sdk-deviations.md.
/// </remarks>
public sealed class ClusterTrust
{
    private readonly ConcurrentDictionary<string, X509Certificate2Collection> _anchors = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Called before each request, with the cluster the request is for.</summary>
    public void Register(KastenCluster cluster)
    {
        var host = new Uri(cluster.Endpoint!).IdnHost;
        if (string.IsNullOrWhiteSpace(cluster.CaCertificatePem))
        {
            _anchors.TryRemove(host, out _);
        }
        else
        {
            _anchors[host] = ParsePem(cluster.CaCertificatePem);
        }
    }

    public bool Validate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }

        // A name mismatch or a missing certificate is never repaired by a CA.
        if (errors != SslPolicyErrors.RemoteCertificateChainErrors || certificate is null)
        {
            return false;
        }

        var host = sender switch
        {
            SslStream stream => stream.TargetHostName,
            HttpRequestMessage request => request.RequestUri?.IdnHost,
            _ => null,
        };
        if (host is null || !_anchors.TryGetValue(host, out var anchors))
        {
            return false;
        }

        return ChainsTo(certificate, chain, anchors);
    }

    /// <summary>
    /// Whether the server certificate, with the intermediates the server sent, chains to one of the anchors.
    /// The one implementation, for the shared registry and for the connection test of one candidate CA.
    /// </summary>
    public static bool ChainsTo(X509Certificate certificate, X509Chain? chain, X509Certificate2Collection anchors)
    {
        using var custom = new X509Chain();
        custom.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        custom.ChainPolicy.CustomTrustStore.AddRange(anchors);
        custom.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        if (chain is not null)
        {
            // Intermediates the server sent.
            foreach (var element in chain.ChainElements.Skip(1))
            {
                custom.ChainPolicy.ExtraStore.Add(element.Certificate);
            }
        }

        using var leaf = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
        return custom.Build(leaf);
    }

    /// <summary>The certificates of a PEM bundle; throws <see cref="FormatException"/> when there is none.</summary>
    public static X509Certificate2Collection ParsePem(string pem)
    {
        var certificates = new X509Certificate2Collection();
        try
        {
            certificates.ImportFromPem(pem);
        }
        catch (System.Security.Cryptography.CryptographicException error)
        {
            throw new FormatException("Not a PEM certificate.", error);
        }

        return certificates.Count > 0 ? certificates : throw new FormatException("No certificate in the PEM text.");
    }
}
