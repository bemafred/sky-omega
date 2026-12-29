// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Security.Cryptography;
using SkyOmega.Mercury.Serving;
using SkyOmega.Mercury.Tests.Fixtures;
using Xunit;

namespace SkyOmega.Mercury.Tests.Serving;

/// <summary>
/// The certificate an endpoint serves HTTPS with, read from the two PEM files its operator names (ADR-070 D9): what
/// it is for and until when, and what a file that cannot serve is said to be, in Mercury's words.
/// </summary>
public sealed class EndpointCertificateTests : IDisposable
{
    private readonly TestAuthority _authority = new(["demo.example.org", "localhost", "192.0.2.7"],
        from: new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero), until: new DateTimeOffset(2027, 3, 1, 12, 0, 0, TimeSpan.Zero));

    public void Dispose() => _authority.Dispose();

    [Fact]
    public void ItSaysTheNamesItIsFor_AndItsLastDay_AndCarriesItsIntermediate()
    {
        using var certificate = new EndpointCertificate(_authority.CertificateFile, _authority.KeyFile);

        Assert.Equal(["demo.example.org", "localhost", "192.0.2.7"], certificate.Names);
        Assert.Equal(new DateTime(2027, 3, 1, 12, 0, 0, DateTimeKind.Utc), certificate.Until);
        Assert.Equal("demo.example.org, localhost, 192.0.2.7, until 2027-03-01", certificate.ToString());
        Assert.True(certificate.Context.TargetCertificate.HasPrivateKey);
        Assert.Equal("CN=Mercury test intermediate", Assert.Single(certificate.Context.IntermediateCertificates).Subject);
    }

    [Fact]
    public void Disposed_ItHoldsItsKeyNoLonger()
    {
        var certificate = new EndpointCertificate(_authority.CertificateFile, _authority.KeyFile);
        var held = certificate.Context.TargetCertificate;

        certificate.Dispose();

        // A certificate that was disposed has no handle: on Windows that is what takes its key out of the key store
        Assert.Equal(IntPtr.Zero, held.Handle);
    }

    [Fact]
    public void OutOfDate_ItIsReadAllTheSame_AndSaysWhyClientsRefuseIt()
    {
        using var certificate = new EndpointCertificate(_authority.CertificateFile, _authority.KeyFile);

        Assert.Null(certificate.WhyClientsRefuseIt(new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc)));
        Assert.Null(certificate.WhyClientsRefuseIt(new DateTime(2027, 3, 1, 12, 0, 0, DateTimeKind.Utc)));
        Assert.Equal("The certificate's last day was 2027-03-01: clients refuse it. Give the endpoint a renewed one, and restart.",
            certificate.WhyClientsRefuseIt(new DateTime(2027, 3, 1, 12, 0, 1, DateTimeKind.Utc)));
        Assert.Equal("The certificate is not valid before 2026-03-01: clients refuse it until then.",
            certificate.WhyClientsRefuseIt(new DateTime(2026, 2, 28, 23, 59, 59, DateTimeKind.Utc)));
    }

    [Fact]
    public void AFileThatIsNotThere_IsSaidByItsPath_AndByWhichOfTheTwoItIs()
    {
        var none = Path.Combine(_authority.Directory, "none.pem");

        var noCertificate = Assert.Throws<IOException>(() => new EndpointCertificate(none, _authority.KeyFile));
        var noKey = Assert.Throws<IOException>(() => new EndpointCertificate(_authority.CertificateFile, none));

        Assert.StartsWith($"The certificate file {none} cannot be read: ", noCertificate.Message);
        Assert.StartsWith($"The certificate's key file {none} cannot be read: ", noKey.Message);
    }

    [Fact]
    public void AFileWithNoCertificate_IsSaidToHoldNone()
    {
        // The key where the certificate goes: PEM, and no certificate
        var refused = Assert.Throws<IOException>(() => new EndpointCertificate(_authority.KeyFile, _authority.KeyFile));

        Assert.Equal($"{_authority.KeyFile} holds no certificate in PEM form.", refused.Message);
    }

    [Fact]
    public void AKeyThatIsAnotherCertificates_IsSaidNotToBeThisOnes()
    {
        var anothers = Path.Combine(_authority.Directory, "anothers-key.pem");
        using (var key = ECDsa.Create(ECCurve.NamedCurves.nistP256))
            File.WriteAllText(anothers, key.ExportPkcs8PrivateKeyPem());

        var refused = Assert.Throws<IOException>(() => new EndpointCertificate(_authority.CertificateFile, anothers));

        Assert.Equal($"The key in {anothers} is not the key of the certificate in {_authority.CertificateFile}.", refused.Message);
    }

    [Fact]
    public void AKeyFileWithNoKey_OrWithAKeyUnderAPassphrase_IsSaidToHoldNoneThatMercuryReads()
    {
        var words = $" holds no key that Mercury reads for the certificate in {_authority.CertificateFile}: " +
                    "an RSA or elliptic-curve (ECDSA) key in PEM form, of the certificate's kind, under no passphrase.";

        // The certificate where the key goes: PEM, and no key
        var noKey = Assert.Throws<IOException>(() => new EndpointCertificate(_authority.CertificateFile, _authority.CertificateFile));
        var underAPassphrase = Assert.Throws<IOException>(() => new EndpointCertificate(_authority.CertificateFile, _authority.EncryptedKeyFile));

        Assert.Equal(_authority.CertificateFile + words, noKey.Message);
        Assert.Equal(_authority.EncryptedKeyFile + words, underAPassphrase.Message);
    }
}
