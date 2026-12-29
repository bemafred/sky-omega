// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using SkyOmega.Mercury.Tests.Fixtures;
using Xunit;

namespace SkyOmega.Mercury.Tests.Infrastructure;

/// <summary>
/// What the tests' certificate authority leaves on the machine when a test is over: nothing.
/// </summary>
public sealed class TestAuthorityTests
{
    [Fact]
    public void OnWindows_AnIntermediateGivenToAServerIsInTheSystemsStore_AndTheAuthorityTakesItsOwnOutAgain()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Linux and macOS have no such store that .NET writes to.");
        var authority = new TestAuthority(["localhost"]);
        var both = new X509Certificate2Collection();
        both.ImportFromPemFile(authority.CertificateFile);
        using var certificate = both[0];
        using var intermediate = both[1];
        using var withItsKey = X509Certificate2.CreateFromPemFile(authority.CertificateFile, authority.KeyFile);

        // What Mercury does with a certificate's file: the certificate to serve with, and the intermediate to send
        SslStreamCertificateContext.Create(withItsKey, [intermediate], offline: true);
        var given = InAStoreOfIntermediateAuthorities(intermediate);
        authority.Dispose();
        var left = InAStoreOfIntermediateAuthorities(intermediate);

        // .NET's doing, and what an operator on Windows finds after Mercury has served with a certificate
        Assert.True(given);
        Assert.False(left);
    }

    private static bool InAStoreOfIntermediateAuthorities(X509Certificate2 certificate)
    {
        foreach (var location in new[] { StoreLocation.LocalMachine, StoreLocation.CurrentUser })
        {
            using var store = new X509Store(StoreName.CertificateAuthority, location);
            store.Open(OpenFlags.ReadOnly);
            if (store.Certificates.Contains(certificate))
                return true;
        }
        return false;
    }
}
