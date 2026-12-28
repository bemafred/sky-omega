// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.IO.Pipes;
using System.Text;
using SkyOmega.Mercury.Abstractions;
using SkyOmega.Mercury.Runtime.IO;
using Xunit;

namespace SkyOmega.Mercury.Tests.Repl;

/// <summary>
/// The attach pipe's start and stop (ADR-065 D3): a pipe that cannot be made fails the start, and a stop returns only
/// when no session uses the store, which is closed after it.
/// </summary>
public sealed class PipeServerStartAndStopTests
{
    private static ReplSession SessionWhoseStatisticsAre(Func<StoreStatistics> statistics) => new(
        _ => throw new InvalidOperationException("no query in this test"),
        _ => throw new InvalidOperationException("no update in this test"),
        statistics,
        () => []);

    [Fact]
    public async Task APipeThatCannotBeMade_FailsTheStart()
    {
        var ct = TestContext.Current.CancellationToken;
        var pipeName = $"mt-{Guid.NewGuid():N}"[..16];
        // A pipe of this name that allows one instance, and has it: no other instance can be made.
        await using var taken = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var server = new PipeServer(pipeName, () => SessionWhoseStatisticsAre(() => new StoreStatistics()));

        // Before the fix the start made the pipe again and again, for ever: the limit makes that a failure, not a hang.
        var error = await Record.ExceptionAsync(() => Task.Run(server.Start, ct).WaitAsync(TimeSpan.FromSeconds(30), ct));

        Assert.True(error is IOException or UnauthorizedAccessException, $"The start ended with {error?.GetType().Name ?? "no exception"}.");
        Assert.False(server.IsRunning);
    }

    /// <summary>
    /// On Windows a server whose pipe name another server holds fails at its start (ADR-068 D3). Without that, both
    /// started and served the name, and Windows handed each connection to either (ADR-068 evidence 6).
    /// </summary>
    [Fact]
    public async Task OnWindows_AServerWhoseNameAnotherServerHolds_FailsAtItsStart_AndTheFirstServesOn()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(),
            "On Linux and macOS a store's socket is in the store, which one process holds, and a socket left by a kill is replaced.");
        var ct = TestContext.Current.CancellationToken;
        var pipeName = $"mt-{Guid.NewGuid():N}"[..16];
        using var first = new PipeServer(pipeName, () => SessionWhoseStatisticsAre(() => new StoreStatistics()), welcomeMessage: "first");
        first.Start();
        using var second = new PipeServer(pipeName, () => SessionWhoseStatisticsAre(() => new StoreStatistics()), welcomeMessage: "other");

        var refused = Assert.Throws<IOException>(second.Start);

        Assert.Equal("Another server holds a pipe of this name.", refused.Message);
        Assert.False(second.IsRunning);
        for (var connection = 0; connection < 5; connection++)
        {
            var welcome = new byte[5];
            await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(5000, ct);
            await client.ReadExactlyAsync(welcome, ct);
            Assert.Equal("first"u8.ToArray(), welcome);
        }
        await first.StopAsync();
    }

    /// <summary>
    /// On Windows a pipe's name has at most 250 characters after <c>\\.\pipe\</c>; a longer one fails the start, saying
    /// so, where Windows says only "Could not find a part of the path." (measured on omega-windows, 2026-12-14).
    /// </summary>
    [Fact]
    public async Task OnWindows_ANameAsLongAsAPipesNameHolds_IsServed_AndOneCharacterMoreFailsTheStart_SayingSo()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "On Linux and macOS the limit is a socket path's (StorePipeNameTests).");
        var ct = TestContext.Current.CancellationToken;
        var longest = $"mt-{Guid.NewGuid():N}".PadRight(250, 'n');
        using var server = new PipeServer(longest, () => SessionWhoseStatisticsAre(() => new StoreStatistics()), welcomeMessage: "first");
        using var tooLong = new PipeServer(longest + "n", () => SessionWhoseStatisticsAre(() => new StoreStatistics()));

        server.Start();
        var refused = Assert.Throws<IOException>(tooLong.Start);

        Assert.Equal("The name has 251 characters, and a Windows pipe's name holds 250.", refused.Message);
        Assert.False(tooLong.IsRunning);
        var welcome = new byte[5];
        await using (var client = new NamedPipeClientStream(".", longest, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await client.ConnectAsync(5000, ct);
            await client.ReadExactlyAsync(welcome, ct);
        }
        Assert.Equal("first"u8.ToArray(), welcome);
        await server.StopAsync();
    }

    [Fact]
    public async Task ACommandInProgress_RunsToItsEnd_AndItsOutputIsWritten_BeforeTheStopReturns()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = limit.Token;
        var pipeName = $"mt-{Guid.NewGuid():N}"[..16];
        var inProgress = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var server = new PipeServer(pipeName, () => SessionWhoseStatisticsAre(() =>
        {
            inProgress.SetResult();
            release.Wait(ct); // the command reads the store until the test lets it end
            return new StoreStatistics { QuadCount = 777 };
        }), welcomeMessage: "Welcome", prompt: "test> ");
        server.Start();
        // The command is let go whatever fails before, so a failure fails the test and leaves no session waiting.
        try
        {
            await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(5000, ct);
            using var reader = new StreamReader(client, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            await ReadUntil(reader, "test> ", ct);
            // The writer is closed once the command is written. The session's end breaks the pipe, and a writer
            // disposed after it flushes into the broken pipe and throws (omega-windows, Mercury.Tests in parallel,
            // 2026-11-22).
            await using (var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true })
                await writer.WriteLineAsync(":stats".AsMemory(), ct);
            await inProgress.Task.WaitAsync(ct);

            var stopping = server.StopAsync();
            await Task.Delay(300, ct); // time: room for a fault, a stop that does not wait
            Assert.False(stopping.IsCompleted, "The stop returned while a session ran a command.");

            release.Set();
            Assert.Contains("777", await reader.ReadToEndAsync(ct)); // the output, then the end of the session
            await stopping.WaitAsync(ct);
        }
        finally
        {
            release.Set();
        }
    }

    /// <summary>
    /// A stop that came after a client connected, and before the server waited for the next one, left the instance the
    /// server had made for the next connection: a client still reached the stopped server's name, and on Linux and
    /// macOS its socket stayed in the temporary directory. A client that reads the welcome and goes, with the stop at
    /// once, came in that gap in 44 of 50 runs on zbook (2026-12-14); here it runs twenty times.
    /// </summary>
    [Fact]
    public async Task AStopRightAfterAClientConnected_LeavesNoInstanceOfThePipe_SoNoClientReachesItsName()
    {
        var ct = TestContext.Current.CancellationToken;
        for (var run = 0; run < 20; run++)
        {
            var pipeName = $"mt-{Guid.NewGuid():N}"[..16];
            using var server = new PipeServer(pipeName, () => SessionWhoseStatisticsAre(() => new StoreStatistics()), welcomeMessage: "Welcome");
            server.Start();
            var welcome = new byte[7];
            await using (var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                await client.ConnectAsync(5000, ct);
                await client.ReadExactlyAsync(welcome, ct);
            }

            await server.StopAsync();

            Assert.False(await PipeClient.IsServerAvailableAsync(pipeName, timeoutMs: 100), $"A client reached the stopped server, in run {run}.");
        }
    }

    private static async Task<string> ReadUntil(StreamReader reader, string end, CancellationToken ct)
    {
        var text = new StringBuilder();
        var one = new char[1];
        while (!text.ToString().EndsWith(end, StringComparison.Ordinal))
        {
            if (await reader.ReadAsync(one.AsMemory(), ct) == 0)
                break;
            text.Append(one[0]);
        }
        return text.ToString();
    }
}
