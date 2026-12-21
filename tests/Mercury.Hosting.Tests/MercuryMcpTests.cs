// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.Json.Nodes;
using SkyOmega.Mercury.Serving;
using Xunit;

namespace SkyOmega.Mercury.Hosting.Tests;

/// <summary>
/// mercury-mcp servers side by side, each on a store of its own (ADR-068 D2, D3, D4), each started as an MCP client
/// starts it: each answers from its own store over its stdio, its HTTP port and its store's attach socket, and what
/// fails one at its start leaves the other serving (ADR-068's evidence 1 to 4).
/// </summary>
/// <remarks>
/// Every process has the test's own stores' directory and temporary directory, so a server of the default store is the
/// test's, and a socket a process made in the temporary directory would be seen there. On Windows the stores'
/// directory is the user's, so the default store and a store by its name are not the test's there.
/// </remarks>
public sealed class MercuryMcpTests : IDisposable
{
    private const string Markers = "SELECT ?o WHERE { <urn:marker> <urn:of> ?o }";

    private readonly ServedStoresDirectory _dir = new();
    private readonly string _home;
    private readonly string _tmp;
    private readonly IReadOnlyDictionary<string, string> _environment;

    public MercuryMcpTests()
    {
        _home = Path.Combine(_dir.FullPath, "home");
        _tmp = Directory.CreateDirectory(Path.Combine(_dir.FullPath, "tmp")).FullName;
        _environment = new Dictionary<string, string>
        {
            // The stores' directory is under HOME on macOS, and under XDG_DATA_HOME on Linux (MercuryPaths.Store).
            [OperatingSystem.IsMacOS() ? "HOME" : "XDG_DATA_HOME"] = _home,
            ["TMPDIR"] = _tmp,
        };
    }

    public void Dispose() => _dir.Dispose();

    private string StoreNamed(string name) => OperatingSystem.IsMacOS()
        ? Path.Combine(_home, "Library", "SkyOmega", "stores", name)
        : Path.Combine(_home, "SkyOmega", "stores", name);

    [Theory]
    [InlineData("the default store's server")]
    [InlineData("the other store's server")]
    public async Task TwoServers_EachOnAStoreOfItsOwn_AnswerFromTheirOwnStoreOnly_AndTheOneLeftServesOn(string stopsFirst)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stores' directory on Windows is the user's.");
        var ct = TestContext.Current.CancellationToken;
        var other = $"s{Guid.NewGuid():N}"[..9];
        var (mcp, mcpPort) = await MercuryMcp.Serve(_environment, port => ["-p", port.ToString()], ct);
        using var _ = mcp;
        var (otherServer, otherPort) = await MercuryMcp.Serve(_environment, port => ["--store", other, "--port", port.ToString()], ct);
        using var __ = otherServer;
        await mcp.Initialize(ct);
        await otherServer.Initialize(ct);

        var written = await mcp.CallTool("mercury_update", new JsonObject { ["update"] = "INSERT DATA { <urn:marker> <urn:of> \"the default store's marker\" }" }, ct);
        var otherWritten = await otherServer.CallTool("mercury_update", new JsonObject { ["update"] = $"INSERT DATA {{ <urn:marker> <urn:of> \"{other}'s marker\" }}" }, ct);

        Assert.StartsWith("OK", written);
        Assert.StartsWith("OK", otherWritten);
        // Over each server's own HTTP port.
        var overHttp = await TheMarkersOverHttp(mcpPort, ct);
        Assert.Contains("the default store's marker", overHttp);
        Assert.DoesNotContain($"{other}'s marker", overHttp);
        var otherOverHttp = await TheMarkersOverHttp(otherPort, ct);
        Assert.Contains($"{other}'s marker", otherOverHttp);
        Assert.DoesNotContain("the default store's marker", otherOverHttp);
        // Through each store's attach socket: mercury names the store it attaches to, not the tool that serves it.
        var defaultStore = StoreNamed("mcp");
        var attached = await TheMarkersThroughAttach(["--attach"], ct);
        Assert.StartsWith($"Attaching to the server of {defaultStore} via pipe '{Path.Combine(defaultStore, "mercury.sock")}'...", attached);
        Assert.Contains("the default store's marker", attached);
        Assert.DoesNotContain($"{other}'s marker", attached);
        var otherAttached = await TheMarkersThroughAttach(["--attach", "--store", other], ct);
        Assert.StartsWith($"Attaching to the server of {StoreNamed(other)} via pipe '{Path.Combine(StoreNamed(other), "mercury.sock")}'...", otherAttached);
        Assert.Contains($"{other}'s marker", otherAttached);
        Assert.DoesNotContain("the default store's marker", otherAttached);

        // One stops, as when its client ends: the other serves on, over its stdio, its HTTP port and its socket.
        var (stopped, left, leftPort, leftMarker, leftAttach) = stopsFirst == "the default store's server"
            ? (mcp, otherServer, otherPort, $"{other}'s marker", new[] { "--attach", "--store", other })
            : (otherServer, mcp, mcpPort, "the default store's marker", new[] { "--attach" });
        stopped.EndInput();

        Assert.Equal(0, await stopped.Ended(ct));
        Assert.Contains(leftMarker, await left.CallTool("mercury_query", new JsonObject { ["query"] = Markers }, ct));
        Assert.Contains(leftMarker, await TheMarkersOverHttp(leftPort, ct));
        Assert.Contains(leftMarker, await TheMarkersThroughAttach(leftAttach, ct));
        // No socket in the temporary directory: each server's is in its store.
        Assert.Empty(Directory.GetFileSystemEntries(_tmp, "CoreFxPipe_*"));
    }

    /// <summary>
    /// Two stores of one name in two directories each have their own attach pipe. On Windows, named by the store's name
    /// alone, they shared one, and an attach reached either store (ADR-068 evidence 6).
    /// </summary>
    [Fact]
    public async Task TwoStoresOfOneName_InTwoDirectories_AreEachReachedByTheirOwnAttach()
    {
        var ct = TestContext.Current.CancellationToken;
        var x = Path.Combine(_dir.FullPath, "x", "kb");
        var y = Path.Combine(_dir.FullPath, "y", "kb");
        var (serverOfX, _) = await MercuryMcp.Serve(_environment, port => ["-d", x, "-p", port.ToString()], ct);
        using var _ = serverOfX;
        var (serverOfY, _) = await MercuryMcp.Serve(_environment, port => ["-d", y, "-p", port.ToString()], ct);
        using var __ = serverOfY;

        // Five attaches to each: of evidence 6's twenty, each reached the store asked for half the time.
        for (var attach = 0; attach < 5; attach++)
        {
            foreach (var store in new[] { x, y })
            {
                using var mercury = MercuryCli.Start(_environment, "--attach", "-d", store);
                await mercury.WhenSaid("Connected to Mercury MCP", ct);
                mercury.EndInput();
                Assert.Equal(0, await mercury.Ended(ct));
                Assert.Contains($"Connected to Mercury MCP (store: {store})", mercury.Output);
            }
        }
    }

    [Fact]
    public async Task TheSameStoreTwice_TheSecondFailsAtStart_AndTheFirstServesOn()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Path.Combine(_dir.FullPath, $"s{Guid.NewGuid():N}"[..9]);
        var (first, port) = await MercuryMcp.Serve(_environment, port => ["-d", store, "-p", port.ToString()], ct);
        using var _ = first;
        await first.Initialize(ct);
        await first.CallTool("mercury_update", new JsonObject { ["update"] = "INSERT DATA { <urn:marker> <urn:of> \"the first's marker\" }" }, ct);

        using var second = MercuryMcp.Start(_environment, "-d", store, "-p", FreePort.Name().ToString());

        Assert.Equal(1, await second.Ended(ct));
        Assert.Contains("Another mercury-mcp or mercury process is using this store.", second.Errors);
        Assert.Contains("the first's marker", await first.CallTool("mercury_query", new JsonObject { ["query"] = Markers }, ct));
        Assert.Contains("the first's marker", await TheMarkersOverHttp(port, ct));
        Assert.Contains("the first's marker", await TheMarkersThroughAttach(["--attach", "-d", store], ct));
    }

    [Fact]
    public async Task APortInUse_TheSecondServerFailsAtStart_Exits1_AndClosesItsStore()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Path.Combine(_dir.FullPath, $"s{Guid.NewGuid():N}"[..9]);
        var secondStore = Path.Combine(_dir.FullPath, $"s{Guid.NewGuid():N}"[..9]);
        var (first, port) = await MercuryMcp.Serve(_environment, port => ["-d", store, "-p", port.ToString()], ct);
        using var _ = first;

        using var second = MercuryMcp.Start(_environment, "-d", secondStore, "-p", port.ToString());

        Assert.Equal(1, await second.Ended(ct));
        Assert.Contains($"Error: The HTTP endpoint cannot listen on http://localhost:{port}/sparql: The port is in use.", second.Errors);
        // The stop is logged once the store is closed.
        var log = LogLines(secondStore);
        Assert.Contains(log, line => line.Contains(" ERR The store cannot be served: "));
        Assert.EndsWith($" INF mercury-mcp stops, process {second.Id}", log[^1]);
        await first.Initialize(ct);
        Assert.StartsWith("OK", await first.CallTool("mercury_update", new JsonObject { ["update"] = "INSERT DATA { <urn:marker> <urn:of> \"the first's marker\" }" }, ct));
        Assert.Contains("the first's marker", await TheMarkersOverHttp(port, ct));
    }

    [Fact]
    public async Task ASocketLeftByAKilledServer_DoesNotStopTheNextStart()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Path.Combine(_dir.FullPath, $"s{Guid.NewGuid():N}"[..9]);
        var (killed, _) = await MercuryMcp.Serve(_environment, port => ["-d", store, "-p", port.ToString()], ct);
        using var _ = killed;
        killed.Kill();
        await killed.Ended(ct);
        // A pipe on Windows goes with its process; a socket on Linux and macOS is a file, and stays.
        Assert.Equal(!OperatingSystem.IsWindows(), File.Exists(Path.Combine(store, "mercury.sock")));

        var (next, port) = await MercuryMcp.Serve(_environment, port => ["-d", store, "-p", port.ToString()], ct);
        using var __ = next;

        await next.Initialize(ct);
        Assert.StartsWith("OK", await next.CallTool("mercury_update", new JsonObject { ["update"] = "INSERT DATA { <urn:marker> <urn:of> \"the next's marker\" }" }, ct));
        Assert.Contains("the next's marker", await TheMarkersThroughAttach(["--attach", "-d", store], ct));
    }

    [Fact]
    public async Task AnAttachSocketThatIsRefused_FailsTheStart_NamingTheSocketAndNoPipe_AndExits1()
    {
        // A launcher's sandbox may refuse the socket, as one did on 2026-12-21. A directory with the socket's name has
        // the system refuse it too: it cannot be removed as a socket left by a killed server is, and its name is taken.
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The attach pipe on Windows is no file.");
        var ct = TestContext.Current.CancellationToken;
        var store = Path.Combine(_dir.FullPath, $"s{Guid.NewGuid():N}"[..9]);
        var socket = Directory.CreateDirectory(Path.Combine(store, "mercury.sock")).FullName;

        using var server = MercuryMcp.Start(_environment, "-d", store, "-p", FreePort.Name().ToString());

        Assert.Equal(1, await server.Ended(ct));
        Assert.Contains($"Error: The attach pipe {socket} cannot be made: ", server.Errors);
        Assert.Contains("With --no-pipe the store is served without it.", server.Errors);
        Assert.EndsWith($" INF mercury-mcp stops, process {server.Id}", LogLines(store)[^1]);
    }

    [Fact]
    public async Task WithNoPipe_ItServesOverMcpAndHttp_WhereTheAttachSocketIsRefused_AndAnAttachDoesNotReachIt()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Path.Combine(_dir.FullPath, $"s{Guid.NewGuid():N}"[..9]);
        // The socket is refused here on Linux and macOS, as in the test above. On Windows nothing refuses the pipe, and
        // the attach shows that there is none.
        if (!OperatingSystem.IsWindows())
            Directory.CreateDirectory(Path.Combine(store, "mercury.sock"));

        var (server, port) = await MercuryMcp.Serve(_environment, port => ["-d", store, "-p", port.ToString(), "--no-pipe"], ct);
        using var _ = server;
        await server.Initialize(ct);

        Assert.StartsWith("OK", await server.CallTool("mercury_update", new JsonObject { ["update"] = "INSERT DATA { <urn:marker> <urn:of> \"written with no pipe\" }" }, ct));
        Assert.Contains("written with no pipe", await server.CallTool("mercury_query", new JsonObject { ["query"] = Markers }, ct));
        Assert.Contains("written with no pipe", await TheMarkersOverHttp(port, ct));
        using var mercury = MercuryCli.Start(_environment, "--attach", "-d", store);
        Assert.Equal(1, await mercury.Ended(ct));
        Assert.DoesNotContain("Connected to Mercury MCP", mercury.Output);
        // Whoever looks for why the attach failed finds it in the store's log.
        Assert.Contains(LogLines(store), line => line.EndsWith(" INF Serving no attach pipe (--no-pipe)", StringComparison.Ordinal));
        server.EndInput();
        Assert.Equal(0, await server.Ended(ct));
    }

    // The markers as the server's HTTP endpoint answers them.
    private static async Task<string> TheMarkersOverHttp(int port, CancellationToken ct)
    {
        using var http = new HttpClient();
        return await http.GetStringAsync($"http://localhost:{port}/sparql?query={Uri.EscapeDataString(Markers)}", ct);
    }

    // The markers as mercury, attached with attach, shows them: what it says from its first line.
    private async Task<string> TheMarkersThroughAttach(string[] attach, CancellationToken ct)
    {
        using var mercury = MercuryCli.Start(_environment, attach);
        await mercury.WhenSaid("Connected to Mercury MCP", ct);
        mercury.Type(Markers);
        mercury.EndInput();
        Assert.Equal(0, await mercury.Ended(ct));
        return mercury.Output;
    }

    // Read beside a writer: Windows refuses a reader that does not share writing.
    private static string[] LogLines(string store)
    {
        using var reader = new StreamReader(new FileStream(StoreSession.LogPathFor(store), FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}
