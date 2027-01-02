// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Globalization;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using Canyala.Mercury.Runtime;
using Canyala.Mercury.Runtime.IO;
using Canyala.Mercury.Serving;
using Canyala.Mercury.Storage;
using Canyala.Mercury.Tests.Fixtures;
using Xunit;

namespace Canyala.Mercury.Hosting.Tests;

/// <summary>
/// mercuryd, run as its own process (ADR-065 Step 4): it serves one store over HTTP and its attach socket until it
/// is stopped, and watches no directory; it says the .NET it runs on, and under systemd tells systemd so, and when it
/// serves (Q6); a stop signal closes the store and writes the stop to the log; a start that fails exits with 1; a second
/// process on the store is refused, and one on its port says that the port is in use; a killed one is followed by a
/// start that serves the store.
/// </summary>
/// <remarks>
/// Each test's store has a name of its own: on Windows the attach pipe is named by the store's name, one namespace for
/// the machine, and tests run beside each other. The stop signals are Linux's and macOS's; Windows stops a service
/// with its stop request (ADR-065 Step 9).
/// </remarks>
public sealed class MercurydTests : IDisposable
{
    private readonly ServedStoresDirectory _dir = new();
    private readonly IReadOnlyDictionary<string, string> _environment;
    private readonly string _store;
    /// <summary>
    /// The test's port: the one its mercuryd serves on, once <see cref="ServeTheStore"/> has started it; until then
    /// 0, the system's choice, for a start that fails.
    /// </summary>
    private int _port;

    public MercurydTests()
    {
        _store = Path.Combine(_dir.FullPath, $"s{Guid.NewGuid():N}"[..9]);
        // A mercuryd the test kills leaves the runtime's diagnostic socket in its temporary directory: the test's own,
        // deleted with it.
        _environment = new Dictionary<string, string>
        {
            ["TMPDIR"] = Directory.CreateDirectory(Path.Combine(_dir.FullPath, "tmp")).FullName,
        };
    }

    public void Dispose() => _dir.Dispose();

    /// <summary>mercuryd on the test's store, with <paramref name="more"/>, ready, on a free port, which is the test's
    /// port from then on.</summary>
    private async Task<Mercuryd> ServeTheStore(CancellationToken ct, params string[] more)
    {
        (var mercuryd, _port) = await Mercuryd.Serve(_environment, ["-d", _store, .. more], ct);
        return mercuryd;
    }

    [Theory]
    [InlineData(false, HttpStatusCode.OK)]
    [InlineData(true, HttpStatusCode.Forbidden)]
    public async Task ItServesQueriesAndUpdatesOverHttp_AndNoUpdateWhenReadOnly(bool readOnly, HttpStatusCode updateStatus)
    {
        var ct = TestContext.Current.CancellationToken;
        using var mercuryd = readOnly ? await ServeTheStore(ct, "--read-only") : await ServeTheStore(ct);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        var update = await http.PostAsync($"http://localhost:{_port}/sparql/update",
            new StringContent("INSERT DATA { <urn:s> <urn:p> \"served\" }", Encoding.UTF8, "application/sparql-update"), ct);
        var answer = await http.GetStringAsync(
            $"http://localhost:{_port}/sparql?query={Uri.EscapeDataString("SELECT ?o WHERE { ?s ?p ?o }")}", ct);

        Assert.Equal(updateStatus, update.StatusCode);
        Assert.Equal(!readOnly, answer.Contains("served"));
    }

    [Fact]
    public async Task ItListensOnEachAddressGiven()
    {
        var ct = TestContext.Current.CancellationToken;
        using var mercuryd = await ServeTheStore(ct, "--listen", "localhost", "--listen", "127.0.0.1");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"http://localhost:{_port}/sparql", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"http://127.0.0.1:{_port}/sparql", ct)).StatusCode);
    }

    [Fact]
    public async Task ItAnswersToTheNamesGivenBesideItsAddresses_AndRefusesARequestUnderAnyOther()
    {
        // What stands in front of mercuryd, a site in a web server or an ingress, passes a request's Host on as its
        // client wrote it (ADR-070 D6). A page of another site that points its own name at this machine reaches the
        // socket under that name, and is refused.
        var ct = TestContext.Current.CancellationToken;
        using var mercuryd = await ServeTheStore(ct, "--name", "demo.example.org");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        using var named = new HttpRequestMessage(HttpMethod.Get, $"http://localhost:{_port}/sparql");
        named.Headers.Host = "demo.example.org";
        using var another = new HttpRequestMessage(HttpMethod.Get, $"http://localhost:{_port}/sparql");
        another.Headers.Host = "another.example.org";

        using var answered = await http.SendAsync(named, ct);
        using var refused = await http.SendAsync(another, ct);

        Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
        Assert.Contains("<http://demo.example.org/sparql> a sd:Service", await answered.Content.ReadAsStringAsync(ct));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("This endpoint is not another.example.org", await refused.Content.ReadAsStringAsync(ct));
    }

    [Fact]
    public async Task UnderIis_ItListensWhereIisSays_AndAnswersOnlyWhatIisPassesOn()
    {
        // IIS's module for ASP.NET Core starts mercuryd with a port and a token in its environment, connects to
        // 127.0.0.1, and adds the token to every request it passes on (measured on Windows 11, 2026-12-29). Here the
        // test is the module. Port 0 is the system's choice, which mercuryd says: IIS gives a port of its own choosing.
        var ct = TestContext.Current.CancellationToken;
        var fromIis = new Dictionary<string, string>(_environment)
        {
            ["ASPNETCORE_PORT"] = "0",
            ["ASPNETCORE_TOKEN"] = "0f8fad5b-d9cb-469f-a165-70867728950e",
        };
        using var mercuryd = Mercuryd.Start(fromIis, "-d", _store, "--iis", "--name", "demo.example.org");
        await mercuryd.WhenReady(ct);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        using var passedOn = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{mercuryd.Port}/sparql");
        passedOn.Headers.Host = "demo.example.org";
        passedOn.Headers.Add("MS-ASPNETCORE-TOKEN", "0f8fad5b-d9cb-469f-a165-70867728950e");
        using var pastIis = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{mercuryd.Port}/sparql");
        pastIis.Headers.Host = "demo.example.org";

        using var answered = await http.SendAsync(passedOn, ct);
        using var refused = await http.SendAsync(pastIis, ct);

        Assert.Contains($"  HTTP: http://127.0.0.1:{mercuryd.Port}/sparql", mercuryd.Errors);
        Assert.Contains("  IIS:     on the port IIS gave; only what IIS passes on is answered", mercuryd.Errors);
        Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
        Assert.Contains("<http://demo.example.org/sparql> a sd:Service", await answered.Content.ReadAsStringAsync(ct));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains("This endpoint answers only what the web server in front of it passes on",
            await refused.Content.ReadAsStringAsync(ct));
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public async Task UnderIis_TheLoginHandleIisGivesWithARequest_IsClosed()
    {
        // With Windows login on in IIS, its module gives mercuryd a handle to the user's login with each request: a
        // handle of mercuryd's own, its value in hexadecimal in a header, which nothing closes but mercuryd. Measured
        // under IIS, 2026-12-29: 400 handles more after 400 requests. Here the test is the module, and the login is
        // the one the test runs under. A request that came past the module has its handle left alone: its header is
        // not the module's.
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The login handle is Windows's.");
        var ct = TestContext.Current.CancellationToken;
        var fromIis = new Dictionary<string, string>(_environment)
        {
            ["ASPNETCORE_PORT"] = "0",
            ["ASPNETCORE_TOKEN"] = "0f8fad5b-d9cb-469f-a165-70867728950e",
        };
        using var mercuryd = Mercuryd.Start(fromIis, "-d", _store, "--iis");
        await mercuryd.WhenReady(ct);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        using var login = WindowsIdentity.GetCurrent();
        var ask = $"http://127.0.0.1:{mercuryd.Port}/sparql?query={Uri.EscapeDataString("ASK {}")}";
        // The first requests make mercuryd open what it keeps: they are not counted
        for (var i = 0; i < 30; i++)
        {
            using var first = new HttpRequestMessage(HttpMethod.Get, ask);
            first.Headers.Add("MS-ASPNETCORE-TOKEN", "0f8fad5b-d9cb-469f-a165-70867728950e");
            Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(first, ct)).StatusCode);
        }

        var before = mercuryd.Handles;
        for (var i = 0; i < 200; i++)
        {
            using var passedOn = new HttpRequestMessage(HttpMethod.Get, ask);
            passedOn.Headers.Add("MS-ASPNETCORE-TOKEN", "0f8fad5b-d9cb-469f-a165-70867728950e");
            passedOn.Headers.Add("MS-ASPNETCORE-WINAUTHTOKEN",
                mercuryd.Give(login.AccessToken.DangerousGetHandle()).ToString("x", CultureInfo.InvariantCulture));
            Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(passedOn, ct)).StatusCode);
        }
        var afterThePassedOn = mercuryd.Handles;
        for (var i = 0; i < 200; i++)
        {
            using var pastIis = new HttpRequestMessage(HttpMethod.Get, ask);
            pastIis.Headers.Add("MS-ASPNETCORE-WINAUTHTOKEN",
                mercuryd.Give(login.AccessToken.DangerousGetHandle()).ToString("x", CultureInfo.InvariantCulture));
            Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(pastIis, ct)).StatusCode);
        }
        var afterThosePastIis = mercuryd.Handles;

        Assert.InRange(afterThePassedOn - before, -50, 50);
        Assert.InRange(afterThosePastIis - afterThePassedOn, 150, 250);
    }

    [Fact]
    public async Task ItWatchesNoDirectory_ForItReadsNoConfigurationFile()
    {
        // The host's defaults read appsettings.json from the working directory and watched that directory, and every one
        // below it, for a change of the file. Under systemd the working directory is /: on elite, 2026-11-30, mercuryd
        // held 65,118 of its user's 65,536 inotify watches. Linux shows a process's watches in /proc.
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The inotify watches are Linux's, read from /proc.");
        var ct = TestContext.Current.CancellationToken;
        using var mercuryd = await ServeTheStore(ct);

        var watches = 0;
        foreach (var fd in Directory.GetFiles($"/proc/{mercuryd.Id}/fd"))
            if (new FileInfo(fd).LinkTarget == "anon_inode:inotify")
                watches += File.ReadLines($"/proc/{mercuryd.Id}/fdinfo/{Path.GetFileName(fd)}")
                    .Count(line => line.StartsWith("inotify wd:", StringComparison.Ordinal));

        Assert.Equal(0, watches);
    }

    [Fact]
    public async Task ItIsAttachedToOverTheStoresSocket()
    {
        var ct = TestContext.Current.CancellationToken;
        using var mercuryd = await ServeTheStore(ct);

        var (welcome, store) = await AttachAndAskTheStore(ct);

        Assert.StartsWith($"Connected to mercuryd (store: {_store})", welcome);
        Assert.Contains(_store, store);
    }

    [Fact]
    public async Task ItSaysTheDotNetItRunsOn_AsItStarts()
    {
        // A patch of .NET is most often a security fix, which a service has only once it is started again: what it
        // says as it starts goes to the service manager's log, which keeps the .NET of each start. mercuryd's launcher
        // finds the .NET this test runs on, from the same environment.
        var ct = TestContext.Current.CancellationToken;
        using var mercuryd = await ServeTheStore(ct);

        Assert.Contains(
            $"  Runtime: {RuntimeInformation.FrameworkDescription} at {Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory())}",
            mercuryd.Errors.Split(Environment.NewLine));
    }

    [Fact]
    public async Task UnderSystemd_ItsStatusSaysItsVersionAndTheDotNetItRunsOn_ThenItSaysThatItServes()
    {
        // systemctl status shows the status a service sends to systemd: mercuryd's says its version and the .NET it
        // runs on. A unit of Type=notify is started when the service sends READY=1, which mercuryd does once its
        // endpoints serve (ADR-065 Q6). Microsoft.Extensions.Hosting.Systemd takes a process for a systemd service when
        // its parent is named systemd, and sends to the socket that NOTIFY_SOCKET names. The test is that parent: the
        // shell, by a link named systemd. "$@" is not the script's last command, so the shell starts mercuryd as its
        // child and waits for it. The socket is the test's.
        Assert.SkipUnless(OperatingSystem.IsLinux(), "systemd is Linux's, and the package reads the parent's name from /proc.");
        var ct = TestContext.Current.CancellationToken;
        var notifyPath = Path.Combine(_dir.FullPath, "notify");
        using var notify = new Socket(AddressFamily.Unix, SocketType.Dgram, ProtocolType.Unspecified);
        notify.Bind(new UnixDomainSocketEndPoint(notifyPath));
        var systemd = Path.Combine(_dir.FullPath, "systemd");
        File.CreateSymbolicLink(systemd, "/bin/sh");
        var environment = new Dictionary<string, string>(_environment) { ["NOTIFY_SOCKET"] = notifyPath };

        (var mercuryd, _port) = await Mercuryd.Serve(environment, ["-d", _store], ct,
            systemd, "-c", "\"$@\"; exit $?", "systemd");
        using (mercuryd)
        {
            var told = new List<string>();
            var message = new byte[4096];
            using var waiting = CancellationTokenSource.CreateLinkedTokenSource(ct);
            waiting.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                while (told.Count == 0 || told[^1] != "READY=1")
                    told.Add(Encoding.UTF8.GetString(message, 0, await notify.ReceiveAsync(message, SocketFlags.None, waiting.Token)));
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // No READY=1 in 30 s: the assert says what systemd was told.
            }

            // A start on a port that another took after the system named it tells systemd its status too, before it
            // ends, and the next start is on another port: what counts is what the start that serves told.
            Assert.Equal(
                [
                    $"STATUS=mercuryd {ToolVersion.Of(typeof(StoreHost).Assembly)} on {RuntimeInformation.FrameworkDescription} " +
                    $"at {Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory())}",
                    "READY=1",
                ],
                told.TakeLast(2));
        }
    }

    [Theory]
    [InlineData(Mercuryd.Sigterm)]
    [InlineData(Mercuryd.Sigint)]
    public async Task AStopSignal_ClosesTheStore_WritesTheStopToTheLog_AndItExits0(int signal)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows stops a service with its stop request (ADR-065 Step 9).");
        Assert.SkipWhen(signal == Mercuryd.Sigint && Mercuryd.SigintIsIgnoredHere,
            "SIGINT is ignored in this test run, as in a command a non-interactive shell starts in the background, and " +
            "mercuryd inherits it ignored: SIGINT is not a stop signal for it then.");
        var ct = TestContext.Current.CancellationToken;
        using var mercuryd = await ServeTheStore(ct);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var update = await http.PostAsync($"http://localhost:{_port}/sparql/update",
            new StringContent("INSERT DATA { <urn:s> <urn:p> \"kept\" }", Encoding.UTF8, "application/sparql-update"), ct);
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);

        mercuryd.Signal(signal);

        Assert.Equal(0, await mercuryd.Ended(ct));
        Assert.EndsWith($" INF mercuryd stops, process {mercuryd.Id}", LogLines(_store)[^1]);
        Assert.EndsWith("mercuryd stopped.", mercuryd.Errors);
        using var reopened = StoreSession.Open(_store, "mercury-test", "9.9.9", StorageOptions.ForTesting);
        Assert.Equal(1, reopened.Pool.Active.GetStatistics().HeldCount);
    }

    /// <summary>
    /// The ways a start fails, each said on standard error with the part that failed: what is said, of the test's port.
    /// A port in use is said in Mercury's words, which are the same on every platform.
    /// </summary>
    public static TheoryData<string, string> FailedStarts => new()
    {
        { "the port is in use", "Error: The HTTP endpoint cannot listen on http://localhost:{0}/sparql: The port is in use." },
        { "the address is not the machine's", "Error: The HTTP endpoint cannot listen on http://192.0.2.1:{0}/sparql: The address 192.0.2.1 is not this machine's." },
        { "a file is where the store goes", "Error: The store cannot be opened:" },
    };

    [Theory]
    [MemberData(nameof(FailedStarts))]
    public async Task AStartThatFails_SaysWhy_ClosesWhatItOpened_AndExits1(string failure, string said)
    {
        // 192.0.2.1 is TEST-NET-1 (RFC 5737): no machine has it. Where the port does not matter it is the system's
        // choice (0), and what is said names it as it was given.
        var ct = TestContext.Current.CancellationToken;
        // A socket holds the port from when the system names it, on one of localhost's addresses
        using var holder = new TcpListener(IPAddress.Loopback, 0);
        string[] args = failure switch
        {
            "the address is not the machine's" => ["--listen", "192.0.2.1"],
            _ => [],
        };
        if (failure == "the port is in use")
        {
            holder.Start();
            _port = ((IPEndPoint)holder.LocalEndpoint).Port;
        }
        if (failure == "a file is where the store goes")
            File.WriteAllText(_store, "not a store");

        using var mercuryd = Mercuryd.Start(_environment, ["-d", _store, "-p", _port.ToString(), .. args]);

        Assert.Equal(1, await mercuryd.Ended(ct));
        Assert.Contains(string.Format(CultureInfo.InvariantCulture, said, _port), mercuryd.Errors);
        if (failure != "a file is where the store goes")
        {
            var log = LogLines(_store);
            Assert.Contains(log, line => line.Contains(" ERR The store cannot be served: "));
            Assert.EndsWith($" INF mercuryd stops, process {mercuryd.Id}", log[^1]);
        }
    }

    [Fact]
    public async Task AStoreWhoseSocketPathIsTooLongForASocket_FailsTheStart_NamingThePath_AndExits1()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "A Windows pipe has no path: it is named by the store's name.");
        var ct = TestContext.Current.CancellationToken;
        // A name of 120 bytes puts the socket's path past what an address holds: 107 bytes on Linux, 103 on macOS.
        var store = Path.Combine(_dir.FullPath, new string('s', 120));
        var socket = Path.Combine(store, "mercury.sock");

        using var mercuryd = Mercuryd.Start(_environment, "-d", store, "-p", _port.ToString());

        Assert.Equal(1, await mercuryd.Ended(ct));
        Assert.Contains($"Error: The attach pipe {socket} cannot be made: ", mercuryd.Errors);
        var log = LogLines(store);
        Assert.Contains(log, line => line.Contains(" ERR The store cannot be served: "));
        Assert.EndsWith($" INF mercuryd stops, process {mercuryd.Id}", log[^1]);
    }

    [Fact]
    public async Task ASecondProcessOnTheStore_IsRefused_AndTheFirstServesOn()
    {
        var ct = TestContext.Current.CancellationToken;
        using var first = await ServeTheStore(ct);

        using var second = Mercuryd.Start(_environment, "-d", _store, "-p", "0");

        Assert.Equal(1, await second.Ended(ct));
        Assert.Contains("A store is served by one process.", second.Errors);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"http://localhost:{_port}/sparql", ct)).StatusCode);
        var (welcome, _) = await AttachAndAskTheStore(ct); // the second never reached the first's socket
        Assert.StartsWith("Connected to mercuryd", welcome);
    }

    [Fact]
    public async Task ASecondProcessOnThePort_SaysThePortIsInUse_AndTheFirstServesOn()
    {
        // The second serves a store of its own on the first's port, which the first's sockets hold.
        var ct = TestContext.Current.CancellationToken;
        using var first = await ServeTheStore(ct);
        var anotherStore = Path.Combine(_dir.FullPath, $"s{Guid.NewGuid():N}"[..9]);

        using var second = Mercuryd.Start(_environment, "-d", anotherStore, "-p", _port.ToString());

        Assert.Equal(1, await second.Ended(ct));
        Assert.Contains($"Error: The HTTP endpoint cannot listen on http://localhost:{_port}/sparql: The port is in use.",
            second.Errors);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"http://localhost:{_port}/sparql", ct)).StatusCode);
    }

    [Fact]
    public async Task AfterAKill_ANewStartServesTheStore_WithWhatWasWritten()
    {
        var ct = TestContext.Current.CancellationToken;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        using (var killed = await ServeTheStore(ct))
        {
            var update = await http.PostAsync($"http://localhost:{_port}/sparql/update",
                new StringContent("INSERT DATA { <urn:s> <urn:p> \"before the kill\" }", Encoding.UTF8, "application/sparql-update"), ct);
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
            killed.Kill();
            await killed.Ended(ct);
            KilledStore.WaitUntilReleased(_store);
        }

        // On Linux and macOS the killed process left its socket file in the store's directory.
        using var next = await ServeTheStore(ct);

        var answer = await http.GetStringAsync(
            $"http://localhost:{_port}/sparql?query={Uri.EscapeDataString("SELECT ?o WHERE { ?s ?p ?o }")}", ct);
        Assert.Contains("before the kill", answer);
        var (welcome, _) = await AttachAndAskTheStore(ct);
        Assert.StartsWith("Connected to mercuryd", welcome);
    }

    [Fact]
    public async Task TheProfileApplies_WhenTheStoreIsMade_AndAStoreThatExistsKeepsItsOwn()
    {
        var ct = TestContext.Current.CancellationToken;
        using (var made = await ServeTheStore(ct, "--profile", "Graph"))
        {
            Assert.Contains("  Profile: Graph", made.Errors);
        }

        using var again = await ServeTheStore(ct, "--profile", "Reference");

        Assert.Contains("  Profile: Graph", again.Errors);
    }

    // The attach socket's own bytes, as the client's REPL reads them: the welcome up to the prompt, then what :store
    // answers up to the next prompt.
    private async Task<(string Welcome, string Store)> AttachAndAskTheStore(CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        await using var pipe = new NamedPipeClientStream(".", MercuryPorts.StorePipeName(_store), PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(5000, limit.Token);
        using var reader = new StreamReader(pipe, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        var welcome = await ReadUntil(reader, "mercuryd> ", limit.Token);
        await writer.WriteLineAsync(":store".AsMemory(), limit.Token);
        var store = await ReadUntil(reader, "mercuryd> ", limit.Token);
        await writer.WriteLineAsync(":detach".AsMemory(), limit.Token);
        return (welcome, store);
    }

    // Read beside a writer: a test may read while mercuryd holds the log open (Windows refuses a reader that does not
    // share writing).
    private static string[] LogLines(string store)
    {
        using var reader = new StreamReader(new FileStream(StoreSession.LogPathFor(store), FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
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
