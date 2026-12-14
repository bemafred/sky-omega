using System.IO.Pipes;
using SkyOmega.Mercury.Runtime.IO;
using Xunit;

namespace SkyOmega.Mercury.Tests.Repl;

/// <summary>
/// The attach pipe (<c>mercury --attach</c>) carries UTF-8 text with no byte order mark in either direction. A .NET
/// StreamReader drops a byte order mark, so each test reads the bytes at the other end of the pipe.
/// </summary>
public class AttachPipeTests
{
    [Fact]
    public async Task PipeServer_Welcome_IsTheFirstBytesOnThePipe()
    {
        var ct = TestContext.Current.CancellationToken;
        var pipeName = $"mt-{Guid.NewGuid():N}"[..16];
        using var server = new PipeServer(
            pipeName,
            () => new ReplSession(
                _ => throw new InvalidOperationException("no query in this test"),
                _ => throw new InvalidOperationException("no update in this test"),
                () => throw new InvalidOperationException("no statistics in this test"),
                () => []),
            welcomeMessage: "Welcome");
        server.Start();

        var first = new byte[7];
        await using (var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await client.ConnectAsync(5000, ct);
            await client.ReadExactlyAsync(first, ct);
        }
        await server.StopAsync();

        Assert.Equal("Welcome"u8.ToArray(), first);
    }

    [Fact]
    public async Task PipeClient_Command_IsTheFirstBytesOnThePipe()
    {
        // A Windows named pipe with no buffer completes a write only when the other end has read all of it, so the
        // server side reads each line the client sends (CRLF on Windows) to its end: the command, and the :detach the
        // client sends at the end of its input. Every wait is under one 30-second limit, so a regression fails instead
        // of hanging.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = limit.Token;
        var pipeName = $"mt-{Guid.NewGuid():N}"[..16];
        var server = new NamedPipeServerStream(
            pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var connecting = server.WaitForConnectionAsync(ct);
        using var client = new PipeClient(pipeName);
        await client.ConnectAsync(5000, ct);
        await connecting;

        // The client reads the welcome to its blank line before it sends the first line of its input.
        var running = client.RunInteractiveAsync(new StringReader(":stats\n"), TextWriter.Null, ct);
        var first = new byte[6];
        await using (server)
        {
            await server.WriteAsync("Welcome\n\n"u8.ToArray(), ct);
            await server.ReadExactlyAsync(first, ct);
            var next = new byte[1];
            do
                await server.ReadExactlyAsync(next, ct);
            while (next[0] != (byte)'\n');
            do
                await server.ReadExactlyAsync(next, ct);
            while (next[0] != (byte)'\n');
        }
        await running.WaitAsync(TimeSpan.FromSeconds(30), ct);

        Assert.Equal(":stats"u8.ToArray(), first);
    }
}
