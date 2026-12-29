// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Globalization;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace SkyOmega.Mercury.Serving;

/// <summary>
/// The certificate an endpoint serves HTTPS with (ADR-070 D9), read from the two PEM files its operator names: the
/// certificate, with the authority's intermediate certificates after it when it has them, and the certificate's key.
/// </summary>
/// <remarks>
/// <para>
/// Where the files come from is the operator's: an authority of one's own, Let's Encrypt, a cluster's secret. They
/// are read once, when the tool starts, so a renewed certificate takes effect at a restart.
/// </para>
/// <para>
/// The key file is protected by its file rights. A key under a passphrase is not read.
/// </para>
/// <para>
/// A certificate that is out of date is read all the same (ADR-070 Q6): <see cref="WhyClientsRefuseIt"/> says so, and
/// the tool passes it on to its operator.
/// </para>
/// <para>
/// <b>It is disposed when its endpoint has stopped.</b> On Windows the key is in the key store of the user the tool
/// runs as while the certificate lives (ADR-070 Q7), and the dispose takes it out again. A tool that is killed
/// leaves it there.
/// </para>
/// </remarks>
public sealed class EndpointCertificate : IDisposable
{
    private readonly X509Certificate2 _certificate;

    /// <param name="certificateFile">The certificate in PEM form, and after it the authority's intermediate
    /// certificates.</param>
    /// <param name="keyFile">The certificate's key in PEM form, under no passphrase.</param>
    /// <exception cref="IOException">A file is not there or cannot be read, the first holds no certificate, or the
    /// second holds no key that is the certificate's. The message says which, in Mercury's words.</exception>
    public EndpointCertificate(string certificateFile, string keyFile)
    {
        var certificates = TextOf(certificateFile, "certificate");
        var key = TextOf(keyFile, "certificate's key");

        var given = new X509Certificate2Collection();
        try
        {
            given.ImportFromPem(certificates);
        }
        catch (CryptographicException unreadable)
        {
            throw new IOException($"{certificateFile} holds a certificate that cannot be read: {unreadable.Message}", unreadable);
        }
        if (given.Count == 0)
            throw new IOException($"{certificateFile} holds no certificate in PEM form.");

        try
        {
            _certificate = X509Certificate2.CreateFromPem(certificates, key);
        }
        catch (ArgumentException anothersKey)
        {
            throw new IOException($"The key in {keyFile} is not the key of the certificate in {certificateFile}.", anothersKey);
        }
        catch (CryptographicException noKey)
        {
            throw new IOException($"{keyFile} holds no key that Mercury reads for the certificate in {certificateFile}: " +
                "an RSA or elliptic-curve (ECDSA) key in PEM form, of the certificate's kind, under no passphrase.", noKey);
        }

        // Windows' TLS serves with a key from one of Windows' key stores, and a key read from PEM is in none: without
        // this every handshake fails (measured, ADR-070 Q7). The key goes to the store of the user the tool runs as,
        // for as long as the certificate lives.
        if (OperatingSystem.IsWindows())
        {
            using var asRead = _certificate;
            try
            {
                _certificate = X509CertificateLoader.LoadPkcs12(asRead.Export(X509ContentType.Pkcs12), password: null);
            }
            catch (CryptographicException refused)
            {
                throw new IOException(
                    $"Windows did not take the key in {keyFile} into the key store of the user Mercury runs as: {refused.Message} " +
                    "Windows serves HTTPS with a key from that store alone, and a login that gave Windows no password, " +
                    "such as ssh with a key, cannot write to it.", refused);
            }
        }

        given.RemoveAt(0);
        Context = SslStreamCertificateContext.Create(_certificate, given, offline: true);

        var names = new List<string>();
        foreach (var extension in _certificate.Extensions)
        {
            if (extension is not X509SubjectAlternativeNameExtension alternatives)
                continue;
            names.AddRange(alternatives.EnumerateDnsNames());
            foreach (var address in alternatives.EnumerateIPAddresses())
                names.Add(address.ToString());
        }
        if (names.Count == 0)
            names.Add(_certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false));
        Names = names;
    }

    /// <summary>
    /// The certificate with its key and its intermediate certificates, as .NET's TLS takes it
    /// (<c>SparqlHttpServerOptions.Certificate</c>).
    /// </summary>
    public SslStreamCertificateContext Context { get; }

    /// <summary>
    /// The names and addresses the certificate is for: a client accepts it under one of these and no other.
    /// </summary>
    public IReadOnlyList<string> Names { get; }

    /// <summary>The first moment the certificate is valid, in UTC.</summary>
    public DateTime From => _certificate.NotBefore.ToUniversalTime();

    /// <summary>The last moment the certificate is valid, in UTC.</summary>
    public DateTime Until => _certificate.NotAfter.ToUniversalTime();

    /// <summary>
    /// Why a client refuses the certificate at <paramref name="utcNow"/>, when it is out of date; null when it is in
    /// date. The endpoint serves with it either way (ADR-070 Q6).
    /// </summary>
    public string? WhyClientsRefuseIt(DateTime utcNow) =>
        utcNow > Until ? $"The certificate's last day was {Day(Until)}: clients refuse it. Give the endpoint a renewed one, and restart."
        : utcNow < From ? $"The certificate is not valid before {Day(From)}: clients refuse it until then."
        : null;

    /// <summary>
    /// The names the certificate is for and its last day, as a tool says them at its start.
    /// </summary>
    public override string ToString() => $"{string.Join(", ", Names)}, until {Day(Until)}";

    /// <summary>
    /// Ends the certificate's use of its key, once the endpoint that serves with it has stopped. On Windows this takes
    /// the key out of the user's key store.
    /// </summary>
    public void Dispose() => _certificate.Dispose();

    private static string Day(DateTime utc) => utc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string TextOf(string file, string what)
    {
        try
        {
            return File.ReadAllText(file);
        }
        catch (Exception unread) when (unread is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            throw new IOException($"The {what} file {file} cannot be read: {unread.Message}", unread);
        }
    }
}
