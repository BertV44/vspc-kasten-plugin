using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace VspcKastenPlugin.Security;

/// <summary>
/// TLS for connections to local VSPC services. From VSPC 9.4, the Plugin Registry uses mutual TLS and VSPC
/// writes vspc_communication.p12 and .cer into the service folder at install. Earlier versions write neither
/// and use plain HTTP, in which case the handler has no effect. Validation is never disabled.
/// </summary>
public sealed class VspcTls(X509Certificate2? clientCertificate, X509Certificate2? registryCertificate)
{
    public const string ClientCertificateFile = "vspc_communication.p12";
    public const string RegistryCertificateFile = "vspc_communication.cer";

    public bool HasClientCertificate => clientCertificate != null;

    public bool HasRegistryCertificate => registryCertificate != null;

    /// <summary>True for any per-install credential file (vspc_, service_ and agent_communication.*).</summary>
    public static bool IsInstallCredentialFile(string path) =>
        Path.GetFileName(path).Contains("_communication.", StringComparison.OrdinalIgnoreCase);

    public static VspcTls Load(string directory)
    {
        var clientPath = Path.Combine(directory, ClientCertificateFile);
        var registryPath = Path.Combine(directory, RegistryCertificateFile);
        var client = File.Exists(clientPath)
            ? X509CertificateLoader.LoadPkcs12Collection(File.ReadAllBytes(clientPath), null)
                .FirstOrDefault(certificate => certificate.HasPrivateKey)
            : null;
        var registry = File.Exists(registryPath)
            ? X509CertificateLoader.LoadCertificate(File.ReadAllBytes(registryPath))
            : null;
        return new VspcTls(client, registry);
    }

    /// <param name="trustedSha1Hash">Certificate hash returned by discoverService, if any.</param>
    public SocketsHttpHandler CreateHandler(string? trustedSha1Hash = null)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        handler.SslOptions.RemoteCertificateValidationCallback =
            (_, certificate, _, errors) => IsTrusted(certificate, errors, trustedSha1Hash);
        if (clientCertificate != null)
        {
            handler.SslOptions.ClientCertificates = [clientCertificate];
            handler.SslOptions.LocalCertificateSelectionCallback = (_, _, _, _, _) => clientCertificate;
        }

        return handler;
    }

    internal bool IsTrusted(X509Certificate? certificate, SslPolicyErrors errors, string? trustedSha1Hash)
    {
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }

        // A name mismatch or a missing certificate is never accepted.
        if (certificate == null || errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
        {
            return false;
        }

        var hash = certificate.GetCertHashString(HashAlgorithmName.SHA1);
        var pinned = new string((trustedSha1Hash ?? string.Empty).Where(char.IsAsciiHexDigit).ToArray());
        return hash.Equals(pinned, StringComparison.OrdinalIgnoreCase)
            || hash.Equals(registryCertificate?.GetCertHashString(HashAlgorithmName.SHA1), StringComparison.OrdinalIgnoreCase);
    }
}
