using System.Formats.Asn1;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using BubbyBeam.App.Services;

namespace BubbyBeam.App.Calibration;

/// <summary>
/// The private certificate authority that lets iPhone Safari open the calibration page over HTTPS (Safari only allows
/// the camera on secure pages, and refuses self-made certificates unless the user trusts them).
///
/// Safety limits, so trusting it on the phone cannot be abused:
/// • Created on this PC, once per Windows user; the private key never leaves it and is stored encrypted with Windows
///   DPAPI (only this Windows account can read it).
/// • Name Constraints (critical): it can only vouch for private home-network IP addresses and for the reserved,
///   never-registered name "bubbybeam.invalid". It cannot vouch for any real website.
/// • Path length 0: it cannot create other authorities.
/// • Each calibration gets a fresh server certificate valid for 2 days, for one IP address.
/// It is never installed on this PC — only (by the user, if they choose) on the phone.
/// </summary>
public sealed class CertificateAuthority : IDisposable
{
    public const string FileName = "calibration-ca.dpapi";
    public const string PermittedName = "bubbybeam.invalid";
    private static readonly byte[] Entropy = "BubbyBeam calibration CA v1"u8.ToArray();
    private const string ServerAuthOid = "1.3.6.1.5.5.7.3.1";

    /// <summary>Private IPv4 ranges (RFC 1918), link-local, and loopback.</summary>
    public static readonly (IPAddress Network, int Prefix)[] PermittedNetworks =
    [
        (IPAddress.Parse("10.0.0.0"), 8),
        (IPAddress.Parse("172.16.0.0"), 12),
        (IPAddress.Parse("192.168.0.0"), 16),
        (IPAddress.Parse("169.254.0.0"), 16),
        (IPAddress.Parse("127.0.0.0"), 8),
    ];

    private CertificateAuthority(X509Certificate2 root, bool created)
    {
        Root = root;
        WasCreated = created;
    }

    /// <summary>The CA certificate including its private key (in memory only).</summary>
    public X509Certificate2 Root { get; }
    /// <summary>True if this call made a new CA (the phone needs the one-time setup again).</summary>
    public bool WasCreated { get; }
    public byte[] PublicDer => Root.Export(X509ContentType.Cert);
    public string Name => Root.GetNameInfo(X509NameType.SimpleName, false);

    /// <summary>SHA-256 of the certificate, in the grouped form iOS shows under the certificate details.</summary>
    public string Fingerprint => string.Join(" ", Convert.ToHexString(SHA256.HashData(PublicDer)).Chunk(2).Select(c => new string(c)));

    public static bool IsPermitted(IPAddress ip)
    {
        if (ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return false;
        uint a = ToUInt(ip);
        return PermittedNetworks.Any(n => (a & Mask(n.Prefix)) == ToUInt(n.Network));
    }

    public static CertificateAuthority LoadOrCreate(string folder)
    {
        string path = Path.Combine(folder, FileName);
        if (File.Exists(path))
        {
            try
            {
                var pfx = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
                try
                {
                    var cert = X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.EphemeralKeySet);
                    if (cert.HasPrivateKey && cert.NotAfter > DateTime.Now.AddDays(30)) return new CertificateAuthority(cert, false);
                    cert.Dispose();
                    Log.Info("Calibration CA is close to expiry; making a new one.");
                }
                finally { CryptographicOperations.ZeroMemory(pfx); }
            }
            catch (CryptographicException ex)
            {
                Log.Warn($"Calibration CA could not be read ({ex.Message}); making a new one. The iPhone needs the one-time setup again.");
            }
        }
        var root = CreateRoot();
        Directory.CreateDirectory(folder);
        var bytes = root.Export(X509ContentType.Pkcs12);
        try
        {
            var protectedBytes = ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser);
            string tmp = path + ".tmp";
            File.WriteAllBytes(tmp, protectedBytes);
            File.Move(tmp, path, overwrite: true);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        Log.Info("Created calibration CA " + root.Subject);
        return new CertificateAuthority(root, true);
    }

    /// <summary>Removes the stored CA (Settings › reset). The phone's copy then no longer matches anything.</summary>
    public static bool Delete(string folder)
    {
        string path = Path.Combine(folder, FileName);
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }

    private static X509Certificate2 CreateRoot()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string id = Convert.ToHexString(RandomNumberGenerator.GetBytes(3));
        var req = new CertificateRequest($"CN=BubbyBeam Local Calibration {id}, O=BubbyBeam", key, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));
        req.CertificateExtensions.Add(BuildNameConstraints());
        var now = DateTimeOffset.UtcNow;
        return req.CreateSelfSigned(now.AddDays(-1), now.AddYears(10));
    }

    /// <summary>A fresh server certificate for one IP address, valid for <paramref name="validity"/> (default 2 days).
    /// The key is put in a temporary Windows key container (TLS on Windows cannot use purely in-memory keys);
    /// it is deleted when the returned certificate is disposed.</summary>
    public X509Certificate2 IssueServerCertificate(IPAddress ip, TimeSpan? validity = null) => Issue(ip, null, validity);

    /// <summary>Test hook: issue for any IP or DNS name (used to prove the constraints are enforced).</summary>
    internal X509Certificate2 Issue(IPAddress? ip, string? dnsName, TimeSpan? validity = null)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        // CN inside the permitted name: chain engines check a CN against dNSName constraints. Hostname matching uses the SAN.
        var req = new CertificateRequest($"CN={PermittedName}", key, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(ServerAuthOid)], false));
        var san = new SubjectAlternativeNameBuilder();
        if (ip != null) san.AddIpAddress(ip);
        if (dnsName != null) san.AddDnsName(dnsName);
        req.CertificateExtensions.Add(san.Build(true));
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));
        req.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(Root, true, false));
        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F;
        var now = DateTimeOffset.UtcNow;
        var notAfter = now + (validity ?? TimeSpan.FromDays(2));
        if (notAfter > Root.NotAfter) notAfter = Root.NotAfter;
        using var pub = req.Create(Root, now.AddHours(-1), notAfter, serial);
        using var withKey = pub.CopyWithPrivateKey(key);
        var pfx = withKey.Export(X509ContentType.Pkcs12);
        try { return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
    }

    /// <summary>RFC 5280 NameConstraints: permitted iPAddress ranges + dNSName/rfc822Name "bubbybeam.invalid".</summary>
    internal static X509Extension BuildNameConstraints()
    {
        var w = new AsnWriter(AsnEncodingRules.DER);
        using (w.PushSequence())
        using (w.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)))      // permittedSubtrees [0]
        {
            foreach (var (net, prefix) in PermittedNetworks)
            {
                using (w.PushSequence())
                {
                    var b = new byte[8];
                    net.GetAddressBytes().CopyTo(b, 0);
                    uint m = Mask(prefix);
                    b[4] = (byte)(m >> 24); b[5] = (byte)(m >> 16); b[6] = (byte)(m >> 8); b[7] = (byte)m;
                    w.WriteOctetString(b, new Asn1Tag(TagClass.ContextSpecific, 7));        // iPAddress [7]
                }
            }
            using (w.PushSequence()) w.WriteCharacterString(UniversalTagNumber.IA5String, PermittedName, new Asn1Tag(TagClass.ContextSpecific, 2));   // dNSName [2]
            using (w.PushSequence()) w.WriteCharacterString(UniversalTagNumber.IA5String, PermittedName, new Asn1Tag(TagClass.ContextSpecific, 1));   // rfc822Name [1]
        }
        return new X509Extension("2.5.29.30", w.Encode(), true);
    }

    private static uint Mask(int prefix) => prefix == 0 ? 0 : uint.MaxValue << (32 - prefix);

    private static uint ToUInt(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
    }

    public void Dispose() => Root.Dispose();
}
