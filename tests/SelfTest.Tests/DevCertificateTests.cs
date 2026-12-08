using System.Security.Cryptography.X509Certificates;

namespace SelfTest.Tests;

[TestClass]
public sealed class DevCertificateTests
{
    // Marks the ASP.NET Core HTTPS development certificate.
    private const string AspNetHttpsOid = "1.3.6.1.4.1.311.84.1.1";

    [TestMethod]
    public void DevCertificate_InCi_IsTrustedByThePlatform()
    {
        // build-and-test trusts the certificate by default; locally it depends on the machine.
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
        {
            Assert.Inconclusive("Only checked on GitHub Actions, where build-and-test trusts the certificate.");
        }

        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly);
        var certificate = store.Certificates
            .Where(c => c.Extensions.Any(e => e.Oid?.Value == AspNetHttpsOid) && c.NotAfter > DateTime.Now)
            .OrderByDescending(c => c.NotAfter)
            .FirstOrDefault();
        Assert.IsNotNull(certificate, "No ASP.NET Core HTTPS development certificate in the user's store.");

        // The same platform trust HttpClient uses: OpenSSL with SSL_CERT_DIR on Linux, the root stores on Windows,
        // the keychains on macOS.
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        var trusted = chain.Build(certificate);
        Assert.IsTrue(
            trusted,
            string.Join("; ", chain.ChainStatus.Select(s => $"{s.Status}: {s.StatusInformation.Trim()}")));
    }
}
