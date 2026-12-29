using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

// A certificate signed by itself, new on every start. Clients do not trust it unless told to.
// A real server loads one issued by a certificate authority, e.g. Let's Encrypt.
public static class SampleCertificate
{
    public static X509Certificate2 Create()
    {
        using RSA key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        // Clients compare the address they connect to with these names, not with CN.
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());

        // From yesterday: the client's clock may be behind.
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(now.AddDays(-1), now.AddYears(1));
    }
}
