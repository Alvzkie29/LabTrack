using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace LabSyncService;

public static class ServerTls
{
    /// <summary>
    /// The Server's certificate is pinned by its SHA-256 fingerprint from the pairing file. The fingerprint
    /// alone proves it is the paired Server, so a certificate that names the Server's old IP address is
    /// still accepted after the Server's address changed.
    /// </summary>
    public static Func<X509Certificate2, SslPolicyErrors, bool> Policy(string? certificateSha256)
    {
        if (string.IsNullOrEmpty(certificateSha256)) return (_, errors) => errors == SslPolicyErrors.None;
        var expected = Convert.FromHexString(certificateSha256);
        if (expected.Length != 32) throw new ArgumentException("Invalid server certificate fingerprint.");
        return (certificate, errors) =>
            (errors & ~(SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch)) == SslPolicyErrors.None
            && certificate.NotBefore.ToUniversalTime() <= DateTime.UtcNow
            && certificate.NotAfter.ToUniversalTime() > DateTime.UtcNow
            && CryptographicOperations.FixedTimeEquals(expected, certificate.GetCertHash(HashAlgorithmName.SHA256));
    }

    /// <summary>Used by LabTrack Setup, which compiles this file on its own.</summary>
    public static HttpClientHandler CreateHandler(string? certificateSha256)
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = false };
        if (!string.IsNullOrEmpty(certificateSha256))
        {
            var accepts = Policy(certificateSha256);
            handler.ServerCertificateCustomValidationCallback = (_, certificate, _, errors) =>
                certificate is not null && accepts(certificate, errors);
        }
        return handler;
    }
}
