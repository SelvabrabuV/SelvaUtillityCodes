using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using TreeckoRemote.Core.Security;

namespace TreeckoRemote.Agent.Services;

/// <summary>
/// The agent's own HTTPS certificate for same-Wi-Fi connections. Created once (ECDSA P-256,
/// self-signed) and kept as a PKCS#12 blob in the encrypted secret store, so the fingerprint that
/// phones pinned stays the same across restarts. Deleting the secret makes a new certificate,
/// and phones then have to scan the QR code again.
/// </summary>
public static class LanCertificate
{
    public const string SecretName = "lan.certificate";

    public static X509Certificate2 LoadOrCreate(ISecretStore secrets, string desktopName)
    {
        var stored = secrets.Get(SecretName);
        if (stored is not null)
        {
            try
            {
                var existing = Load(Convert.FromBase64String(stored));
                if (existing.HasPrivateKey && existing.NotAfter > DateTime.Now.AddDays(30)) return existing;
                existing.Dispose();
            }
            catch (Exception e) when (e is FormatException or CryptographicException)
            {
                // Unreadable: replace it below. Phones will need to pair the new certificate.
            }
        }

        var pfx = Create(desktopName);
        secrets.Set(SecretName, Convert.ToBase64String(pfx));
        return Load(pfx);
    }

    public static string FingerprintOf(X509Certificate2 cert) => LocalNetwork.Fingerprint(cert.RawData);

    private static byte[] Create(string desktopName)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var name = new X500DistinguishedName($"CN=Treecko Remote {Sanitize(desktopName)}");
        var req = new CertificateRequest(name, key, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddDnsName(Environment.MachineName.ToLowerInvariant());
        req.CertificateExtensions.Add(san.Build());
        // Phones pin this exact certificate, so a long lifetime avoids re-pairing; it is never
        // trusted through a certificate authority, where shorter limits would apply.
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        return cert.Export(X509ContentType.Pkcs12);
    }

    // Windows TLS (SChannel) needs a key it can open, so load it into the user key set.
    private static X509Certificate2 Load(byte[] pfx) =>
        X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet);

    private static string Sanitize(string s)
    {
        var clean = new string(s.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_' or ' ').ToArray()).Trim();
        return clean.Length == 0 ? "PC" : clean[..Math.Min(clean.Length, 40)];
    }
}
