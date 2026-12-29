// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text;
using SkyOmega.Mercury.Http;
using SkyOmega.Mercury.Tests.Fixtures;
using Xunit;

namespace SkyOmega.Mercury.Tests.Http;

/// <summary>
/// A client that leaves while its response is made (ADR-070 D5): the server sees the connection close, and cancels
/// the token the respond function got. What a query does with a cancelled token is ADR-060's.
/// </summary>
public sealed class HttpServerClientLeavesTests
{
    [Fact]
    public async Task WhenTheClientCloses_TheTokenOfItsResponseIsCancelled()
    {
        var ct = TestContext.Current.CancellationToken;
        var inProgress = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new HttpServer(["http://localhost:0/"], async (request, response, token) =>
        {
            // A response that takes as long as its client stays
            token.Register(() => cancelled.TrySetResult());
            inProgress.SetResult();
            await cancelled.Task;
            return [];
        });
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        await client.SendAsync("GET /slow HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        await inProgress.Task.WaitAsync(WireClient.Patience, ct);
        var cancelledBeforeTheClientLeft = cancelled.Task.IsCompleted;
        client.Dispose();

        await cancelled.Task.WaitAsync(WireClient.Patience, ct);
        Assert.False(cancelledBeforeTheClientLeft);
    }

    [Fact]
    public async Task ARequestThatComesWhileAnotherIsAnswered_IsNotTheClientLeaving()
    {
        var ct = TestContext.Current.CancellationToken;
        var firstInProgress = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new HttpServer(["http://localhost:0/"], async (request, response, token) =>
        {
            if (request.Url.AbsolutePath == "/first")
            {
                firstInProgress.SetResult(token);
                await release.Task;
            }
            return Encoding.UTF8.GetBytes(request.Url.AbsolutePath);
        });
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        try
        {
            // The second request reaches the server while the first is answered, and the first's response is still
            // wanted. An answer to a request sent after it shows that the server has read the second.
            await client.SendAsync("GET /first HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
            var tokenOfTheFirst = await firstInProgress.Task.WaitAsync(WireClient.Patience, ct);
            await client.SendAsync("GET /second HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
            using var other = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);
            await other.SendAsync("GET /other HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
            Assert.Equal("/other", (await other.ReadResponseAsync(ct)).Body);

            Assert.False(tokenOfTheFirst.IsCancellationRequested);
            release.SetResult();
            Assert.Equal("/first", (await client.ReadResponseAsync(ct)).Body);
            Assert.Equal("/second", (await client.ReadResponseAsync(ct)).Body);
            Assert.False(tokenOfTheFirst.IsCancellationRequested);
        }
        finally
        {
            // The server's disposal waits for the response in progress, so it is let go whatever fails before
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task AResponseThatIsWritten_LeavesItsTokenUncancelled()
    {
        var ct = TestContext.Current.CancellationToken;
        var tokens = new List<CancellationToken>();
        await using var server = new HttpServer(["http://localhost:0/"], (request, response, token) =>
        {
            lock (tokens) tokens.Add(token);
            return Task.FromResult("answered"u8.ToArray());
        });
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        await client.SendAsync("GET /one HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        var one = await client.ReadResponseAsync(ct);
        await client.SendAsync("GET /two HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        var two = await client.ReadResponseAsync(ct);

        Assert.Equal("answered", one.Body);
        Assert.Equal("answered", two.Body);
        Assert.Equal(2, tokens.Count);
        Assert.All(tokens, token => Assert.False(token.IsCancellationRequested));
    }
}
