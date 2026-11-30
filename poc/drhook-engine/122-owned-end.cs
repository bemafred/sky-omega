#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0
#:property PublishAot=false
//
// DrHook probe 122 — the owned end and Abandon, through drhook-mcp (ADR-016 6.2, 6.3) ===============================
//
// Question: does drhook_stop end a target DrHook launched as 6.2 decided, and drhook_kill end one as 6.3 decided, with
// DrHook usable for the next session? ADR-016 lists both as not measured: "probe 112's owned path, and drhook_kill
// itself". Probe 112 measured an attached target asked to end; this probe launches it.
//
// 6.2: an ordinary end never signals an attached target. drhook_stop detaches (synchronized), then sends the
// platform's catchable request (SIGTERM on Linux and macOS, CTRL+BREAK on Windows), and reports how the target ended,
// read from the operating system. A target still alive 2 s after the request is left running and reported
// (targetLeftRunning, the TargetStuckAtDispose anomaly), for drhook_kill to end without a session.
// 6.3: drhook_kill asks the target to stop, within 2 s, and kills it while it is stopped (killedWhile: stopped); one
// that does not stop in time is killed while running (killedWhile: running).
//
// What a first run showed (2026-11-30, omega, one round at 39abbda): both kills raised one WorkerSilentBreak
// ("_resume.Take threw InvalidOperationException with stop pending"). Read in DebugSession: Abandon kills a parked
// target while stopped, then Dispose, which for a dead target closes the callback pump first and never continues the
// stop it is parked at, since that would send the gone target a request that waits (finding 105). The pump's worker,
// parked at the stop, then throws, and the pump reports it. So the record at cc2052f expected that one anomaly on each
// kill (finding 122). Since the fix that followed (the pump reports it only while the target lives), a kill is expected
// to report no anomaly; the hypothesis below is that one.
//
// Construction: the real drhook-mcp, over MCP stdio as Claude Code speaks to it, started as `dotnet exec
// <drhook-mcp.dll>` from a build at a named commit (args[0]), a worker per session (6.7). Probe 122's target
// (122-owned-end/Target, built; args[1]) floods: a thread starts and joins empty threads, so the debugger is always
// dispatching. Its kinds: handler (cancels the request and its flood, returns 0), default (no handler), host (a
// Generic Host), refuses (cancels the request, floods on to its 60 s cap). One drhook-mcp serves every session, in
// rounds of nine:
//   stop-running   handler, default, host, refuses: drhook_launch with the breakpoint at FLOOD_HERE in the flood;
//                  drhook_break_clear; drhook_continue without waiting; 1 s later, drhook_stop.
//   stop-stopped   handler, default, host: drhook_launch to the breakpoint; drhook_stop while stopped there, the
//                  breakpoint still set.
//   kill-running   handler: as stop-running, then drhook_kill instead of drhook_stop.
//   kill-stopped   handler: drhook_launch to the breakpoint; drhook_kill while stopped there.
// For refuses, after drhook_stop leaves it running, drhook_kill without a session and with its pid. After each
// session: drhook_drain_anomalies, the marker the target wrote, and a check that the target is gone within 5 s.
//
// Hypothesis, for every session of every round (marker words in order; "no signal" means its handler never ran):
//   every launch stops at FLOOD_HERE.
//   stop, handler  status stopped, owned; targetExit exited 0; marker "signal", "cancelled"; no anomaly.
//   stop, default  status stopped, owned; the target ended within the bound (no targetLeftRunning); its exit is
//                  recorded, not predicted (without a debugger on omega, SIGTERM ended it by the signal, which the
//                  shell reported as 143, and wrote no "process-exit"); no anomaly.
//   stop, host     status stopped, owned; targetExit exited 0; marker "stopping", "service-stopped", "host-stopped";
//                  no anomaly.
//   stop, refuses  status stopped, owned, targetLeftRunning with its pid; marker "signal"; the one anomaly
//                  TargetStuckAtDispose; then drhook_kill without a session ends it (status killed).
//   kill           status killed, owned, killedWhile stopped; on Linux and macOS targetExit killed by signal 9 (on
//                  Windows recorded, not predicted); marker: no signal; no anomaly (at cc2052f, before the fix: the
//                  one anomaly WorkerSilentBreak).
//   the target is gone; every session after the first starts and succeeds.
//
// Bounds: each MCP request is answered within 180 s or the probe stops there, records it, and ends drhook-mcp
// (RESULT 2). A target still alive 5 s after its session's end is recorded and ended by pid, if it is still a dotnet
// process; the session then deviates.
//
// Args: [0] drhook-mcp.dll; [1] the target's build directory (bin/Debug/net10.0 of 122-owned-end/Target);
// [2] rounds (default 10); [3] a directory for the markers and drhook-mcp's stderr.
// Output: one block per session and a summary on stdout.
// Result codes: 0 every session as predicted; 1 a session deviated; 2 a request got no answer.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

string mcpDll = Path.GetFullPath(args[0]);
string targetDir = Path.GetFullPath(args[1]);
int rounds = args.Length > 2 ? int.Parse(args[2]) : 10;
string work = Path.GetFullPath(args.Length > 3 ? args[3] : "probe122-work");
Directory.CreateDirectory(work);

string targetDll = Path.Combine(targetDir, "Probe122.Target.dll");
string source = Path.GetFullPath(Path.Combine(targetDir, "..", "..", "..", "Program.cs"));
int floodLine = Array.FindIndex(File.ReadAllLines(source), l => l.TrimEnd().EndsWith("// FLOOD_HERE")) + 1;
if (floodLine <= 0) { Console.WriteLine("the FLOOD_HERE line was not found"); return 2; }

Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, probe .NET {Environment.Version}");
Console.WriteLine($"drhook-mcp: dotnet exec {mcpDll}");
Console.WriteLine($"target: {targetDll}, breakpoint {source}:{floodLine}");

var start = new ProcessStartInfo("dotnet")
{
    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
    WorkingDirectory = targetDir,
};
start.ArgumentList.Add("exec");
start.ArgumentList.Add(mcpDll);
var mcp = Process.Start(start)!;
var stderr = new StreamWriter(Path.Combine(work, "drhook-mcp.stderr.log")) { AutoFlush = true };
mcp.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (stderr) stderr.WriteLine(e.Data); };
mcp.BeginErrorReadLine();
int nextId = 1;
bool unanswered = false;

JsonNode? init = Request("initialize", new JsonObject
{
    ["protocolVersion"] = "2025-06-18", ["capabilities"] = new JsonObject(),
    ["clientInfo"] = new JsonObject { ["name"] = "probe-122", ["version"] = "0" },
});
Console.WriteLine($"drhook-mcp pid {mcp.Id}, serverInfo {init?["result"]?["serverInfo"]?.ToJsonString()}");
mcp.StandardInput.WriteLine(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }.ToJsonString());
mcp.StandardInput.Flush();

(string Mode, string Kind)[] sessions =
[
    ("stop-running", "handler"), ("stop-running", "default"), ("stop-running", "host"), ("stop-running", "refuses"),
    ("stop-stopped", "handler"), ("stop-stopped", "default"), ("stop-stopped", "host"),
    ("kill-running", "handler"), ("kill-stopped", "handler"),
];
var outcomes = new Dictionary<string, Dictionary<string, int>>();
var defaultEnds = new Dictionary<string, int>();
var clock = Stopwatch.StartNew();

for (int round = 1; round <= rounds && !unanswered; round++)
{
    foreach ((string mode, string kind) in sessions)
    {
        if (unanswered) break;
        var watch = Stopwatch.StartNew();
        var facts = new List<string>();
        string marker = Path.Combine(work, $"marker-{round}-{mode}-{kind}.txt");
        File.Delete(marker);

        JsonNode? launch = Call("drhook_launch", new JsonObject
        {
            ["program"] = "dotnet", ["args"] = new JsonArray("exec", targetDll, kind, marker), ["sourceFile"] = source,
            ["line"] = floodLine, ["cwd"] = targetDir, ["hypothesis"] = "stops at FLOOD_HERE in the flood",
        });
        int? pid = (int?)launch?["pid"];
        string? top = (string?)launch?["currentState"]?["topFrame"];
        bool ok = (string?)launch?["stoppedReason"] == "breakpoint" && top is not null && top.EndsWith($":{floodLine}");
        facts.Add($"launch: {(string?)launch?["stoppedReason"] ?? (string?)launch?["message"]} at {top}, pid {pid}");

        if (ok && mode.EndsWith("-running"))
        {
            Call("drhook_break_clear", new JsonObject());
            JsonNode? running = Call("drhook_continue", new JsonObject { ["waitForBreakpoint"] = false, ["hypothesis"] = "runs, flooding" });
            ok &= (string?)running?["status"] == "running";
            facts.Add($"continue without waiting: {(string?)running?["status"] ?? (string?)running?["message"]}");
            Thread.Sleep(1000);
        }

        JsonNode? end = null;
        if (ok && mode.StartsWith("stop-"))
        {
            var ending = Stopwatch.StartNew();
            end = Call("drhook_stop", new JsonObject { ["hypothesis"] = $"the {kind} target ends on its exit request after the detach" });
            facts.Add($"stop [{ending.ElapsedMilliseconds} ms]: status {(string?)end?["status"]}, mode {(string?)end?["mode"]}, " +
                      $"targetExit {end?["targetExit"]?.ToJsonString() ?? "none"}, targetLeftRunning {(bool?)end?["targetLeftRunning"] ?? false}");
            facts.Add($"    disposition: {(string?)end?["disposition"] ?? (string?)end?["message"]}");
            ok &= (string?)end?["status"] == "stopped" && (string?)end?["mode"] == "owned";
            string? exitKind = (string?)end?["targetExit"]?["kind"];
            int? code = (int?)end?["targetExit"]?["code"];
            bool leftRunning = (bool?)end?["targetLeftRunning"] ?? false;
            switch (kind)
            {
                case "handler": ok &= exitKind == "exited" && code == 0 && !leftRunning; break;
                case "host": ok &= exitKind == "exited" && code == 0 && !leftRunning; break;
                case "default":
                    ok &= !leftRunning && exitKind is not null && exitKind != "unknown";
                    string shape = $"{mode} {exitKind} {code?.ToString() ?? (string?)end?["targetExit"]?["signalName"]}";
                    defaultEnds[shape] = defaultEnds.GetValueOrDefault(shape) + 1;
                    break;
                case "refuses":
                    ok &= leftRunning && (int?)end?["pid"] == pid;
                    break;
            }
        }
        else if (ok)
        {
            var ending = Stopwatch.StartNew();
            end = Call("drhook_kill", new JsonObject { ["hypothesis"] = $"probe 122: Abandon of a {(mode == "kill-running" ? "running" : "stopped")} flooding target" });
            facts.Add($"kill [{ending.ElapsedMilliseconds} ms]: status {(string?)end?["status"]}, mode {(string?)end?["mode"]}, " +
                      $"killedWhile {(string?)end?["killedWhile"]}, targetExit {end?["targetExit"]?.ToJsonString() ?? "none"}");
            ok &= (string?)end?["status"] == "killed" && (string?)end?["mode"] == "owned" && (string?)end?["killedWhile"] == "stopped";
            if (!OperatingSystem.IsWindows())
                ok &= (string?)end?["targetExit"]?["kind"] == "killed" && (int?)end?["targetExit"]?["signal"] == 9;
        }
        else
        {
            facts.Add($"stop after the deviation: {Call("drhook_stop", new JsonObject { ["hypothesis"] = "the deviating session ends" })?.ToJsonString()}");
        }

        List<string> anomalyKinds = DrainedAnomalies(facts);
        string expectedKinds = kind == "refuses" && mode.StartsWith("stop-") ? "TargetStuckAtDispose" : "";
        ok &= string.Join(" ", anomalyKinds) == expectedKinds;

        if (kind == "refuses" && (bool?)end?["targetLeftRunning"] == true)
        {
            var ending = Stopwatch.StartNew();
            JsonNode? kill = Call("drhook_kill", new JsonObject { ["hypothesis"] = "probe 122: it refused its exit request", ["pid"] = pid });
            facts.Add($"kill without a session [{ending.ElapsedMilliseconds} ms]: status {(string?)kill?["status"] ?? (string?)kill?["message"]}, " +
                      $"killedWhile {(string?)kill?["killedWhile"]}, targetExit {kill?["targetExit"]?.ToJsonString() ?? "none"}");
            ok &= (string?)kill?["status"] == "killed";
        }

        string words = File.Exists(marker) ? string.Join(" ", File.ReadAllLines(marker)) : "";
        facts.Add($"marker: {(words.Length == 0 ? "(none)" : words)}");
        string expected = (mode.StartsWith("kill-"), kind) switch
        {
            (true, _) => "",
            (false, "handler") => "signal cancelled",
            (false, "host") => "stopping service-stopped host-stopped",
            (false, "refuses") => "signal",
            _ => words, // default: recorded, not predicted
        };
        ok &= words == expected;

        bool gone = pid is null || WaitGone(pid.Value, TimeSpan.FromSeconds(5));
        if (!gone)
        {
            facts.Add($"target {pid} still alive 5 s after the end; ended");
            try { using var p = Process.GetProcessById(pid!.Value); if (p.ProcessName == "dotnet") p.Kill(); } catch (ArgumentException) { }
        }
        else facts.Add("target gone");
        ok &= gone;
        Record($"{mode} {kind}", round, ok, watch, facts);
    }
}

mcp.StandardInput.Close();
bool exited = mcp.WaitForExit(15_000);
Console.WriteLine(exited ? $"drhook-mcp exited, code {mcp.ExitCode}" : "drhook-mcp did not exit within 15 s of its stdin closing; ended");
if (!exited) mcp.Kill();

bool all = true;
foreach (var (name, counts) in outcomes)
{
    Console.WriteLine($"{name}: {string.Join("; ", counts.Select(c => $"{c.Key} {c.Value}"))}");
    all &= counts.Keys.All(k => k == "as-predicted") && counts.Values.Sum() == rounds;
}
Console.WriteLine($"the default kind's ends: {string.Join("; ", defaultEnds.Select(d => $"{d.Key} x{d.Value}"))}");
Console.WriteLine($"{clock.Elapsed.TotalSeconds:F0} s in all");
if (unanswered) { Console.WriteLine("RESULT(2): a request got no answer within 180 s; the probe stopped there"); return 2; }
Console.WriteLine(all ? "RESULT(0): confirmed — every session as predicted (see the header)"
                      : "RESULT(1): not confirmed as stated (see the sessions above)");
return all ? 0 : 1;

void Record(string name, int round, bool ok, Stopwatch watch, List<string> facts)
{
    string label = ok ? "as-predicted" : "deviated";
    if (!outcomes.TryGetValue(name, out var counts)) outcomes[name] = counts = new();
    counts[label] = counts.GetValueOrDefault(label) + 1;
    Console.WriteLine($"{name} round {round}: {label} [{watch.ElapsedMilliseconds} ms, at {clock.Elapsed.TotalSeconds:F1} s]");
    foreach (string fact in facts) Console.WriteLine($"    {fact}");
}

// The kinds of the anomalies drained, in order; each is also added to the facts with what it observed.
List<string> DrainedAnomalies(List<string> facts)
{
    JsonNode? drain = Call("drhook_drain_anomalies", new JsonObject());
    JsonArray? list = drain?["anomalies"]?.AsArray();
    if (list is null) { facts.Add($"anomalies unread: {drain?.ToJsonString()}"); return ["unread"]; }
    if (list.Count == 0) facts.Add("anomalies: none");
    foreach (JsonNode? a in list) facts.Add($"anomaly {(string?)a?["kind"]}: {(string?)a?["observed"]}");
    return list.Select(a => (string?)a?["kind"] ?? "?").ToList();
}

static bool WaitGone(int pid, TimeSpan within)
{
    var waited = Stopwatch.StartNew();
    while (true)
    {
        try { using var p = Process.GetProcessById(pid); if (p.HasExited) return true; }
        catch (ArgumentException) { return true; }
        if (waited.Elapsed >= within) return false;
        Thread.Sleep(50);
    }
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
