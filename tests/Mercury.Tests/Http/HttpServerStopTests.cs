// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Net.Sockets;
using System.Text;
using SkyOmega.Mercury.Http;
using SkyOmega.Mercury.Tests.Fixtures;
using Xunit;

namespace SkyOmega.Mercury.Tests.Http;

/// <summary>
/// The stop of Mercury's HTTP server (ADR-070 D7, ADR-065 D3): it takes no connection after it begins, it lets the
/// responses in progress finish, it answers 503 to a request that comes on a kept connection meanwhile, and it closes
/// every connection in order, not by a reset. It returns when the connections have ended, since the store the
/// responses read is closed after it.
/// </summary>
/// <remarks>
/// The response in progress here waits on the test, so the test knows it is in progress when the stop begins, and
/// that the stop cannot have returned before the test lets the response go. No client here closes its side before the
/// stop has returned: a connection whose requests were all read is let go by the server alone.
/// </remarks>
public sealed class HttpServerStopTests
{
    [Fact]
    public async Task AResponseInProgress_Finishes_AndTheStopWaitsForIt()
    {
        var ct = TestContext.Current.CancellationToken;
        var inProgress = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new HttpServer(["http://localhost:0/"], async (request, response, token) =>
        {
            inProgress.SetResult();
            await release.Task;
            return "finished"u8.ToArray();
        });
        server.Start();
        var port = new Uri(server.BaseUris[0]).Port;
        using var client = await WireClient.ConnectAsync(port, ct);
        // The server's disposal waits for the response in progress, so it is let go whatever fails before
        try
        {
            await client.SendAsync("GET /slow HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
            await inProgress.Task.WaitAsync(WireClient.Patience, ct);

            var stopping = server.StopAsync();

            // No connection is taken from here on
            Assert.False(server.IsListening);
            await Assert.ThrowsAnyAsync<SocketException>(() => WireClient.ConnectAsync(port, ct));

            // The response is in progress, and the stop waits for it
            Assert.False(stopping.IsCompleted);
            release.SetResult();
            var response = await client.ReadResponseAsync(ct);
            Assert.Equal(200, response.Status);
            Assert.Equal("finished", response.Body);
            Assert.Equal("close", response.Headers["Connection"]);
            Assert.True(await client.ReadsTheEndAsync(ct));
            await stopping.WaitAsync(WireClient.Patience, ct);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task ARequestOnAKeptConnection_WhileTheStopWaits_IsAnswered503_AndAWaitingConnectionIsClosedWhenTheLastResponseIsWritten()
    {
        var ct = TestContext.Current.CancellationToken;
        var inProgress = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var given = 0;
        await using var server = new HttpServer(["http://localhost:0/"], async (request, response, token) =>
        {
            Interlocked.Increment(ref given);
            if (request.Url.AbsolutePath == "/slow")
            {
                inProgress.SetResult();
                await release.Task;
            }
            return Encoding.UTF8.GetBytes(request.Url.AbsolutePath);
        });
        server.Start();
        var port = new Uri(server.BaseUris[0]).Port;
        using var slow = await WireClient.ConnectAsync(port, ct);
        using var asks = await WireClient.ConnectAsync(port, ct);
        using var waits = await WireClient.ConnectAsync(port, ct);
        try
        {
            // Two connections that have been answered and are kept, and one whose response is in progress
            await asks.SendAsync("GET /before HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
            Assert.Equal("/before", (await asks.ReadResponseAsync(ct)).Body);
            await waits.SendAsync("GET /before HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
            Assert.Equal("/before", (await waits.ReadResponseAsync(ct)).Body);
            await slow.SendAsync("GET /slow HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
            await inProgress.Task.WaitAsync(WireClient.Patience, ct);

            var stopping = server.StopAsync();

            await asks.SendAsync("GET /meanwhile HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
            var meanwhile = await asks.ReadResponseAsync(ct);
            Assert.Equal(503, meanwhile.Status);
            Assert.Contains("The server is stopping.", meanwhile.Body);
            Assert.Equal("close", meanwhile.Headers["Connection"]);
            Assert.True(await asks.ReadsTheEndAsync(ct));
            Assert.Equal(3, given);

            release.SetResult();
            Assert.Equal("/slow", (await slow.ReadResponseAsync(ct)).Body);

            // The connection that only waited is sent nothing, and reads its end in order
            Assert.True(await waits.ReadsTheEndAsync(ct));
            Assert.True(await slow.ReadsTheEndAsync(ct));
            await stopping.WaitAsync(WireClient.Patience, ct);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task ARequestWhoseBodyHasNotCome_WhenTheStopBegins_IsAnswered503()
    {
        // The server has read the head and said 100 Continue, so it waits for the body when the stop begins. The
        // client is told that the server is stopping; a connection closed without a word would say nothing of why.
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://localhost:0/"],
            (request, response, token) => Task.FromResult("answered"u8.ToArray()));
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);
        await client.SendAsync("POST / HTTP/1.1\r\nHost: localhost\r\nContent-Length: 5\r\nExpect: 100-continue\r\n\r\n", ct);
        Assert.Equal(100, (await client.ReadResponseAsync(ct)).Status);

        var stopping = server.StopAsync();

        var refused = await client.ReadResponseAsync(ct);
        Assert.Equal(503, refused.Status);
        Assert.Contains("The server is stopping.", refused.Body);
        Assert.Equal("close", refused.Headers["Connection"]);
        Assert.True(await client.ReadsTheEndAsync(ct));
        client.Leave();
        await stopping.WaitAsync(WireClient.Patience, ct);
    }

    [Fact]
    public async Task AStop_WithNoResponseInProgress_ClosesItsWaitingConnectionsAtOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://localhost:0/"],
            (request, response, token) => Task.FromResult("answered"u8.ToArray()),
            limits: new HttpLimits { Close = 2 * WireClient.Patience });
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);
        await client.SendAsync("GET / HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        Assert.Equal("answered", (await client.ReadResponseAsync(ct)).Body);

        // The client closes nothing, and the stop returns: a connection whose requests were all read is let go by the
        // server alone. One that waited for its client's close would wait past the test's patience here.
        await server.StopAsync().WaitAsync(WireClient.Patience, ct);

        Assert.True(await client.ReadsTheEndAsync(ct));
    }

    [Fact]
    public async Task ARefusedConnection_WaitsForItsClientsClose_AndNoLongerThanTheCloseTime()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var patient = new HttpServer(["http://localhost:0/"],
            (request, response, token) => Task.FromResult("answered"u8.ToArray()),
            limits: new HttpLimits { Close = WireClient.Patience });
        await using var brief = new HttpServer(["http://localhost:0/"],
            (request, response, token) => Task.FromResult("answered"u8.ToArray()),
            limits: new HttpLimits { Close = TimeSpan.FromMilliseconds(200) });
        patient.Start();
        brief.Start();
        using var closes = await WireClient.ConnectAsync(new Uri(patient.BaseUris[0]).Port, ct);
        using var staysOpen = await WireClient.ConnectAsync(new Uri(brief.BaseUris[0]).Port, ct);

        // A request that is refused, on each. The stop of a server returns when its connections have ended.
        await closes.SendAsync("GET / HTTP/1.0\r\nHost: localhost\r\n\r\n", ct);
        Assert.Equal(505, (await closes.ReadResponseAsync(ct)).Status);
        await staysOpen.SendAsync("GET / HTTP/1.0\r\nHost: localhost\r\n\r\n", ct);
        Assert.Equal(505, (await staysOpen.ReadResponseAsync(ct)).Status);
        var patientStop = patient.StopAsync();
        var briefStop = brief.StopAsync();

        // The connection whose client stays open is let go when the close time is up
        await briefStop.WaitAsync(WireClient.Patience, ct);
        // The other waits for its client, whose close ends it
        Assert.False(patientStop.IsCompleted);
        closes.Leave();
        await patientStop.WaitAsync(WireClient.Patience, ct);
    }

    [Fact]
    public async Task ADisposal_CancelsTheResponsesInProgress_AndWaitsForNone()
    {
        var ct = TestContext.Current.CancellationToken;
        var inProgress = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = false;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = new HttpServer(["http://localhost:0/"], async (request, response, token) =>
        {
            token.Register(() => Volatile.Write(ref cancelled, true));
            inProgress.SetResult();
            await release.Task;
            return [];
        });
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);
        try
        {
            await client.SendAsync("GET /slow HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
            await inProgress.Task.WaitAsync(WireClient.Patience, ct);

            // The response is still in progress when the disposal returns: it waited for nothing. Its token is
            // cancelled by then, by the disposal itself, and not only once the connection's end has been seen.
            server.Dispose();

            Assert.True(Volatile.Read(ref cancelled));
            Assert.False(server.IsListening);
            // The connection is closed as it is: its client reads the end, or a reset
            try
            {
                Assert.True(await client.ReadsTheEndAsync(ct));
            }
            catch (SocketException)
            {
            }
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task AStoppedServersPort_IsListenedOnAgainAtOnce_AndItsDisposalThrowsNothing()
    {
        // A service that is restarted listens on its port again at once. The stopped server closed its connection
        // first, and the system keeps such a connection's port for a while after (TIME_WAIT); that does not hold the
        // port against the next listener. Another process can take the port between the stop and the next start, and
        // the start then says so: a race lost once is chance, and the test takes another port; three in a row are not.
        var ct = TestContext.Current.CancellationToken;
        for (var attempt = 1; ; attempt++)
        {
            var stopped = new HttpServer(["http://localhost:0/"],
                (request, response, token) => Task.FromResult("answered"u8.ToArray()));
            stopped.Start();
            var address = stopped.BaseUris[0];
            using var client = await WireClient.ConnectAsync(new Uri(address).Port, ct);
            await client.SendAsync("GET / HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
            Assert.Equal("answered", (await client.ReadResponseAsync(ct)).Body);
            await stopped.StopAsync().WaitAsync(WireClient.Patience, ct);
            Assert.True(await client.ReadsTheEndAsync(ct));

            await using var next = new HttpServer([address],
                (request, response, token) => Task.FromResult("answered again"u8.ToArray()));
            try
            {
                next.Start();
            }
            catch (IOException taken) when (taken.Message == "The port is in use." && attempt < 3)
            {
                continue;
            }

            // The stopped server holds nothing of the port: its disposals neither throw nor disturb the next
            await stopped.DisposeAsync();
            stopped.Dispose();
            using var again = await WireClient.ConnectAsync(new Uri(address).Port, ct);
            await again.SendAsync("GET / HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
            Assert.Equal("answered again", (await again.ReadResponseAsync(ct)).Body);
            return;
        }
    }

    [Fact]
    public async Task AStopBeforeAStart_ReturnsAtOnce_AndAServerIsStartedOnce()
    {
        await using var server = new HttpServer(["http://localhost:0/"],
            (request, response, token) => Task.FromResult<byte[]>([]));

        Assert.True(server.StopAsync().IsCompletedSuccessfully);
        Assert.False(server.IsListening);
        server.Start();
        Assert.True(server.IsListening);
        Assert.Throws<InvalidOperationException>(server.Start);
        var first = server.StopAsync();
        var second = server.StopAsync();
        await first;
        Assert.True(second.IsCompletedSuccessfully);
        Assert.Throws<InvalidOperationException>(server.Start);
    }
}
