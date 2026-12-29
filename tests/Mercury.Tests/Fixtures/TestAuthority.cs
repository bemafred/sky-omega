// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using SkyOmega.Mercury.Runtime;

namespace SkyOmega.Mercury.Tests.Fixtures;

/// <summary>
/// A certificate authority made for one test, with .NET's own library: a root, an intermediate authority the root
/// signed, and a certificate the intermediate signed for the names given. Its files are what an operator has from an
/// authority: the certificate with the intermediate after it, and the certificate's key, both in PEM form.
/// </summary>
/// <remarks>
/// A client that trusts <see cref="Root"/> and nothing else accepts the certificate only when the server sends the
/// intermediate with it.
/// <para>
/// On Windows, .NET gives an intermediate that a server is to send to the system's store of intermediate authorities,
/// the machine's or else the user's, and nothing takes it out again (<c>SslStreamCertificateContext</c>). A client
/// on that machine then finds it there. This authority's intermediate is the test's own, so disposing the authority
/// takes it out of both stores.
/// </para>
/// </remarks>
internal sealed class TestAuthority : IDisposable
{
    private readonly TempPath _dir;
    private readonly X509Certificate2 _intermediate;

    /// <param name="names">The DNS names and IP addresses the certificate is for.</param>
    /// <param name="from">The certificate's first moment; a day ago when null.</param>
    /// <param name="until">The certificate's last moment; in thirty days when null.</param>
    public TestAuthority(string[] names, DateTimeOffset? from = null, DateTimeOffset? until = null)
    {
        _dir = TempPath.Test("authority");
        _dir.MarkOwnership();
        var began = DateTimeOffset.UtcNow.AddDays(-400);
        var ends = DateTimeOffset.UtcNow.AddDays(400);

        using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var rootRequest = new CertificateRequest("CN=Mercury test root", rootKey, HashAlgorithmName.SHA256);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        Root = rootRequest.CreateSelfSigned(began, ends);

        using var intermediateKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var intermediateRequest = new CertificateRequest("CN=Mercury test intermediate", intermediateKey, HashAlgorithmName.SHA256);
        intermediateRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        intermediateRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        var intermediate = _intermediate = intermediateRequest.Create(Root.SubjectName, X509SignatureGenerator.CreateForECDsa(rootKey),
            began, ends, RandomNumberGenerator.GetBytes(8));

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={names[0]}", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        // For a server's use
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        var alternatives = new SubjectAlternativeNameBuilder();
        foreach (var name in names)
        {
            if (IPAddress.TryParse(name, out var address))
                alternatives.AddIpAddress(address);
            else
                alternatives.AddDnsName(name);
        }
        request.CertificateExtensions.Add(alternatives.Build());
        using var certificate = request.Create(intermediate.SubjectName, X509SignatureGenerator.CreateForECDsa(intermediateKey),
            from ?? DateTimeOffset.UtcNow.AddDays(-1), until ?? DateTimeOffset.UtcNow.AddDays(30), RandomNumberGenerator.GetBytes(8));

        CertificateFile = Path.Combine(_dir.FullPath, "certificate.pem");
        KeyFile = Path.Combine(_dir.FullPath, "key.pem");
        AloneFile = Path.Combine(_dir.FullPath, "alone.pem");
        File.WriteAllText(CertificateFile, certificate.ExportCertificatePem() + "\n" + intermediate.ExportCertificatePem() + "\n");
        File.WriteAllText(AloneFile, certificate.ExportCertificatePem() + "\n");
        File.WriteAllText(KeyFile, key.ExportPkcs8PrivateKeyPem() + "\n");
        EncryptedKeyFile = Path.Combine(_dir.FullPath, "key-under-a-passphrase.pem");
        File.WriteAllText(EncryptedKeyFile, key.ExportEncryptedPkcs8PrivateKeyPem("a passphrase",
            new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000)) + "\n");
    }

    /// <summary>The authority's root: what a client trusts.</summary>
    public X509Certificate2 Root { get; }

    /// <summary>The directory of the authority's files, for a test's own files beside them.</summary>
    public string Directory => _dir.FullPath;

    /// <summary>The certificate, and after it the intermediate.</summary>
    public string CertificateFile { get; }

    /// <summary>The certificate without the intermediate.</summary>
    public string AloneFile { get; }

    /// <summary>The certificate's key.</summary>
    public string KeyFile { get; }

    /// <summary>The certificate's key under a passphrase.</summary>
    public string EncryptedKeyFile { get; }

    /// <summary>
    /// An HTTP client that trusts this authority's root and no other, as a machine does whose operator gave it the
    /// root; or, with <paramref name="whateverTheCertificate"/>, one that takes any certificate, to see what a server
    /// serves with a certificate no client should accept.
    /// </summary>
    public HttpClient Client(bool whateverTheCertificate = false)
    {
        var handler = new SocketsHttpHandler();
        if (whateverTheCertificate)
        {
            handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        }
        else
        {
            var trust = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck };
            trust.CustomTrustStore.Add(Root);
            handler.SslOptions.CertificateChainPolicy = trust;
        }
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
    }

    public void Dispose()
    {
        if (OperatingSystem.IsWindows())
        {
            foreach (var location in new[] { StoreLocation.LocalMachine, StoreLocation.CurrentUser })
            {
                using var store = new X509Store(StoreName.CertificateAuthority, location);
                try
                {
                    store.Open(OpenFlags.ReadWrite);
                }
                catch (CryptographicException)
                {
                    // Not this login's to write, so .NET did not write there either
                    continue;
                }
                store.Remove(_intermediate);
            }
        }
        _intermediate.Dispose();
        Root.Dispose();
        _dir.Cleanup();
    }
}
