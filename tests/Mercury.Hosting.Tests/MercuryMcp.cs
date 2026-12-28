// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Xunit;

namespace SkyOmega.Mercury.Hosting.Tests;

/// <summary>
/// A mercury-mcp process a test started, as an MCP client starts it: the client's messages go to its input and its
/// answers come on its output, one JSON-RPC message to a line (MCP's stdio transport), and its standard error is read
/// as it comes. Disposing it kills it if it still runs.
/// </summary>
internal sealed class MercuryMcp : IDisposable
{
    private readonly Process _process;
    private readonly ConcurrentQueue<string> _errorLines = new();
    private readonly ConcurrentDictionary<int, JsonNode> _answers = new();
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _lastId;

    private MercuryMcp(IReadOnlyDictionary<string, string> environment, string[] args)
    {
        // The test project references mercury-mcp, so its launcher is beside the tests.
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "mercury-mcp.exe" : "mercury-mcp"))
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        foreach (var (name, value) in environment)
            start.Environment[name] = value;
        _process = new Process { StartInfo = start };
        _process.ErrorDataReceived += (_, line) =>
        {
            if (line.Data is null)
                return;
            _errorLines.Enqueue(line.Data);
            if (line.Data.StartsWith("Ready.", StringComparison.Ordinal))
                _ready.TrySetResult();
        };
        // An answer has the id of the request it answers; a notification has none, and no test waits for one.
        _process.OutputDataReceived += (_, line) =>
        {
            if (line.Data is { Length: > 0 } message && JsonNode.Parse(message) is { } answer && answer["id"] is { } id)
                _answers[id.GetValue<int>()] = answer;
        };
        _process.Start();
        _process.BeginErrorReadLine();
        _process.BeginOutputReadLine();
    }

    /// <summary>Starts mercury-mcp with <paramref name="args"/>, and <paramref name="environment"/> over this process's
    /// environment.</summary>
    public static MercuryMcp Start(IReadOnlyDictionary<string, string> environment, params string[] args) =>
        new(environment, args);

    /// <summary>
    /// Starts mercury-mcp with the arguments <paramref name="args"/> gives for a free port, with
    /// <paramref name="environment"/> over this process's, waits until it is ready, and gives it and the port. When it
    /// ends saying that the port is in use, which another took after the system named it, it is started again on another
    /// port (<see cref="FreePort"/>). Fails, with what it said, when it ends for another reason.
    /// </summary>
    public static Task<(MercuryMcp Server, int Port)> Serve(IReadOnlyDictionary<string, string> environment,
        Func<int, string[]> args, CancellationToken ct) => FreePort.Start(async port =>
    {
        var server = new MercuryMcp(environment, args(port));
        if (await server.ReadyOrEnded(ct))
            return server;
        var (exitCode, errors) = (server._process.ExitCode, server.Errors);
        server.Dispose();
        if (!errors.Contains(": The port is in use."))
            Assert.Fail($"mercury-mcp ended with {exitCode} before it was ready:{Environment.NewLine}{errors}");
        return null;
    });

    /// <summary>The process's id.</summary>
    public int Id => _process.Id;

    /// <summary>What it has written to standard error so far.</summary>
    public string Errors => string.Join(Environment.NewLine, _errorLines);

    /// <summary>
    /// Opens the MCP session, as a client does: the initialize request, answered with the server's own, then the
    /// initialized notification.
    /// </summary>
    public async Task Initialize(CancellationToken ct)
    {
        await Ask("initialize", new JsonObject
        {
            ["protocolVersion"] = "2025-06-18",
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "mercury-hosting-tests", ["version"] = "1" },
        }, ct);
        Send(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" });
    }

    /// <summary>Calls its tool <paramref name="tool"/> with <paramref name="arguments"/>, and gives the text it
    /// answered.</summary>
    public async Task<string> CallTool(string tool, JsonObject arguments, CancellationToken ct)
    {
        var result = await Ask("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments }, ct);
        return string.Concat(result["content"]!.AsArray().Select(content => (string?)content!["text"]));
    }

    /// <summary>Ends its input, as a client that disconnects does: the MCP transport stops the server then.</summary>
    public void EndInput() => _process.StandardInput.Close();

    /// <summary>Its exit code, once it has ended and its standard error has been read to the end.</summary>
    public async Task<int> Ended(CancellationToken ct)
    {
        await _process.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
        return _process.ExitCode;
    }

    /// <summary>Kills it: SIGKILL on Linux and macOS, TerminateProcess on Windows.</summary>
    public void Kill() => _process.Kill();

    public void Dispose()
    {
        if (!_process.HasExited)
        {
            _process.Kill();
            _process.WaitForExit(10_000);
        }
        _process.Dispose();
    }

    /// <summary>Sends the request <paramref name="method"/>, and gives the result it is answered with. Fails, with what
    /// it said, when the answer is an error, or when it ends or does not answer within a minute.</summary>
    private async Task<JsonNode> Ask(string method, JsonObject parameters, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _lastId);
        Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters });
        var deadline = Stopwatch.StartNew();
        while (!_answers.ContainsKey(id))
        {
            if (_process.HasExited || deadline.Elapsed > TimeSpan.FromSeconds(60))
                Assert.Fail($"mercury-mcp did not answer {method}:{Environment.NewLine}{Errors}");
            await Task.Delay(20, ct); // time: asks again
        }
        var answer = _answers[id];
        if (answer["error"] is { } error)
            Assert.Fail($"mercury-mcp answered {method} with an error: {error.ToJsonString()}");
        return answer["result"]!;
    }

    private void Send(JsonObject message)
    {
        _process.StandardInput.WriteLine(message.ToJsonString());
        _process.StandardInput.Flush();
    }

    /// <summary>Whether it said it is ready, its endpoints started, before it ended.</summary>
    private async Task<bool> ReadyOrEnded(CancellationToken ct)
    {
        var ended = _process.WaitForExitAsync(ct);
        return await Task.WhenAny(_ready.Task, ended).WaitAsync(TimeSpan.FromSeconds(60), ct) == _ready.Task;
    }
}
