#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0
#:property DebugType=embedded
//
// Tries the installed Sky Omega tools, before a release is published (ADR-012, Decision 3):
//   - the eight are there, and each gives the version it should;
//   - mercury-mcp writes to a store, and reads it back when it has been started again;
//   - drhook-mcp launches a program, stops at a breakpoint, reads its variables, steps, and lets it run to its end;
//   - both servers end by themselves when their client leaves.
//
// The store is one of its own, in the temporary directory. The program that is debugged is this one, started once more
// with the argument "target". Its symbols are in it: after an edit, SDK 11's dotnet run renews the program and leaves
// the last build's .pdb beside it, and drhook-mcp then runs past the breakpoint.
//
// Usage: dotnet run tools/try-tools.cs <the tools' directory> <the version each gives, as 1.12.0+a20e979c…>
// Exit codes: 0 all of it works; 1 something does not, and the last line says what.

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

if (args is ["target"])
{
    Target.Run();
    return 0;
}

var (directory, version) = (Path.GetFullPath(args[0]), args[1]);
using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
Console.WriteLine($"The tools in {directory}, on {RuntimeInformation.RuntimeIdentifier}");

try
{
    string[] tools = ["drhook-mcp", "drhook-viz-console", "drhook-viz-tui", "mercury",
                      "mercury-mcp", "mercury-sparql", "mercury-turtle", "mercuryd"];
    var installed = Directory.GetFiles(directory).Select(Path.GetFileNameWithoutExtension);
    Expect("the tools installed", string.Join(' ', tools), string.Join(' ', installed.Order(StringComparer.Ordinal)));
    foreach (var tool in tools)
    {
        var start = new ProcessStartInfo(PathOf(tool), "--version") { RedirectStandardOutput = true };
        using var asked = Process.Start(start)!;
        var answer = await asked.StandardOutput.ReadToEndAsync(limit.Token);
        Expect($"{tool} --version", $"{tool} {version}", answer.Trim());
    }

    var store = Directory.CreateTempSubdirectory("try-tools-").FullName;
    var mercury = await Server.Start(PathOf("mercury-mcp"), limit.Token, "--data", store, "--port", FreePort());
    Expect("mercury-mcp writes", "OK - 1 triple(s) affected", await mercury.Call("mercury_update",
        new() { ["update"] = "INSERT DATA { GRAPH <urn:try> { <urn:a> <urn:b> \"written before the restart\" } }" }));
    Expect("mercury-mcp ends when its client leaves, exit code", "0", await mercury.End());

    mercury = await Server.Start(PathOf("mercury-mcp"), limit.Token, "--data", store, "--port", FreePort());
    var rows = await mercury.Call("mercury_query", new() { ["query"] = "SELECT ?o WHERE { GRAPH ?g { ?s ?p ?o } }" });
    Expect("mercury-mcp, started again, reads", "\"written before the restart\"", rows.Split('\n')[1].Trim());
    Expect("mercury-mcp ends when its client leaves, exit code", "0", await mercury.End());
    Directory.Delete(store, recursive: true);

    var drhook = await Server.Start(PathOf("drhook-mcp"), limit.Token);
    var (source, line) = Target.Breakpoint();
    var stop = JsonNode.Parse(await drhook.Call("drhook_launch", new()
    {
        ["program"] = "dotnet",
        ["args"] = new JsonArray("exec", Path.Combine(AppContext.BaseDirectory, "try-tools.dll"), "target"),
        ["sourceFile"] = source,
        ["line"] = line,
        ["hypothesis"] = "it stops at the breakpoint",
    }))!;
    Expect("drhook-mcp stops the program at the breakpoint", "breakpoint", $"{stop["stoppedReason"] ?? stop}");
    Console.WriteLine($"    the program runs on {stop["lockedRuntime"]}");
    Expect("drhook-mcp reads a variable", "20", await Variable(drhook, "before"));
    Expect("drhook-mcp steps", "step", await StoppedReason(drhook, "drhook_step_over"));
    Expect("drhook-mcp reads what the step set", "21", await Variable(drhook, "after"));
    Expect("drhook-mcp lets the program run on", "processExited", await StoppedReason(drhook, "drhook_continue"));
    Expect("drhook-mcp ends when its client leaves, exit code", "0", await drhook.End());
}
catch (Exception failure)
{
    Console.WriteLine($"What the servers said:{Environment.NewLine}{string.Join(Environment.NewLine, Server.Said)}");
    Console.WriteLine($"FAILED: {failure.Message}");
    return 1;
}
Console.WriteLine("All of it works.");
return 0;

static void Expect(string what, string expected, string actual)
{
    if (actual != expected)
        throw new InvalidOperationException($"{what}: expected '{expected}', got '{actual}'");
    Console.WriteLine($"  {what}: {actual}");
}

string PathOf(string tool) => Path.Combine(directory, OperatingSystem.IsWindows() ? $"{tool}.exe" : tool);

static async Task<string> StoppedReason(Server drhook, string tool)
{
    var stop = JsonNode.Parse(await drhook.Call(tool, new()))!;
    return $"{stop["stoppedReason"] ?? stop}";
}

static async Task<string> Variable(Server drhook, string name)
{
    var answer = JsonNode.Parse(await drhook.Call("drhook_locals", new()))!;
    var named = answer["variables"]?.AsArray().FirstOrDefault(variable => $"{variable!["name"]}" == name);
    return $"{named?["value"] ?? answer}";
}

static string FreePort()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    return $"{((IPEndPoint)listener.LocalEndpoint).Port}";
}

/// <summary>An MCP server and its client: one JSON-RPC message to a line, on the server's input and output.</summary>
sealed class Server(Process process, CancellationToken limit)
{
    private int _lastId;

    /// <summary>What the servers have written to standard error.</summary>
    public static ConcurrentQueue<string> Said { get; } = new();

    public static async Task<Server> Start(string path, CancellationToken limit, params string[] arguments)
    {
        var process = Process.Start(new ProcessStartInfo(path, arguments)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        process.ErrorDataReceived += (_, line) => Said.Enqueue($"{Path.GetFileName(path)}: {line.Data}");
        process.BeginErrorReadLine();
        var server = new Server(process, limit);
        await server.Ask("initialize", new()
        {
            ["protocolVersion"] = "2025-06-18",
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "try-tools", ["version"] = "1" },
        });
        await server.Send(new() { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" });
        return server;
    }

    /// <summary>Calls a tool, and gives the text it answers.</summary>
    public async Task<string> Call(string tool, JsonObject arguments)
    {
        var result = await Ask("tools/call", new() { ["name"] = tool, ["arguments"] = arguments });
        var text = string.Concat(result["content"]!.AsArray().Select(content => $"{content!["text"]}")).Trim();
        return $"{result["isError"]}" == "true" ? throw new InvalidOperationException($"{tool}: {text}") : text;
    }

    /// <summary>Ends the server's input, as a client that leaves does, and gives the server's exit code.</summary>
    public async Task<string> End()
    {
        process.StandardInput.Close();
        await process.WaitForExitAsync(limit);
        return $"{process.ExitCode}";
    }

    private async Task<JsonNode> Ask(string method, JsonObject parameters)
    {
        var id = ++_lastId;
        await Send(new() { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters });
        while (await process.StandardOutput.ReadLineAsync(limit) is { } line)
            if (JsonNode.Parse(line)! is var message && $"{message["id"]}" == $"{id}")
                return message["result"] ?? throw new InvalidOperationException($"{method} was answered with {line}");
        throw new InvalidOperationException($"The server ended and did not answer {method}.");
    }

    private async Task Send(JsonObject message)
    {
        await process.StandardInput.WriteLineAsync(message.ToJsonString());
        await process.StandardInput.FlushAsync(limit);
    }
}

/// <summary>The program that drhook-mcp debugs.</summary>
static class Target
{
    public static void Run()
    {
        var before = Environment.GetCommandLineArgs().Length * 10;
        var after = before + 1; // the breakpoint
        Console.WriteLine(before + after);
    }

    /// <summary>This file as the compiler saw it, and the line of <see cref="Run"/>'s breakpoint in it.</summary>
    public static (string Source, int Line) Breakpoint([CallerFilePath] string source = "") =>
        (source, 1 + Array.FindIndex(File.ReadAllLines(source), line => line.EndsWith("// the breakpoint")));
}
