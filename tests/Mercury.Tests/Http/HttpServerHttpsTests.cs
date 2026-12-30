// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using SkyOmega.Mercury.Http;
using SkyOmega.Mercury.Serving;
using SkyOmega.Mercury.Tests.Fixtures;
using Xunit;

namespace SkyOmega.Mercury.Tests.Http;

/// <summary>
/// Mercury's HTTP server with a certificate (ADR-070 D9): HTTPS on every address and no HTTP beside it, a handshake
/// that .NET and the system make and that is under the server's limits and its stop, and above it the same server.
/// The client is one that trusts the test's own authority and nothing else.
/// </summary>
public sealed class HttpServerHttpsTests : IDisposable
{
    private readonly TestAuthority _authority = new(["localhost", "demo.example.org"]);
    private readonly EndpointCertificate _certificate;

    public HttpServerHttpsTests() => _certificate = new EndpointCertificate(_authority.CertificateFile, _authority.KeyFile);

    public void Dispose()
    {
        _certificate.Dispose();
        _authority.Dispose();
    }

    private SslStreamCertificateContext Certificate => _certificate.Context;

    private static Task<byte[]> TheHost(HttpRequest request, HttpResponse response, CancellationToken token) =>
        Task.FromResult(Encoding.UTF8.GetBytes(request.Url.Authority));

    [Fact]
    public async Task WithACertificate_TheServerAnswersOverTls_AndItsAddressSaysHttps()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["https://localhost:0/"], TheHost, certificate: Certificate);
        server.Start();
        var address = new Uri(server.BaseUris[0]);

        Assert.Equal("https", address.Scheme);
        Assert.NotEqual(0, address.Port);
        // The client trusts the root alone: it accepts the certificate because the server sent the intermediate too
        using var client = await WireClient.ConnectEncryptedAsync(address.Port, ct, "localhost", _authority.Root);
        await client.SendAsync("GET / HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        var first = await client.ReadResponseAsync(ct);
        // And the connection is kept, as without TLS
        await client.SendAsync("GET / HTTP/1.1\r\nHost: demo.example.org\r\n\r\n", ct);
        var second = await client.ReadResponseAsync(ct);

        Assert.Equal((200, "localhost"), (first.Status, first.Body));
        Assert.Equal((400, true), (second.Status, second.Body.Contains("This endpoint is not demo.example.org")));
    }

    [Fact]
    public async Task ARequestsAddress_IsAnHttpsAddress_AndATargetThatIsAnAddressIsOneToo()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["https://localhost:0/"],
            (request, response, token) => Task.FromResult(Encoding.UTF8.GetBytes(request.Url.ToString())), certificate: Certificate);
        server.Start();
        using var client = await WireClient.ConnectEncryptedAsync(new Uri(server.BaseUris[0]).Port, ct, "localhost", _authority.Root);

        await client.SendAsync("GET /a HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        var byHost = await client.ReadResponseAsync(ct);
        await client.SendAsync("GET https://localhost/b HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        var byTarget = await client.ReadResponseAsync(ct);
        await client.SendAsync("GET http://localhost/c HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        var ofAnotherKind = await client.ReadResponseAsync(ct);

        // What the endpoint says of itself is built from this: its service description, and whether a page is its own
        Assert.Equal("https://localhost/a", byHost.Body);
        Assert.Equal("https://localhost/b", byTarget.Body);
        Assert.Equal(400, ofAnotherKind.Status);
        Assert.Contains("a path that begins with a slash, or an https address", ofAnotherKind.Body);
    }

    [Fact]
    public async Task ACertificateWithoutItsIntermediate_IsRefusedByAClientThatTrustsTheRootAlone()
    {
        var ct = TestContext.Current.CancellationToken;
        // An authority whose intermediate no server was given: on Windows one that a server was given is in the
        // system's store from then on, and a client on the machine finds it there
        using var another = new TestAuthority(["localhost"]);
        using var alone = new EndpointCertificate(another.AloneFile, another.KeyFile);
        await using var server = new HttpServer(["https://localhost:0/"], TheHost, certificate: alone.Context);
        server.Start();

        // What the test above rests on: the intermediate reaches the client from the server, and from nowhere else
        await Assert.ThrowsAsync<AuthenticationException>(() =>
            WireClient.ConnectEncryptedAsync(new Uri(server.BaseUris[0]).Port, ct, "localhost", another.Root));
    }

    [Fact]
    public async Task ACertificate_IsAcceptedUnderItsNames_AndNoOther()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["https://localhost:0/"], TheHost, certificate: Certificate);
        server.Start();
        var port = new Uri(server.BaseUris[0]).Port;

        using (await WireClient.ConnectEncryptedAsync(port, ct, "demo.example.org", _authority.Root)) { }
        await Assert.ThrowsAsync<AuthenticationException>(() =>
            WireClient.ConnectEncryptedAsync(port, ct, "elsewhere.example", _authority.Root));
    }

    [Fact]
    public async Task PlainHttp_ToAServerWithACertificate_IsClosed_AndNothingIsAnswered()
    {
        var ct = TestContext.Current.CancellationToken;
        var given = 0;
        await using var server = new HttpServer(["https://localhost:0/"], (request, response, token) =>
        {
            Interlocked.Increment(ref given);
            return TheHost(request, response, token);
        }, certificate: Certificate);
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        await client.SendAsync("GET / HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        bool closedWithNothing;
        try
        {
            closedWithNothing = await client.ReadsTheEndAsync(ct);
        }
        catch (SocketException)
        {
            // A connection ended with the client's bytes unread is reset on some systems
            closedWithNothing = true;
        }

        Assert.True(closedWithNothing);
        Assert.Equal(0, given);
    }

    [Theory]
    [InlineData("https://localhost:0/", false, "an https address needs a certificate")]
    [InlineData("http://localhost:0/", true, "serves https alone")]
    public void AnAddress_IsHttpsWithACertificate_AndHttpWithout_OrTheServerIsNotMade(string address, bool withACertificate, string words)
    {
        var refused = Assert.Throws<ArgumentException>(() =>
            new HttpServer([address], TheHost, certificate: withACertificate ? Certificate : null));

        Assert.Contains(words, refused.Message);
        Assert.Contains(address, refused.Message);
    }

    [Fact]
    public async Task WithACertificate_EveryAddressIsHttps()
    {
        var mixed = Assert.Throws<ArgumentException>(() =>
            new HttpServer(["https://localhost:0/", "http://127.0.0.1:0/"], TheHost, certificate: Certificate));
        Assert.Contains("http://127.0.0.1:0/", mixed.Message);

        await using var server = new HttpServer(["https://localhost:0/", "https://127.0.0.1:0/"], TheHost, certificate: Certificate);
        server.Start();
        Assert.All(server.BaseUris, address => Assert.StartsWith("https://", address));
    }

    [Fact]
    public async Task TheServerOffersHttp11_AndNoOtherProtocol()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["https://localhost:0/"], TheHost, certificate: Certificate);
        server.Start();
        var port = new Uri(server.BaseUris[0]).Port;

        using (var both = await WireClient.ConnectEncryptedAsync(port, ct, "localhost", _authority.Root,
                   offers: [SslApplicationProtocol.Http2, SslApplicationProtocol.Http11]))
            Assert.Equal(SslApplicationProtocol.Http11, both.Protocol);

        // A client that speaks HTTP/2 alone is told in the handshake that the server does not
        await Assert.ThrowsAnyAsync<Exception>(() => WireClient.ConnectEncryptedAsync(port, ct, "localhost", _authority.Root,
            offers: [SslApplicationProtocol.Http2]));
    }

    [Fact]
    public async Task AHandshake_HasTheTimeARequestsHeadersHave_AndThenTheConnectionIsClosed()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["https://localhost:0/"], TheHost,
            limits: new HttpLimits { Arrival = TimeSpan.FromMilliseconds(300) }, certificate: Certificate);
        server.Start();
        // A client that connects and says nothing
        using var silent = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        var closed = await silent.ReadsTheEndAsync(ct).WaitAsync(TimeSpan.FromSeconds(10), ct);

        Assert.True(closed);
    }

    [Fact]
    public async Task AStop_DoesNotWaitForAHandshake()
    {
        var ct = TestContext.Current.CancellationToken;
        // The handshake has 30 seconds, the default
        await using var server = new HttpServer(["https://localhost:0/"], TheHost, certificate: Certificate);
        server.Start();
        // A client that stops in the middle of the handshake: it has the server's certificate, which is how the test
        // knows that the server is in the handshake, and it answers nothing more until it is let go
        var hasTheCertificate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var letGo = new ManualResetEventSlim();
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, new Uri(server.BaseUris[0]).Port, ct);
        await using var tls = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false, (_, _, _, _) =>
        {
            hasTheCertificate.SetResult();
            letGo.Wait(ct);
            return true;
        });
        // On a thread of its own: the handshake goes on, on the thread that began it, for as long as the server's
        // bytes are there when it reads, and that can be all the way into the wait above. Begun here, it would then
        // hold the thread that is to let it go.
        var handshake = Task.Run(
            () => tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "localhost" }, ct), ct);
        try
        {
            await hasTheCertificate.Task.WaitAsync(WireClient.Patience, ct);

            await server.StopAsync().WaitAsync(TimeSpan.FromSeconds(10), ct);
        }
        finally
        {
            letGo.Set();
        }

        // Let go, the client goes on and finds the server gone: in the handshake, or at its first read after it
        var gone = false;
        try
        {
            await handshake.WaitAsync(WireClient.Patience, ct);
            gone = await tls.ReadAsync(new byte[1], ct).AsTask().WaitAsync(WireClient.Patience, ct) == 0;
        }
        catch (Exception ended) when (ended is IOException or AuthenticationException)
        {
            gone = true;
        }
        Assert.True(gone);
    }

    [Fact]
    public async Task AConnectionThatTheServerCloses_EndsWithTlssOwnEnd()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["https://localhost:0/"], TheHost, certificate: Certificate);
        server.Start();
        // TLS 1.2 shows an alert record as one; in 1.3 it looks like data
        using var client = await WireClient.ConnectEncryptedAsync(new Uri(server.BaseUris[0]).Port, ct, "localhost", _authority.Root,
            versions: SslProtocols.Tls12);

        await client.SendAsync("GET / HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n", ct);
        var response = await client.ReadResponseAsync(ct);
        var ended = await client.ReadsTheEndAsync(ct);

        Assert.Equal(200, response.Status);
        Assert.True(ended);
        Assert.Equal(SslProtocols.Tls12, client.Version);
        // The last record is an alert, TLS's "nothing was cut off", and not the response's data
        Assert.Equal(21, client.RecordsFromTheServer[^1]);
    }

    [Fact]
    public async Task WhatTheServerRefuses_ItRefusesOverTlsToo_AndTheClientReadsWhy()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["https://localhost:0/"], TheHost,
            limits: new HttpLimits { Body = 10 }, certificate: Certificate);
        server.Start();
        var port = new Uri(server.BaseUris[0]).Port;

        using var twoHosts = await WireClient.ConnectEncryptedAsync(port, ct, "localhost", _authority.Root);
        await twoHosts.SendAsync("GET / HTTP/1.1\r\nHost: localhost\r\nHost: localhost\r\n\r\n", ct);
        Assert.Equal(400, (await twoHosts.ReadResponseAsync(ct)).Status);
        Assert.True(await twoHosts.ReadsTheEndAsync(ct));

        using var tooLarge = await WireClient.ConnectEncryptedAsync(port, ct, "localhost", _authority.Root);
        await tooLarge.SendAsync("POST / HTTP/1.1\r\nHost: localhost\r\nContent-Length: 11\r\n\r\n01234567890", ct);
        Assert.Equal(413, (await tooLarge.ReadResponseAsync(ct)).Status);
        Assert.True(await tooLarge.ReadsTheEndAsync(ct));
    }

    [Fact]
    public async Task AClientThatLeaves_IsSeenOverTlsToo()
    {
        var ct = TestContext.Current.CancellationToken;
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new HttpServer(["https://localhost:0/"], async (request, response, token) =>
        {
            asked.SetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            catch (OperationCanceledException)
            {
                cancelled.SetResult();
            }
            return [];
        }, certificate: Certificate);
        server.Start();
        var client = await WireClient.ConnectEncryptedAsync(new Uri(server.BaseUris[0]).Port, ct, "localhost", _authority.Root);

        await client.SendAsync("GET / HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        await asked.Task.WaitAsync(WireClient.Patience, ct);
        client.Dispose();

        await cancelled.Task.WaitAsync(WireClient.Patience, ct);
    }

    [Fact]
    public async Task AStopDuringAResponse_LetsItFinishOverTls_AndThenClosesTheConnection()
    {
        var ct = TestContext.Current.CancellationToken;
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new HttpServer(["https://localhost:0/"], async (request, response, token) =>
        {
            asked.SetResult();
            await go.Task;
            return Encoding.UTF8.GetBytes("whole");
        }, certificate: Certificate);
        server.Start();
        using var client = await WireClient.ConnectEncryptedAsync(new Uri(server.BaseUris[0]).Port, ct, "localhost", _authority.Root);

        await client.SendAsync("GET / HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        await asked.Task.WaitAsync(WireClient.Patience, ct);
        var stop = server.StopAsync();
        go.SetResult();
        var response = await client.ReadResponseAsync(ct);
        await stop.WaitAsync(WireClient.Patience, ct);

        Assert.Equal((200, "whole"), (response.Status, response.Body));
        Assert.True(await client.ReadsTheEndAsync(ct));
    }
}
