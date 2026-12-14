// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.IO.Pipes;
using System.Text;

namespace SkyOmega.Mercury.Runtime.IO;

/// <summary>
/// Named pipe client for connecting to a remote Mercury REPL.
/// Used by CLI to attach to running MCP or other Mercury instances.
/// </summary>
public sealed class PipeClient : IDisposable
{
    private readonly string _pipeName;
    private readonly string _serverName;
    private NamedPipeClientStream? _pipe;
    private StreamReader? _reader;
    private bool _disposed;

    /// <summary>
    /// Creates a new pipe client.
    /// </summary>
    /// <param name="pipeName">Name of the pipe to connect to.</param>
    /// <param name="serverName">Server name ("." for local).</param>
    public PipeClient(string pipeName, string serverName = ".")
    {
        _pipeName = pipeName ?? throw new ArgumentNullException(nameof(pipeName));
        _serverName = serverName;
    }

    /// <summary>
    /// Whether the client is connected.
    /// </summary>
    public bool IsConnected => _pipe?.IsConnected ?? false;

    /// <summary>
    /// The pipe name.
    /// </summary>
    public string PipeName => _pipeName;

    /// <summary>
    /// Connect to the pipe server.
    /// </summary>
    /// <param name="timeoutMs">Connection timeout in milliseconds.</param>
    /// <param name="ct">Cancellation token.</param>
    public async Task ConnectAsync(int timeoutMs = 5000, CancellationToken ct = default)
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(PipeClient));

        if (_pipe != null)
            throw new InvalidOperationException("Already connected");

        _pipe = new NamedPipeClientStream(
            _serverName,
            _pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);

        try
        {
            await _pipe.ConnectAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"Connection to pipe '{_pipeName}' timed out after {timeoutMs}ms");
        }

        _reader = new StreamReader(_pipe, Encoding.UTF8);
    }

    /// <summary>
    /// Read the welcome message after connecting.
    /// </summary>
    public async Task<string> ReadWelcomeAsync(CancellationToken ct = default)
    {
        EnsureConnected();

        var sb = new StringBuilder();

        // Read until we get an empty line (end of welcome)
        while (true)
        {
            var line = await _reader!.ReadLineAsync(ct).ConfigureAwait(false);
            if (line == null || string.IsNullOrEmpty(line))
                break;
            sb.AppendLine(line);
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Runs the server's REPL on <paramref name="input"/> and <paramref name="output"/> until the input ends or
    /// <c>:detach</c> is typed, and then until the server has closed the session.
    /// </summary>
    /// <remarks>
    /// What the server writes is copied to the output as it comes, and each line of the input is sent as it is read.
    /// The server's prompt ends no line, and a table's row can end in "> " as the prompt does, so the client does not
    /// look for the prompt: a client that waited for it before it sent the next line took such a row for it. The two
    /// run at once: a client that sent its input before it read would wait in a write while the server waits in
    /// writing an answer that nobody reads. At the end of the input the client detaches and copies until the server
    /// closes the session, so the answer to the last line is written.
    /// </remarks>
    /// <param name="input">The lines to send (defaults to Console.In).</param>
    /// <param name="output">Where the server's output is written (defaults to Console.Out).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <exception cref="IOException">The server ended the session before the client detached.</exception>
    public async Task RunInteractiveAsync(
        TextReader? input = null,
        TextWriter? output = null,
        CancellationToken ct = default)
    {
        EnsureConnected();

        input ??= Console.In;
        output ??= Console.Out;

        var welcome = await ReadWelcomeAsync(ct).ConfigureAwait(false);
        output.WriteLine(welcome);

        var copying = CopyOutputAsync(output, ct);
        var detached = false;
        while (!detached)
        {
            // A session the server ends while the user types ends the client now, not at the next line.
            var reading = Task.Run(input.ReadLine, ct);
            if (await Task.WhenAny(reading, copying).ConfigureAwait(false) == copying)
                break;

            var line = await reading.ConfigureAwait(false) ?? ":detach";
            try
            {
                // The line's bytes, and no flush after them. A pipe holds nothing to flush, and its flush checks the
                // pipe's state: a server that read a :detach, answered it and closed before the write's completion
                // ran had had its close seen by the copy, and the flush threw "Pipe is broken." for a line the server
                // already had. On Windows that came most times, and an attach that detached exited 1.
                await _pipe!.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), ct).ConfigureAwait(false);
            }
            catch (IOException)
            {
                // The server had gone before the line was written. What it wrote before it went is still copied below.
                break;
            }
            detached = line.Trim().Equals(":detach", StringComparison.OrdinalIgnoreCase);
        }

        await copying.ConfigureAwait(false);
        if (!detached)
            throw new IOException("The server ended the session.");
    }

    /// <summary>Copies what the server writes to <paramref name="output"/> as it comes, until the server closes the
    /// session.</summary>
    private async Task CopyOutputAsync(TextWriter output, CancellationToken ct)
    {
        var buffer = new char[4096];
        try
        {
            int read;
            while ((read = await _reader!.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                output.Write(buffer, 0, read);
                output.Flush();
            }
        }
        catch (IOException)
        {
            // The connection is gone, which ends the copy as the server's close does.
        }
    }

    /// <summary>
    /// Disconnect from the pipe server.
    /// </summary>
    public async Task DisconnectAsync()
    {
        if (_pipe?.IsConnected == true)
        {
            try
            {
                await _pipe.WriteAsync(Encoding.UTF8.GetBytes(":detach\n")).ConfigureAwait(false);
            }
            catch
            {
                // Ignore errors during disconnect
            }
        }

        Cleanup();
    }

    private void EnsureConnected()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(PipeClient));

        if (_pipe == null || !_pipe.IsConnected)
            throw new InvalidOperationException("Not connected");
    }

    private void Cleanup()
    {
        try { _reader?.Dispose(); } catch { }
        try { _pipe?.Dispose(); } catch { }

        _reader = null;
        _pipe = null;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        Cleanup();
    }

    /// <summary>
    /// Check if a pipe server is available.
    /// </summary>
    public static async Task<bool> IsServerAvailableAsync(string pipeName, string serverName = ".", int timeoutMs = 1000)
    {
        try
        {
            using var client = new PipeClient(pipeName, serverName);
            await client.ConnectAsync(timeoutMs).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
