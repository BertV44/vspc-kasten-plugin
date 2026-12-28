using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using VspcKastenPlugin.Security;
using Xunit;

namespace VspcKastenPlugin.Tests;

public sealed class TlsTests
{
    private static X509Certificate2 SelfSigned(string name)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    [Fact]
    public void UntrustedCertificateIsRejected()
    {
        using var server = SelfSigned("server");
        Assert.False(new VspcTls(null, null).IsTrusted(server, SslPolicyErrors.RemoteCertificateChainErrors, null));
    }

    [Fact]
    public void RegistryCertificateAndPinnedHashAreAccepted()
    {
        using var server = SelfSigned("server");
        const SslPolicyErrors Errors = SslPolicyErrors.RemoteCertificateChainErrors;

        Assert.True(new VspcTls(null, server).IsTrusted(server, Errors, null));
        Assert.True(new VspcTls(null, null).IsTrusted(server, Errors, server.GetCertHashString()));
    }

    [Fact]
    public void NameMismatchIsRejectedEvenForAPinnedCertificate()
    {
        using var server = SelfSigned("server");
        Assert.False(new VspcTls(null, server)
            .IsTrusted(server, SslPolicyErrors.RemoteCertificateNameMismatch, server.GetCertHashString()));
    }

    [Theory]
    [InlineData("vspc_communication.p12", true)]
    [InlineData("AGENT_COMMUNICATION.P12", true)]
    [InlineData("appsettings.json", false)]
    public void CredentialFilesAreRecognised(string file, bool expected) =>
        Assert.Equal(expected, VspcTls.IsInstallCredentialFile(file));
}
