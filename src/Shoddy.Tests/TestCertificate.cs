// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Shoddy.Runtime;

namespace Shoddy.Tests;

/// <summary>
/// The tests' own certificate authority: a root, and a server
/// certificate for localhost and 127.0.0.1 that it signed. The tests
/// reach their TLS servers by adding the root to an engine's grants, the
/// way a host that runs its own authority does. Nothing turns certificate
/// checking off, so this is the only way in, and it is the shipped one.
/// Minted once for the test process; nothing is written to a store.
/// </summary>
public static class TestCertificate
{
    static readonly Lazy<(X509Certificate2 Root, X509Certificate2 Server)> made = new(Make);

    /// <summary>The authority's root, public part only.</summary>
    public static X509Certificate2 Root => made.Value.Root;

    /// <summary>The server's certificate, with its private key.</summary>
    public static X509Certificate2 Server => made.Value.Server;

    /// <summary>Every capability, the network among them, trusting the
    /// tests' root.</summary>
    public static Grants NetGrants() => new(Grants.Names, trustedRoots: new[] { Root });

    static (X509Certificate2, X509Certificate2) Make()
    {
        DateTimeOffset from = DateTimeOffset.UtcNow.AddDays(-1), to = DateTimeOffset.UtcNow.AddDays(30);

        using RSA rootKey = RSA.Create(2048);
        var rootReq = new CertificateRequest("CN=Shoddy Test Root", rootKey,
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        rootReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        rootReq.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        rootReq.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(rootReq.PublicKey, false));
        using X509Certificate2 rootWithKey = rootReq.CreateSelfSigned(from, to.AddDays(1));

        using RSA serverKey = RSA.Create(2048);
        var serverReq = new CertificateRequest("CN=localhost", serverKey,
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        serverReq.CertificateExtensions.Add(san.Build());
        serverReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        serverReq.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        serverReq.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        byte[] serial = RandomNumberGenerator.GetBytes(12);
        serial[0] &= 0x7f;
        using X509Certificate2 signed = serverReq.Create(rootWithKey, from, to, serial);
        using X509Certificate2 withKey = signed.CopyWithPrivateKey(serverKey);

        // On Windows an SslStream server needs a certificate with an
        // exportable private key attached, which a PFX round trip gives.
        X509Certificate2 server = X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pfx, "x"), "x");
        X509Certificate2 root = X509CertificateLoader.LoadCertificate(rootWithKey.RawData);
        return (root, server);
    }
}
