using System.Diagnostics;
using SkyOmega.Mercury.Abstractions;
using SkyOmega.Mercury.Runtime.IO;
using Xunit;

namespace SkyOmega.Mercury.Tests.Repl;

/// <summary>
/// <c>mercury --attach</c>'s client writes what the server answers as it comes, and sends each line of its input as it
/// reads it. The server's prompt ends no line, so the client cannot tell where an answer ends, and it does not try:
/// a table's row can end in "> " as the prompt does. At the end of its input it detaches, and writes what comes until
/// the server closes the session. Each test serves a session whose answers it makes itself, on a pipe of its own.
/// </summary>
public class PipeClientTests
{
    /// <summary>
    /// A cell holding an IRI or a typed literal is followed by a space, so its row ends in "> " part way. The client
    /// took that for the prompt: it wrote the rest of the table with the next answer, and at the end of its input it
    /// detached with the last answer unread.
    /// </summary>
    [Fact]
    public async Task ARowThatEndsAsThePromptDoes_IsWrittenInItsTable_AndTheAnswerAfterItFollowsIt()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = limit.Token;
        var pipeName = $"mt-{Guid.NewGuid():N}"[..16];
        using var server = new PipeServer(
            pipeName,
            () => new ReplSession(
                query => query.Contains("ASK {}", StringComparison.Ordinal)
                    ? new QueryResult { Success = true, Kind = ExecutionResultKind.Ask, AskResult = true }
                    : new QueryResult
                    {
                        Success = true,
                        Kind = ExecutionResultKind.Select,
                        Variables = ["v"],
                        Rows = [new() { ["v"] = "<urn:x>" }],
                    },
                _ => throw new InvalidOperationException("no update in this test"),
                () => throw new InvalidOperationException("no statistics in this test"),
                () => []),
            welcomeMessage: "Welcome");
        server.Start();
        using var client = new PipeClient(pipeName);
        await client.ConnectAsync(5000, ct);
        var output = new StringWriter();

        await client.RunInteractiveAsync(new StringReader("SELECT (<urn:x> AS ?v) WHERE {}\nASK {}\n"), output, ct)
            .WaitAsync(TimeSpan.FromSeconds(30), ct);

        var lines = output.ToString().Split(Environment.NewLine);
        Assert.Equal("Welcome", lines[0]);
        Assert.Equal("Type :detach to disconnect", lines[1]);
        Assert.Equal("mcp> ┌─────────┐", lines[2]);
        Assert.Equal("│ v       │", lines[3]);
        Assert.Equal("├─────────┤", lines[4]);
        Assert.Equal("│ <urn:x> │", lines[5]);
        Assert.Equal("└─────────┘", lines[6]);
        Assert.StartsWith("1 row (", lines[7]);
        Assert.Equal("mcp> true", lines[8]);
        Assert.Equal("", lines[9]);
        Assert.StartsWith(" (", lines[10]);
        Assert.Equal("mcp> Detaching...", lines[11]);
        Assert.Equal("", lines[12]);
        Assert.Equal(13, lines.Length);
    }

    /// <summary>
    /// The input ends long before the answer to its last line comes: the query takes half a second. The client
    /// detaches at the end of its input and waits for the server to close the session, so the answer is written.
    /// </summary>
    [Fact]
    public async Task TheAnswerToTheLastLine_IsWritten_ThoughTheInputEndedLongBeforeItCame()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = limit.Token;
        var pipeName = $"mt-{Guid.NewGuid():N}"[..16];
        using var server = new PipeServer(
            pipeName,
            () => new ReplSession(
                _ =>
                {
                    Thread.Sleep(TimeSpan.FromMilliseconds(500)); // time: room for a fault, a client that ends before its answer comes
                    return new QueryResult { Success = true, Kind = ExecutionResultKind.Ask, AskResult = true };
                },
                _ => throw new InvalidOperationException("no update in this test"),
                () => throw new InvalidOperationException("no statistics in this test"),
                () => []),
            welcomeMessage: "Welcome");
        server.Start();
        using var client = new PipeClient(pipeName);
        await client.ConnectAsync(5000, ct);
        var output = new StringWriter();

        await client.RunInteractiveAsync(new StringReader("ASK {}\n"), output, ct)
            .WaitAsync(TimeSpan.FromSeconds(30), ct);

        var lines = output.ToString().Split(Environment.NewLine);
        Assert.Equal("mcp> true", lines[2]);
        Assert.Equal("mcp> Detaching...", lines[^2]);
    }

    /// <summary>
    /// Four hundred lines of a kilobyte each are sent, and each is answered with a table of three hundred rows: more
    /// than a pipe holds either way. A client that sent its input before it read would wait in its write while the
    /// server waits in writing an answer that nobody reads. The client reads and sends at once, so every answer comes.
    /// </summary>
    [Fact]
    public async Task ManyLongLines_EachAnsweredWithALongTable_AreAllAnswered_NeitherSideWaitingForTheOther()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        var ct = limit.Token;
        var pipeName = $"mt-{Guid.NewGuid():N}"[..16];
        var clock = Stopwatch.StartNew();
        var asked = 0;
        var lastAsked = 0L;
        using var server = new PipeServer(
            pipeName,
            () => new ReplSession(
                _ =>
                {
                    // The session asks for a line's answer when it has read the line: how far the server got, and when.
                    Interlocked.Increment(ref asked);
                    Interlocked.Exchange(ref lastAsked, clock.ElapsedMilliseconds);
                    return new QueryResult
                    {
                        Success = true,
                        Kind = ExecutionResultKind.Select,
                        Variables = ["v"],
                        Rows = [.. Enumerable.Range(0, 300).Select(row => new Dictionary<string, string> { ["v"] = $"<urn:row-{row}>" })],
                    };
                },
                _ => throw new InvalidOperationException("no update in this test"),
                () => throw new InvalidOperationException("no statistics in this test"),
                () => []),
            welcomeMessage: "Welcome");
        server.Start();
        using var client = new PipeClient(pipeName);
        await client.ConnectAsync(5000, ct);
        var output = new StringWriter();
        var line = $"SELECT ?v WHERE {{ ?v ?p \"{new string('x', 1000)}\" }}";
        var input = string.Concat(Enumerable.Repeat(line + "\n", 400));

        try
        {
            await client.RunInteractiveAsync(new StringReader(input), output, ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
        }
        catch (Exception e) when (e is OperationCanceledException or TimeoutException)
        {
            // It ran out of its 60 s once, on CI's Windows x64 (run 49570972254), with the client still writing its
            // input. The server answers each line before it reads the next, so how many lines it had been asked for and
            // when it was last asked tell a session that had stopped from one still going, slowly.
            Assert.Fail($"The session did not end in 60 s ({e.GetType().Name}). The server was asked for " +
                        $"{Volatile.Read(ref asked)} of the 400 lines, the last at {Interlocked.Read(ref lastAsked)} ms; " +
                        $"at {clock.ElapsedMilliseconds} ms, {ThreadPool.ThreadCount} pool threads for " +
                        $"{Environment.ProcessorCount} processors, {ThreadPool.PendingWorkItemCount} work items queued.");
        }

        var lines = output.ToString().Split(Environment.NewLine);
        Assert.Equal(400, lines.Count(answer => answer.StartsWith("300 rows (", StringComparison.Ordinal)));
        Assert.Equal("mcp> Detaching...", lines[^2]);
    }
}
