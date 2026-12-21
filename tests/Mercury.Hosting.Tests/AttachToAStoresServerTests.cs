// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using SkyOmega.Mercury.Runtime;
using SkyOmega.Mercury.Runtime.IO;
using Xunit;

namespace SkyOmega.Mercury.Hosting.Tests;

/// <summary>
/// <c>mercury --attach</c> with a store given attaches to the server of that store, mercury-mcp or mercuryd, at the
/// store's attach socket, and names the store (ADR-065 D7, ADR-068 D3); alone, or with <c>mcp</c>, to the server of the
/// default store; with a store's name, to that store's; with a pipe's full name, to that pipe. Attaching makes no directory. mercury and the server each run as a
/// process of their own; mercury-mcp as the server is <c>MercuryMcpTests</c>'.
/// </summary>
/// <remarks>
/// Both processes have the test's own stores' directory and temporary directory: <c>--store</c> and the default store
/// are the test's, and a socket made in the temporary directory would be seen there. The test's data directory is not
/// made beforehand, as for a user that has never kept data there: the account a service runs as. On Windows the
/// stores' directory is the user's, and a pipe's name is the machine's.
/// </remarks>
public sealed class AttachToAStoresServerTests : IDisposable
{
    private readonly ServedStoresDirectory _dir = new();
    private readonly string _name = $"s{Guid.NewGuid():N}"[..9];
    private readonly string _home;
    private readonly string _tmp;
    private readonly string _store;
    private readonly IReadOnlyDictionary<string, string> _environment;

    public AttachToAStoresServerTests()
    {
        _home = Path.Combine(_dir.FullPath, "home");
        _store = Path.Combine(_dir.FullPath, _name);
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
    [InlineData("--attach --store <name>")]
    [InlineData("--store <name> --attach")]
    [InlineData("-a --store <name>")]
    [InlineData("-a <name>")]
    [InlineData("--attach -d <path>")]
    [InlineData("<path> --attach")]
    public async Task WithAStoreGiven_ItAttachesToTheServerOfThatStore_AtItsSocket(string form)
    {
        bool byName = form.Contains("<name>");
        Assert.SkipWhen(byName && OperatingSystem.IsWindows(), "The stores' directory on Windows is the user's.");
        var ct = TestContext.Current.CancellationToken;
        using var mercuryd = (await Mercuryd.Serve(_environment, port => byName
            ? ["--store", _name, "-p", port.ToString()]
            : ["-d", _store, "-p", port.ToString()], ct)).Mercuryd;
        var store = byName ? StoreNamed(_name) : _store;
        // The store's socket on Linux and macOS; on Windows the pipe named by the store's full path (ADR-068 D3).
        var socket = OperatingSystem.IsWindows() ? $"mercury-{store}" : Path.Combine(store, "mercury.sock");

        using var mercury = MercuryCli.Start(_environment,
            [.. form.Split(' ').Select(arg => arg switch { "<name>" => _name, "<path>" => _store, _ => arg })]);
        await mercury.WhenSaid("Connected to mercuryd", ct);
        mercury.Type(":store");
        mercury.EndInput();

        Assert.Equal(0, await mercury.Ended(ct));
        var output = mercury.Output.Split(Environment.NewLine);
        Assert.Equal($"Attaching to the server of {store} via pipe '{socket}'...", output[0]);
        Assert.Equal($"Connected to mercuryd (store: {store})", output[1]);
        Assert.Contains(output, line => line.Contains(store) && line != output[0] && line != output[1]); // :store's answer
        Assert.Empty(Directory.GetFileSystemEntries(_tmp, "CoreFxPipe_*"));
    }

    /// <summary>An earlier client, which read each answer up to the next prompt, waited for ever after an update or an
    /// ASK: their answer's last line did not end, so the prompt was not at the start of a line, where that client read
    /// one.</summary>
    [Fact]
    public async Task AnUpdateAndAnAsk_TypedToAnAttachedMercury_AreAnswered_AndItEnds()
    {
        var ct = TestContext.Current.CancellationToken;
        using var mercuryd =
            (await Mercuryd.Serve(_environment, port => ["-d", _store, "-p", port.ToString()], ct)).Mercuryd;

        using var mercury = MercuryCli.Start(_environment, "--attach", "-d", _store);
        await mercury.WhenSaid("Connected to mercuryd", ct);
        mercury.Type("INSERT DATA { <urn:s> <urn:p> \"typed\" }");
        mercury.Type("ASK { <urn:s> <urn:p> \"typed\" }");
        mercury.EndInput();

        Assert.Equal(0, await mercury.Ended(ct));
        var output = mercury.Output.Split(Environment.NewLine);
        Assert.Contains(output, line => line.Contains("OK - 1 triple affected"));
        Assert.Contains(output, line => line.Contains("true"));
    }

    /// <summary>A cell holding an IRI is followed by a space, so its row ends in "> " part way, as the prompt does. The
    /// client took that for the prompt, and at the end of its input it detached with the ASK's answer unread, and ended
    /// 0. It writes what the server answers as it comes.</summary>
    [Fact]
    public async Task ATableOfAnIri_AndAnAskAfterIt_TypedToAnAttachedMercury_AreBothAnswered_InTurn()
    {
        var ct = TestContext.Current.CancellationToken;
        using var mercuryd =
            (await Mercuryd.Serve(_environment, port => ["-d", _store, "-p", port.ToString()], ct)).Mercuryd;

        using var mercury = MercuryCli.Start(_environment, "--attach", "-d", _store);
        await mercury.WhenSaid("Connected to mercuryd", ct);
        mercury.Type("SELECT (<urn:x> AS ?v) WHERE {}");
        mercury.Type("ASK {}");
        mercury.EndInput();

        Assert.Equal(0, await mercury.Ended(ct));
        var output = mercury.Output.Split(Environment.NewLine);
        var row = Array.IndexOf(output, "│ <urn:x> │");
        Assert.True(row > 0, mercury.Output);
        Assert.Equal("└─────────┘", output[row + 1]);
        Assert.StartsWith("1 row (", output[row + 2]);
        Assert.Equal("mercuryd> true", output[row + 3]);
        Assert.Equal("mercuryd> Detaching...", output[^1]);
    }

    /// <summary>The server reads a :detach, answers it and closes. The client followed its write of the :detach with a
    /// flush, and a pipe's flush checks the pipe's state: when the copy of the server's output had seen the close
    /// first, the flush threw "Pipe is broken." for a line the server had read, and the client said the server had
    /// ended the session, and ended 1. On Windows that came in most attaches (196 of 200 on omega-windows; CI run
    /// 49404565285). Each of twenty attaches here detaches at the end of its input, and ends 0.</summary>
    [Fact]
    public async Task TwentyAttaches_EachDetachingAtTheEndOfItsInput_EachEnd0()
    {
        var ct = TestContext.Current.CancellationToken;
        using var mercuryd =
            (await Mercuryd.Serve(_environment, port => ["-d", _store, "-p", port.ToString()], ct)).Mercuryd;

        for (var attach = 0; attach < 20; attach++)
        {
            using var mercury = MercuryCli.Start(_environment, "--attach", "-d", _store);
            await mercury.WhenSaid("Connected to mercuryd", ct);
            mercury.EndInput();

            Assert.Equal(0, await mercury.Ended(ct));
            Assert.Equal("mercuryd> Detaching...", mercury.Output.Split(Environment.NewLine)[^1]);
        }
    }

    [Fact]
    public async Task APipesFullName_IsAttachedTo()
    {
        var ct = TestContext.Current.CancellationToken;
        using var mercuryd =
            (await Mercuryd.Serve(_environment, port => ["-d", _store, "-p", port.ToString()], ct)).Mercuryd;
        var pipe = MercuryPorts.StorePipeName(_store);

        using var mercury = MercuryCli.Start(_environment, "--attach", pipe);
        await mercury.WhenSaid("Connected to mercuryd", ct);
        mercury.EndInput();

        Assert.Equal(0, await mercury.Ended(ct));
        Assert.StartsWith($"Attaching to {pipe} via pipe '{pipe}'...", mercury.Output);
    }

    [Theory]
    [InlineData("--attach")]
    [InlineData("--attach mcp")]
    [InlineData("-a MCP")]
    public async Task WithNoStore_OrMcp_ItAttachesToTheServerOfTheDefaultStore_AndWhenNoneServesIt_NothingIsMade(string form)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stores' directory on Windows is the user's.");
        var ct = TestContext.Current.CancellationToken;
        var defaultStore = StoreNamed("mcp");

        using var mercury = MercuryCli.Start(_environment, form.Split(' '));

        Assert.Equal(1, await mercury.Ended(ct));
        Assert.Equal(
            $"Attaching to the server of {defaultStore} via pipe '{Path.Combine(defaultStore, "mercury.sock")}'...{Environment.NewLine}" +
            $"Error: Could not connect to the server of {defaultStore}. Is it running?",
            mercury.Output);
        Assert.False(Directory.Exists(_home));
    }

    [Theory]
    [InlineData("--attach -d <path>")]
    [InlineData("--attach --store <name>")]
    [InlineData("--attach <name>")]
    public async Task AStoreNothingServes_IsSaidSo_AndItIsNotMade(string form)
    {
        bool byName = form.Contains("<name>");
        Assert.SkipWhen(byName && OperatingSystem.IsWindows(), "The stores' directory on Windows is the user's.");
        var ct = TestContext.Current.CancellationToken;
        var store = byName ? StoreNamed(_name) : _store;

        using var mercury = MercuryCli.Start(_environment,
            [.. form.Split(' ').Select(arg => arg switch { "<name>" => _name, "<path>" => _store, _ => arg })]);

        Assert.Equal(1, await mercury.Ended(ct));
        Assert.EndsWith($"Error: Could not connect to the server of {store}. Is it running?", mercury.Output);
        Assert.False(Directory.Exists(store));
        Assert.False(Directory.Exists(_home));
    }

    [Fact]
    public async Task ANameAndAStore_AreRefused()
    {
        var ct = TestContext.Current.CancellationToken;

        using var mercury = MercuryCli.Start(_environment, "--attach", "mcp", "-d", _store);

        Assert.Equal(1, await mercury.Ended(ct));
        Assert.StartsWith("Error: --attach names 'mcp' and a store is given too: attach to one of them.", mercury.Errors);
        Assert.Equal("", mercury.Output);
    }

    /// <summary>A session that waits for its client's next line ends with the stop. The CLI, which waits for the
    /// user's, learns it as the session ends, not at the user's next line, and says so.</summary>
    [Fact]
    public async Task AnAttachedCli_DoesNotHoldMercurydsStop()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows stops a service with its stop request (ADR-065 Step 9).");
        var ct = TestContext.Current.CancellationToken;
        using var mercuryd =
            (await Mercuryd.Serve(_environment, port => ["-d", _store, "-p", port.ToString()], ct)).Mercuryd;
        using var mercury = MercuryCli.Start(_environment, "--attach", "-d", _store);
        await mercury.WhenSaid("Connected to mercuryd", ct);

        mercuryd.Signal(Mercuryd.Sigterm);

        Assert.Equal(0, await mercuryd.Ended(ct));
        Assert.Equal(1, await mercury.Ended(ct));
        Assert.EndsWith("Error: The server ended the session.", mercury.Output.Split(Environment.NewLine)[^1]);
    }
}
