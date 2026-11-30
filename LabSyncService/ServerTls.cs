using System.Net.Security;
using System.Security.Cryptography;

namespace LabSyncService;

public static class ServerTls
{
    public static HttpClientHandler CreateHandler(string? certificateSha256)
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = false };
        if (!string.IsNullOrEmpty(certificateSha256))
        {
            var expected = Convert.FromHexString(certificateSha256);
            if (expected.Length != 32) throw new ArgumentException("Invalid server certificate fingerprint.");
            handler.ServerCertificateCustomValidationCallback = (_, certificate, _, errors) =>
                certificate is not null && (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == SslPolicyErrors.None
                && certificate.NotBefore.ToUniversalTime() <= DateTime.UtcNow
                && certificate.NotAfter.ToUniversalTime() > DateTime.UtcNow
                && CryptographicOperations.FixedTimeEquals(expected, certificate.GetCertHash(HashAlgorithmName.SHA256));
        }
        return handler;
    }
}
