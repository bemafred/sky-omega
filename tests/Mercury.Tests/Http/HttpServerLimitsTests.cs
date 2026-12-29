// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text;
using SkyOmega.Mercury.Http;
using SkyOmega.Mercury.Tests.Fixtures;
using Xunit;

namespace SkyOmega.Mercury.Tests.Http;

/// <summary>
/// The limits of Mercury's HTTP server (ADR-070 D3): the size of a request's head and of its body, the time a request
/// has to arrive in, and the time a connection is kept with no request on it. A request past a limit is answered with
/// the status that names it, in words that say the limit, and its connection is closed.
/// </summary>
/// <remarks>
/// Each test gives the server a small limit and passes it. Where the limit is a time, the test waits for what the
/// server does when the time is up, and for no time of its own.
/// </remarks>
public sealed class HttpServerLimitsTests
{
    private static Task<byte[]> TheBodysLength(HttpRequest request, HttpResponse response, CancellationToken token) =>
        Task.FromResult(Encoding.UTF8.GetBytes(request.InputStream.Length.ToString()));

    [Fact]
    public async Task AHeadOfTheLimit_IsRead_AndOneByteMore_IsRefused431()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://localhost:0/"], TheBodysLength, limits: new HttpLimits { Head = 256 });
        server.Start();
        // The head is the request's line, its headers and the empty line after them
        var head = "GET / HTTP/1.1\r\nHost: localhost\r\nX-Fill: \r\n\r\n";
        var atTheLimit = head.Replace("X-Fill: ", "X-Fill: " + new string('a', 256 - head.Length));
        var past = head.Replace("X-Fill: ", "X-Fill: " + new string('a', 257 - head.Length));

        using var within = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);
        await within.SendAsync(atTheLimit, ct);
        var read = await within.ReadResponseAsync(ct);
        using var beyond = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);
        await beyond.SendAsync(past, ct);
        var refused = await beyond.ReadResponseAsync(ct);

        Assert.Equal(256, atTheLimit.Length);
        Assert.Equal(200, read.Status);
        Assert.Equal(431, refused.Status);
        Assert.Contains("at most 256 bytes", refused.Body);
        Assert.Equal("close", refused.Headers["Connection"]);
        Assert.True(await beyond.ReadsTheEndAsync(ct));
    }

    [Fact]
    public async Task ABodyOfTheLimit_IsRead_AndALengthOfOneByteMore_IsRefused413_BeforeTheBodyIsSent()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://localhost:0/"], TheBodysLength, limits: new HttpLimits { Body = 1000 });
        server.Start();

        using var within = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);
        await within.SendAsync("POST / HTTP/1.1\r\nHost: localhost\r\nContent-Length: 1000\r\n\r\n" + new string('a', 1000), ct);
        var read = await within.ReadResponseAsync(ct);
        // Only the head is sent: the refusal is of what the head says
        using var beyond = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);
        await beyond.SendAsync("POST / HTTP/1.1\r\nHost: localhost\r\nExpect: 100-continue\r\nContent-Length: 1001\r\n\r\n", ct);
        var refused = await beyond.ReadResponseAsync(ct);

        Assert.Equal("1000", read.Body);
        Assert.Equal(413, refused.Status);
        Assert.Contains("at most 1000 bytes", refused.Body);
        Assert.Equal("close", refused.Headers["Connection"]);
        Assert.True(await beyond.ReadsTheEndAsync(ct));
    }

    [Fact]
    public async Task AChunkedBody_PastTheLimit_IsRefused413_AtTheChunkThatPassesIt()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://localhost:0/"], TheBodysLength, limits: new HttpLimits { Body = 1000 });
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        // 0x3E8 is 1000 bytes, which is the limit; the next chunk's one byte is past it, and is not sent
        await client.SendAsync("POST / HTTP/1.1\r\nHost: localhost\r\nTransfer-Encoding: chunked\r\n\r\n"
            + "3E8\r\n" + new string('a', 1000) + "\r\n1\r\n", ct);
        var refused = await client.ReadResponseAsync(ct);

        Assert.Equal(413, refused.Status);
        Assert.Contains("at most 1000 bytes", refused.Body);
        Assert.True(await client.ReadsTheEndAsync(ct));
    }

    [Fact]
    public async Task AHeadThatDoesNotArriveInItsTime_IsRefused408()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://localhost:0/"], TheBodysLength,
            limits: new HttpLimits { Arrival = TimeSpan.FromMilliseconds(200) });
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        // The request's line and one header, and no more
        await client.SendAsync("GET / HTTP/1.1\r\nHost: localhost\r\n", ct);
        var refused = await client.ReadResponseAsync(ct);

        Assert.Equal(408, refused.Status);
        Assert.Contains("0.2 s", refused.Body);
        Assert.Equal("close", refused.Headers["Connection"]);
        Assert.True(await client.ReadsTheEndAsync(ct));
    }

    [Fact]
    public async Task ABodyThatStopsArriving_IsRefused408()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://localhost:0/"], TheBodysLength,
            limits: new HttpLimits { Arrival = TimeSpan.FromMilliseconds(200) });
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        // Three of the ten bytes the head says
        await client.SendAsync("POST / HTTP/1.1\r\nHost: localhost\r\nContent-Length: 10\r\n\r\nabc", ct);
        var refused = await client.ReadResponseAsync(ct);

        Assert.Equal(408, refused.Status);
        Assert.True(await client.ReadsTheEndAsync(ct));
    }

    [Fact]
    public async Task AConnectionWithNoRequestOnIt_IsClosedInOrder_WhenItsIdleTimeIsUp_AndIsSentNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://localhost:0/"], TheBodysLength,
            limits: new HttpLimits { Idle = TimeSpan.FromMilliseconds(200) });
        server.Start();

        // One connection that never sends, and one that has been answered and sends no more
        using var silent = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);
        using var answered = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);
        await answered.SendAsync("GET / HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        var response = await answered.ReadResponseAsync(ct);

        Assert.Equal(200, response.Status);
        Assert.False(response.Headers.ContainsKey("Connection"));
        Assert.True(await silent.ReadsTheEndAsync(ct));
        Assert.True(await answered.ReadsTheEndAsync(ct));
    }

    [Fact]
    public async Task AResponseThatItsClientDoesNotTake_EndsItsConnection_AndTheStopDoesNotWaitForIt()
    {
        // 64 MiB is more than the system holds for a connection whose client reads nothing, so the server's write
        // waits on the client. Without a time for it the response would be in progress for ever, and so would a stop.
        var ct = TestContext.Current.CancellationToken;
        var body = new byte[64 << 20];
        await using var server = new HttpServer(["http://localhost:0/"], (request, response, token) => Task.FromResult(body),
            limits: new HttpLimits { Departure = TimeSpan.FromMilliseconds(200) });
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        await client.SendAsync("GET / HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        var head = await client.ReadResponseAsync(ct, toAHead: true);
        // The client takes no more. The stop waits for the response, which ends when a part of it is not taken.
        await server.StopAsync().WaitAsync(WireClient.Patience, ct);

        Assert.Equal(200, head.Status);
        Assert.Equal($"{body.Length}", head.Headers["Content-Length"]);
    }

    [Fact]
    public async Task ARefusal_IsNotLostToAReset_WhenTheClientHasSentMoreThanTheServerRead()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://localhost:0/"], TheBodysLength, limits: new HttpLimits { Body = 1000 });
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        // The head says a body past the limit, and a megabyte of that body comes with it. The server refuses at the
        // head and reads no body: a connection let go with those bytes unread is reset, and the reset can reach the
        // client before it has read the refusal. Linux keeps what a connection received before its reset, so there
        // this test passes without the server's wait too (mutation run on zbook, 2026-12-28); what holds the wait on
        // every platform is ARefusedConnection_WaitsForItsClientsClose_AndNoLongerThanTheCloseTime.
        await client.SendAsync("POST / HTTP/1.1\r\nHost: localhost\r\nContent-Length: 1048576\r\n\r\n" + new string('a', 1 << 20), ct);
        var refused = await client.ReadResponseAsync(ct);
        client.Leave();

        Assert.Equal(413, refused.Status);
        Assert.True(await client.ReadsTheEndAsync(ct));
    }
}
