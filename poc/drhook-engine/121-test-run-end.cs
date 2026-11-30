#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0
#:property PublishAot=false
//
// DrHook probe 121 — a test run's end (ADR-016 Step 2, decision 6.1) ===============================================
//
// Question: when DrHook debugs a test run, as 6.1 decides ("remove the breakpoints and continue to the end of the
// run"), does the run end by itself and report, and does DrHook stay usable for the next session? 6.1 decided that end
// for a failing test under MTP and under VSTest without a measurement, and Step 2 also names DrHook's own test host as
// a target. This probe measures the three.
//
// What a first run showed (2026-11-30, omega, one round at 17737f9, the break lines then misplaced by the probe): after
// the breakpoints were cleared, a continue stopped at a first-chance exception, in xunit's Assert.Equal (the VSTest
// target's failing test) and in DrHook's own test host (its test's own work). DebugSession.WaitForStop surfaces every
// exception stop, of every phase, while no exception filter is armed; drhook_break_clear arms none, and nothing in
// DRHOOK.md or the tools' descriptions says so. So "continue to the end" stops at each exception the run throws, even
// one the run catches itself. The probe therefore does what an operator can do with today's tools: it continues through
// each exception stop, counts them by phase and frame, and then reads the end. A second run (one round, the lines
// right) stopped 8 times after the clear in each scenario, the first at FirstChance in the failing assertion for the
// two targets, and read the attached testhost's end as unknown on macOS; the hypothesis below says so.
//
// Construction: the real drhook-mcp, spoken to over MCP stdio as Claude Code speaks to it, started as
// `dotnet exec <drhook-mcp.dll>` from a build at a named commit (args[0]). Each session runs in its own debugger worker,
// as in production (ADR-016 6.7). One drhook-mcp serves every session, in rounds; each round runs the three scenarios
// in this order:
//   mtp      drhook_launch of probe 121's MTP target (121-test-run-end/Mtp: MSTest.Sdk, one test that passes and one
//            that fails), with the breakpoint at the line marked BREAK_HERE in TheRun.Fails.
//   vstest   `dotnet test --no-build` of probe 121's VSTest target (121-test-run-end/Vstest: xunit, the same two
//            tests) with VSTEST_HOST_DEBUG=1, started by this probe, not by DrHook; drhook_attach to the testhost pid
//            it prints, with the breakpoint at the line marked BREAK_HERE in TheRun.Fails.
//   own      drhook_launch of DrHook's own integration-test host (DrHook.Engine.IntegrationTests, built at the same
//            commit, args[2]) with --filter for AttachDisposeTest.AttachAndOwn_MtpTarget_BriefWork_NaturalExit, the
//            breakpoint at the test method's first statement. The test host is a debugger itself: its test attaches
//            DrHook.Engine to an MTP target of its own while the outer DrHook debugs the host.
// In each session: to the breakpoint, continuing through the host's own Break (VSTest's debugger hold breaks once it
// sees a debugger, unless the attach landed before the hold, finding 91) and through exception stops, at most 200;
// drhook_locals; drhook_break_clear; then continue, and continue again after each exception stop, at most 2,000, until
// the end. After each session: drhook_drain_console, drhook_drain_anomalies, and a check that the target is gone.
//
// Hypothesis, for every session of every round:
//   mtp      stops at BREAK_HERE in Fails; expected = 3; after the clear, at least one exception stop, the first at
//            FirstChance in a frame of MSTest's Assert; then the target's end, exited with code 2 (MTP: a test
//            failed); its console has "failed: 1" and "succeeded: 1"; no anomaly; the target is gone.
//   vstest   stops at BREAK_HERE in Fails; expected = 3; after the clear, at least one exception stop, the first at
//            FirstChance in a frame of xunit's Assert; then the testhost's end: on Linux and macOS its kind is unknown
//            (not DrHook's child, so DrHook cannot read its exit status; ProcessLifetime), on Windows exited (its code
//            recorded, not predicted); `dotnet test` exits by itself within 60 s with code 1 and "Failed: 1, Passed:
//            1"; no anomaly; the testhost is gone.
//   own      stops at the test method's first statement; its locals include targetExe; after the clear, exception
//            stops are counted, not predicted; then the host's end, exited with code 0; its console has "failed: 0"
//            and "succeeded: 1", so the inner session worked under the outer debugger; no anomaly; the host is gone.
// Every session after the first starts and succeeds: DrHook is still usable after each end.
//
// Bounds: each MCP request is answered within 180 s or the probe stops there, records it, and ends drhook-mcp
// (RESULT 2). `dotnet test` that has not exited 60 s after its testhost's end is ended with its process tree, and a
// testhost still alive is ended by pid; both are recorded and make the session deviate. A session that deviates, or
// passes either bound on its stops, is ended with drhook_stop (6.1's ordinary end), whose answer is recorded.
//
// Args: [0] drhook-mcp.dll; [1] the 121-test-run-end directory, its two targets built; [2] the integration-test
// host's directory (bin/Debug/net10.0 of DrHook.Engine.IntegrationTests); [3] rounds (default 20); [4] the file for
// drhook-mcp's stderr.
// Output: one block per session and a summary on stdout.
// Result codes: 0 every session of every scenario as predicted; 1 a session deviated; 2 a request got no answer.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

string mcpDll = Path.GetFullPath(args[0]);
string dir = Path.GetFullPath(args[1]);
string ownDir = Path.GetFullPath(args[2]);
int rounds = args.Length > 3 ? int.Parse(args[3]) : 20;
string stderrPath = Path.GetFullPath(args.Length > 4 ? args[4] : "probe121-drhook-mcp.stderr.log");

string mtpDir = Path.Combine(dir, "Mtp", "bin", "Debug", "net10.0");
string mtpDll = Path.Combine(mtpDir, "Probe121.Mtp.dll");
string mtpSource = Path.Combine(dir, "Mtp", "TheRun.cs");
int mtpLine = Array.FindIndex(File.ReadAllLines(mtpSource), l => l.TrimEnd().EndsWith("// BREAK_HERE")) + 1;
string vsProject = Path.Combine(dir, "Vstest");
string vsSource = Path.Combine(vsProject, "TheRun.cs");
int vsLine = Array.FindIndex(File.ReadAllLines(vsSource), l => l.TrimEnd().EndsWith("// BREAK_HERE")) + 1;
string ownDll = Path.Combine(ownDir, "DrHook.Engine.IntegrationTests.dll");
string ownSource = Path.GetFullPath(Path.Combine(ownDir, "..", "..", "..", "AttachDisposeTest.cs"));
string[] ownLines = File.ReadAllLines(ownSource);
int ownMethod = Array.FindIndex(ownLines, l => l.Contains("void AttachAndOwn_MtpTarget_BriefWork_NaturalExit()"));
int ownLine = ownMethod < 0 ? 0 : Array.FindIndex(ownLines, ownMethod, l => l.Contains("string targetExe")) + 1;
if (mtpLine <= 0 || vsLine <= 0 || ownLine <= 0) { Console.WriteLine("a break line was not found"); return 2; }

Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, probe .NET {Environment.Version}");
Console.WriteLine($"drhook-mcp: dotnet exec {mcpDll}");
Console.WriteLine($"breaks: mtp {mtpSource}:{mtpLine}; vstest {vsSource}:{vsLine}; own {ownSource}:{ownLine}");

var start = new ProcessStartInfo("dotnet")
{
    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
    WorkingDirectory = dir,
};
start.ArgumentList.Add("exec");
start.ArgumentList.Add(mcpDll);
var mcp = Process.Start(start)!;
var stderr = new StreamWriter(stderrPath) { AutoFlush = true };
mcp.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (stderr) stderr.WriteLine(e.Data); };
mcp.BeginErrorReadLine();
int nextId = 1;
bool unanswered = false;

JsonNode? init = Request("initialize", new JsonObject
{
    ["protocolVersion"] = "2025-06-18", ["capabilities"] = new JsonObject(),
    ["clientInfo"] = new JsonObject { ["name"] = "probe-121", ["version"] = "0" },
});
Console.WriteLine($"drhook-mcp pid {mcp.Id}, serverInfo {init?["result"]?["serverInfo"]?.ToJsonString()}");
mcp.StandardInput.WriteLine(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }.ToJsonString());
mcp.StandardInput.Flush();

var outcomes = new Dictionary<string, Dictionary<string, int>> { ["mtp"] = new(), ["vstest"] = new(), ["own"] = new() };
var exceptionStops = new Dictionary<string, List<int>> { ["mtp"] = new(), ["vstest"] = new(), ["own"] = new() };
var clock = Stopwatch.StartNew();

for (int round = 1; round <= rounds && !unanswered; round++)
{
    // ---- mtp
    {
        var watch = Stopwatch.StartNew();
        var facts = new List<string>();
        JsonNode? launch = Call("drhook_launch", new JsonObject
        {
            ["program"] = "dotnet", ["args"] = new JsonArray("exec", mtpDll), ["sourceFile"] = mtpSource,
            ["line"] = mtpLine, ["cwd"] = mtpDir, ["hypothesis"] = "stops at BREAK_HERE in TheRun.Fails",
        });
        int? pid = (int?)launch?["pid"];
        bool ok = ToTheBreakpoint(launch, "Fails", mtpLine, facts);
        if (ok)
        {
            ok &= LocalsHold("expected", "3", facts);
            ok &= ToTheEnd("mtp", "exited", 2, "Assert", facts);
        }
        string console = DrainedConsole();
        bool report = console.Contains("failed: 1") && console.Contains("succeeded: 1");
        facts.Add(report ? "report: failed 1, succeeded 1" : $"report missing: {LastOf(console)}");
        ok &= report;
        string anomalies = DrainedAnomalies();
        facts.Add($"anomalies: {anomalies}");
        ok &= anomalies == "none";
        bool gone = pid is null || IsGone(pid.Value);
        facts.Add(gone ? "target gone" : $"target {pid} still alive");
        ok &= gone;
        Record("mtp", round, ok, watch, facts);
    }
    if (unanswered) break;

    // ---- vstest
    {
        var watch = Stopwatch.StartNew();
        var facts = new List<string>();
        bool ok;
        var test = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = vsProject,
        };
        test.ArgumentList.Add("test");
        test.ArgumentList.Add("--no-build");
        test.Environment["VSTEST_HOST_DEBUG"] = "1";
        var output = new StringBuilder();
        int hostPid = -1;
        var hostKnown = new ManualResetEventSlim(false);
        using var dotnetTest = Process.Start(test)!;
        dotnetTest.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (output) output.AppendLine(e.Data);
            Match m = Regex.Match(e.Data, @"Process Id:\s*(\d+)");
            if (m.Success && hostPid < 0) { hostPid = int.Parse(m.Groups[1].Value); hostKnown.Set(); }
        };
        dotnetTest.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.AppendLine(e.Data); };
        dotnetTest.BeginOutputReadLine();
        dotnetTest.BeginErrorReadLine();
        if (!hostKnown.Wait(TimeSpan.FromSeconds(60)))
        {
            facts.Add("no testhost pid within 60 s");
            ok = false;
        }
        else
        {
            JsonNode? attach = Call("drhook_attach", new JsonObject
            {
                ["pid"] = hostPid, ["sourceFile"] = vsSource, ["line"] = vsLine,
                ["hypothesis"] = "stops at BREAK_HERE in TheRun.Fails, or first at the host's own Break",
            });
            ok = ToTheBreakpoint(attach, "Fails", vsLine, facts);
            if (ok)
            {
                ok &= LocalsHold("expected", "3", facts);
                ok &= ToTheEnd("vstest", OperatingSystem.IsWindows() ? "exited" : "unknown", null, "Assert", facts);
            }
        }
        if (dotnetTest.WaitForExit(60_000))
        {
            dotnetTest.WaitForExit(); // the end of its redirected output
            string text;
            lock (output) text = output.ToString();
            bool report = Regex.IsMatch(text, @"Failed:\s+1, Passed:\s+1");
            facts.Add($"dotnet test exited {dotnetTest.ExitCode}{(report ? ", Failed: 1, Passed: 1" : ", report missing")}");
            ok &= dotnetTest.ExitCode == 1 && report;
        }
        else
        {
            facts.Add("dotnet test still running 60 s after the session; ended with its process tree");
            try { dotnetTest.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            ok = false;
        }
        if (hostPid > 0 && !IsGone(hostPid))
        {
            facts.Add($"testhost {hostPid} still alive; ended");
            try { using var host = Process.GetProcessById(hostPid); if (host.ProcessName.Contains("testhost") || host.ProcessName == "dotnet") host.Kill(); }
            catch (ArgumentException) { }
            ok = false;
        }
        else if (hostPid > 0) facts.Add("testhost gone");
        string anomalies = DrainedAnomalies();
        facts.Add($"anomalies: {anomalies}");
        ok &= anomalies == "none";
        DrainedConsole(); // an attached target's console is not DrHook's, but the drain keeps sessions apart
        Record("vstest", round, ok, watch, facts);
    }
    if (unanswered) break;

    // ---- own
    {
        var watch = Stopwatch.StartNew();
        var facts = new List<string>();
        JsonNode? launch = Call("drhook_launch", new JsonObject
        {
            ["program"] = "dotnet",
            ["args"] = new JsonArray("exec", ownDll, "--filter", "FullyQualifiedName~AttachAndOwn_MtpTarget_BriefWork_NaturalExit"),
            ["sourceFile"] = ownSource, ["line"] = ownLine, ["cwd"] = ownDir,
            ["hypothesis"] = "stops at the first statement of AttachAndOwn_MtpTarget_BriefWork_NaturalExit",
        });
        int? pid = (int?)launch?["pid"];
        bool ok = ToTheBreakpoint(launch, "AttachAndOwn_MtpTarget_BriefWork_NaturalExit", ownLine, facts);
        if (ok)
        {
            ok &= LocalsHold("targetExe", null, facts);
            ok &= ToTheEnd("own", "exited", 0, null, facts);
        }
        string console = DrainedConsole();
        bool report = console.Contains("failed: 0") && console.Contains("succeeded: 1");
        facts.Add(report ? "report: failed 0, succeeded 1" : $"report missing: {LastOf(console)}");
        ok &= report;
        string anomalies = DrainedAnomalies();
        facts.Add($"anomalies: {anomalies}");
        ok &= anomalies == "none";
        bool gone = pid is null || IsGone(pid.Value);
        facts.Add(gone ? "host gone" : $"host {pid} still alive");
        ok &= gone;
        Record("own", round, ok, watch, facts);
    }
}

mcp.StandardInput.Close();
bool exited = mcp.WaitForExit(15_000);
Console.WriteLine(exited ? $"drhook-mcp exited, code {mcp.ExitCode}" : "drhook-mcp did not exit within 15 s of its stdin closing; ended");
if (!exited) mcp.Kill();

bool all = true;
foreach (var (scenario, counts) in outcomes)
{
    List<int> stops = exceptionStops[scenario];
    string range = stops.Count == 0 ? "none read" : $"{stops.Min()} to {stops.Max()} per session";
    Console.WriteLine($"{scenario}: {string.Join("; ", counts.Select(c => $"{c.Key} {c.Value}"))}; exception stops after the clear: {range}");
    all &= counts.Keys.All(k => k == "as-predicted") && counts.Values.Sum() == rounds;
}
Console.WriteLine($"{clock.Elapsed.TotalSeconds:F0} s in all");
if (unanswered) { Console.WriteLine("RESULT(2): a request got no answer within 180 s; the probe stopped there"); return 2; }
Console.WriteLine(all ? "RESULT(0): confirmed — every session of every scenario as predicted (see the header)"
                      : "RESULT(1): not confirmed as stated (see the sessions above)");
return all ? 0 : 1;

// From the first stop of a launch or an attach to the breakpoint: the host's own Break and exception stops are
// continued, at most 200. True when the session stops at the breakpoint in the named method at the line.
bool ToTheBreakpoint(JsonNode? first, string method, int line, List<string> facts)
{
    string? reason = (string?)first?["stoppedReason"];
    string? top = (string?)first?["currentState"]?["topFrame"];
    facts.Add($"first stop: {reason ?? (string?)first?["message"]} at {top}");
    var passed = new Dictionary<string, int>();
    int passes = 0;
    while ((reason == "debuggerBreak" || (reason?.StartsWith("exception:") ?? false)) && passes < 200)
    {
        string key = $"{reason} at {top}";
        passed[key] = passed.GetValueOrDefault(key) + 1;
        passes++;
        JsonNode? next = Call("drhook_continue", new JsonObject { ["hypothesis"] = $"the breakpoint in {method}" });
        reason = (string?)next?["stoppedReason"];
        top = (string?)next?["currentState"]?["topFrame"];
    }
    if (passes > 0) facts.Add($"before the breakpoint, continued through {passes}: {string.Join("; ", passed.Select(p => $"{p.Key} x{p.Value}"))}");
    bool stopped = reason == "breakpoint" && top is not null && top.Contains(method) && top.EndsWith($":{line}");
    if (passes > 0 || !stopped) facts.Add($"then: {reason} at {top}");
    if (!stopped)
        facts.Add($"stop: {Call("drhook_stop", new JsonObject { ["hypothesis"] = "the deviating session ends" })?.ToJsonString()}");
    return stopped;
}

// The locals of the current stop include the named one, with the value given (as JSON), or with any value for null.
bool LocalsHold(string name, string? value, List<string> facts)
{
    JsonNode? locals = Call("drhook_locals", new JsonObject { ["hypothesis"] = value is null ? $"{name} is a local" : $"{name} = {value}" });
    bool holds = locals?["variables"]?.AsArray().Any(v => (string?)v?["name"] == name && (value is null || v?["value"]?.ToJsonString() == value)) == true;
    facts.Add(holds ? $"locals: {name}{(value is null ? "" : $" = {value}")}" : $"locals: {locals?.ToJsonString()}");
    return holds;
}

// Clear every breakpoint and continue to the end, continuing again after each exception stop, at most 2,000. True
// when the end is the target's exit, of the kind given (and with the code given, unless null), and, when firstFrame
// is given, the first exception stop was FirstChance in a frame containing it.
bool ToTheEnd(string scenario, string exitKind, int? code, string? firstFrame, List<string> facts)
{
    Call("drhook_break_clear", new JsonObject());
    JsonNode? end = Call("drhook_continue", new JsonObject { ["hypothesis"] = "an exception stop, or the end of the run" });
    string? reason = (string?)end?["stoppedReason"];
    string? top = (string?)end?["currentState"]?["topFrame"];
    string? first = reason?.StartsWith("exception:") == true ? $"{reason} at {top}" : null;
    var passed = new Dictionary<string, int>(); // in the order each kind and frame first came
    int passes = 0;
    while ((reason?.StartsWith("exception:") ?? false) && passes < 2000)
    {
        string key = $"{reason} at {top}";
        passed[key] = passed.GetValueOrDefault(key) + 1;
        passes++;
        end = Call("drhook_continue", new JsonObject { ["hypothesis"] = "an exception stop, or the end of the run" });
        reason = (string?)end?["stoppedReason"];
        top = (string?)end?["currentState"]?["topFrame"];
    }
    exceptionStops[scenario].Add(passes);
    facts.Add($"after the clear, {passes} exception stops{(passes == 0 ? "" : ": " + string.Join("; ", passed.Select(p => $"{p.Key} x{p.Value}")))}");
    string? kind = (string?)end?["targetExit"]?["kind"];
    int? exitCode = (int?)end?["targetExit"]?["code"];
    facts.Add($"the end: {reason ?? (string?)end?["message"]}, {kind} {exitCode}");
    bool ended = reason == "processExited" && kind == exitKind && (code is null || exitCode == code);
    bool firstHolds = firstFrame is null || (first is not null && first.StartsWith("exception:FirstChance at") && first.Contains(firstFrame));
    if (!firstHolds) facts.Add($"the first exception stop was not FirstChance in {firstFrame}: {first ?? "none"}");
    if (!ended)
        facts.Add($"stop: {Call("drhook_stop", new JsonObject { ["hypothesis"] = "the deviating session ends" })?.ToJsonString()}");
    return ended && firstHolds;
}

void Record(string scenario, int round, bool ok, Stopwatch watch, List<string> facts)
{
    string label = ok ? "as-predicted" : "deviated";
    outcomes[scenario][label] = outcomes[scenario].GetValueOrDefault(label) + 1;
    Console.WriteLine($"{scenario} round {round}: {label} [{watch.ElapsedMilliseconds} ms, at {clock.Elapsed.TotalSeconds:F1} s]");
    foreach (string fact in facts) Console.WriteLine($"    {fact}");
}

string DrainedConsole()
{
    JsonNode? drain = Call("drhook_drain_console", new JsonObject());
    var text = new StringBuilder();
    foreach (JsonNode? chunk in drain?["output"]?.AsArray() ?? []) text.Append((string?)chunk?["text"]);
    return text.ToString();
}

string DrainedAnomalies()
{
    JsonNode? drain = Call("drhook_drain_anomalies", new JsonObject());
    JsonArray? list = drain?["anomalies"]?.AsArray();
    if (list is null) return $"unread ({drain?.ToJsonString()})";
    return list.Count == 0 ? "none" : string.Join(", ", list.Select(a => $"{(string?)a?["kind"]}: {(string?)a?["observed"]}"));
}

static string LastOf(string text) => (text.Length <= 300 ? text : text[^300..]).ReplaceLineEndings(" | ");

static bool IsGone(int pid)
{
    try { using var p = Process.GetProcessById(pid); return p.HasExited; }
    catch (ArgumentException) { return true; }
}

JsonNode? Call(string name, JsonObject arguments)
{
    if (unanswered) return null;
    JsonNode? answer = Request("tools/call", new JsonObject { ["name"] = name, ["arguments"] = arguments });
    string? text = (string?)answer?["result"]?["content"]?[0]?["text"];
    if (text is null) return answer;
    try { return JsonNode.Parse(text); }
    catch (System.Text.Json.JsonException) { return new JsonObject { ["message"] = text }; }
}

JsonNode? Request(string method, JsonObject parameters)
{
    int id = nextId++;
    var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters };
    mcp.StandardInput.WriteLine(request.ToJsonString());
    mcp.StandardInput.Flush();
    while (true)
    {
        var read = mcp.StandardOutput.ReadLineAsync();
        if (!read.Wait(TimeSpan.FromSeconds(180)))
        {
            Console.WriteLine($"  {method} {parameters["name"]}: no answer within 180 s");
            unanswered = true;
            return null;
        }
        if (read.Result is not { } line) { Console.WriteLine($"  {method}: drhook-mcp's stdout ended"); unanswered = true; return null; }
        JsonNode? message = JsonNode.Parse(line);
        if ((int?)message?["id"] == id) return message;
    }
}
