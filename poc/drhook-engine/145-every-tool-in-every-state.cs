#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Mcp/DrHook.Mcp.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 145 — what does each drhook tool answer in each state a session can be in?
//
// Why: on 2026-12-23 three states nobody had tried crashed the debugger's worker or left an answer that said nothing: a target
// that had ended (finding 140), one that ran (141), one killed at a stop (142). Each was met by chance. This tries them all.
//
// What: drhook-mcp's own tool class and supervisor, with a worker process per session, as an MCP client uses them. For each state
// a session is brought into it, one tool is called, and the reply is printed: how long it took, and what it said. A session is
// used for one tool only, so no answer depends on the one before. The states:
//   none     no session
//   stopped  at a breakpoint, in a method with an argument and locals
//   paused   at a drhook_pause stop, which names no thread
//   running  after a drhook_continue that did not wait, with nothing to stop the target
//   hit      the same, and a breakpoint has stopped it since, which no reply has told
//   exited   the target ended by itself while it ran
//   killed   the target was killed from outside while it stood at the breakpoint
//   held     an evaluation is held in a getter that does not return (ADR-020)
//   left     drhook_stop left the target running, since it refused to exit
//
// Marked: LOST the worker was discarded; NULL a null reference; HR a raw HRESULT; SLOW over 5 s; SILENT an empty answer that does not say why. The
// last is a rule of thumb. The answers are to be read.
//
// Arguments: <tests directory with the built targets> [state] [tool]. Run from poc/drhook-engine after building the integration suite.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using SkyOmega.DrHook.Mcp;

string tests = Path.GetFullPath(args[0]);
string? onlyState = args.Length > 1 && args[1] != "all" ? args[1] : null, onlyTool = args.Length > 2 ? args[2] : null;
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
string snapshotDll = Path.Combine(tests, "DrHook.Engine.IntegrationTargets.Snapshot/bin/Debug/net10.0/DrHookSnapshotTarget.dll"), snapshotSource = Path.Combine(tests, "DrHook.Engine.IntegrationTargets.Snapshot/Program.cs");
string flawedDll = Path.Combine(tests, "DrHook.Engine.IntegrationTargets.Flawed/bin/Debug/net10.0/DrHookFlawedTarget.dll"), flawedSource = Path.Combine(tests, "DrHook.Engine.IntegrationTargets.Flawed/Program.cs");
int LineOf(string file, string marker) => Array.FindIndex(File.ReadAllLines(file), l => l.Contains(marker, StringComparison.Ordinal)) + 1;
int beat = LineOf(snapshotSource, "SNAPSHOT_HERE"), exit = LineOf(snapshotSource, "// EXIT_HERE"), use = LineOf(flawedSource, "// USE_HERE");
string workers = Path.Combine(tests, "DrHook.Engine.IntegrationTests/bin/Debug/net10.0/worker");

(string Name, Func<DrHookTools, int, Task<string>> Call)[] tools =
[
    ("launch", (t, _) => t.Launch(dotnetHost, ["exec", snapshotDll], snapshotSource, beat, "h")),
    ("attach", (t, pid) => t.Attach(pid == 0 ? Environment.ProcessId : pid, "h", snapshotSource, beat)),
    ("step_over", (t, _) => t.StepOver("h")), ("step_into", (t, _) => t.StepInto("h")), ("step_out", (t, _) => t.StepOut("h")),
    ("continue", (t, _) => t.Continue("h")), ("continue_nowait", (t, _) => t.Continue("h", false)), ("pause", (t, _) => t.Pause("h")),
    ("break_source", (t, _) => t.BreakSource(snapshotSource, beat)), ("break_function", (t, _) => t.BreakFunction("Compute")),
    ("break_exception", (t, _) => t.BreakException("System.InvalidOperationException")), ("break_remove", (t, _) => t.BreakRemove(1)),
    ("break_list", (t, _) => t.BreakList()), ("break_clear", (t, _) => t.BreakClear()),
    ("locals", (t, _) => t.Locals("h")), ("threads", (t, _) => t.Threads("h")), ("expand", (t, _) => t.Expand("n", "h")),
    ("snapshot_image", async (t, _) => Text(await t.SnapshotImage("h"))),
    ("capture_visual", async (t, _) => Text(await t.CaptureVisual("h"))),
    ("snapshot", (t, pid) => t.Snapshot(pid == 0 ? Environment.ProcessId : pid, "h", 300)), ("processes", (t, _) => t.Processes(CancellationToken.None)),
    ("drain_console", (t, _) => Task.FromResult(t.DrainConsole())), ("drain_log", (t, _) => Task.FromResult(t.DrainLog())), ("drain_anomalies", (t, _) => Task.FromResult(t.DrainAnomalies())),
    ("stop", (t, _) => t.Stop("h")), ("detach", (t, _) => t.Detach("h")), ("kill", (t, _) => t.Kill("h")),
];
static string Text(IEnumerable<ContentBlock> blocks) => string.Join(" + ", blocks.Select(b => b is TextContentBlock x ? x.Text : b.GetType().Name));

int marked = 0;
foreach (string state in new[] { "none", "stopped", "paused", "running", "hit", "exited", "killed", "held", "left" })
{
    if (onlyState is not null && state != onlyState) continue;
    Console.WriteLine($"--- {state}, .NET {Environment.Version}");
    foreach ((string name, Func<DrHookTools, int, Task<string>> call) in tools)
    {
        if (onlyTool is not null && name != onlyTool) continue;
        string journal = Path.Combine(Path.GetTempPath(), $"probe145-{Guid.NewGuid():N}.ndjson");
        var supervisor = new Supervisor(workers, journal);
        var t = new DrHookTools(supervisor);
        int pid = 0;
        try
        {
            string ready = state switch
            {
                "none" => "{}",
                "exited" => await t.Launch(dotnetHost, ["exec", snapshotDll, "exit-with", "3"], snapshotSource, exit, "h"),
                "held" => await t.Launch(dotnetHost, [flawedDll], flawedSource, use, "h"),
                "left" => await t.Launch(dotnetHost, ["exec", snapshotDll, "ignore-exit-request", Path.Combine(Path.GetTempPath(), $"probe145-{Guid.NewGuid():N}.txt")], snapshotSource, beat, "h"),
                _ => await t.Launch(dotnetHost, ["exec", snapshotDll], snapshotSource, beat, "h"),
            };
            pid = (int?)JsonNode.Parse(ready)!["pid"] ?? 0;
            if (state != "none" && pid == 0) { Console.WriteLine($"{name,-16} NOT IN STATE: {ready}"); continue; }
            if (state is "paused" or "running" or "left") await t.BreakClear();
            if (state is "paused" or "running" or "hit" or "exited") await t.Continue("h", false);
            if (state == "paused") await t.Pause("h");
            if (state is "hit" or "exited") await Task.Delay(1000);
            if (state == "killed") { Process.GetProcessById(pid).Kill(); await Task.Delay(500); }
            if (state == "held") { await t.BreakClear(); await t.BreakSource(flawedSource, use, condition: "holder.Sleeps == 1"); await t.Continue("h"); }
            if (state == "left") await t.Stop("h");
            t.DrainAnomalies();

            var clock = Stopwatch.StartNew();
            Task<string> asked = call(t, pid);
            string reply = await Task.WhenAny(asked, Task.Delay(TimeSpan.FromSeconds(150))) == asked ? await asked : "(no answer in 150 s)";
            string took = $"{clock.Elapsed.TotalSeconds:F1} s";
            string anomalies = string.Join("; ", JsonNode.Parse(t.DrainAnomalies())!["anomalies"]!.AsArray().Select(a => $"{a!["kind"]}: {a["observed"]}"));
            JsonNode? json = null;
            try { json = JsonNode.Parse(reply); } catch (System.Text.Json.JsonException) { }
            string gist = json is null ? reply
                : string.Join(" ", new[] { "status", "stoppedReason", "message", "prompt" }.Where(k => json[k] is not null).Select(k => $"{k}={json[k]}"));
            string marks = (reply.Contains("workerDiscarded") || anomalies.Contains("WorkerDiscarded") ? "LOST " : "") + (reply.Contains("Object reference") || reply.Contains("NullReference") ? "NULL " : "") +
                (reply.Contains("HRESULT") ? "HR " : "") + (clock.Elapsed > TimeSpan.FromSeconds(5) ? "SLOW " : "") + (json?["variableCount"] is { } v && (int)v == 0 || json?["childCount"] is { } c && (int)c == 0 ? "SILENT " : "");
            if (marks.Length > 0) marked++;
            Console.WriteLine($"{name,-16} {took,7} {marks}{gist.ReplaceLineEndings(" ")[..Math.Min(330, gist.ReplaceLineEndings(" ").Length)]}{(anomalies.Length > 0 ? $"  [anomalies: {anomalies[..Math.Min(200, anomalies.Length)]}]" : "")}");
        }
        catch (Exception ex) { marked++; Console.WriteLine($"{name,-16} THREW {ex.GetType().Name}: {ex.Message}"); }
        finally
        {
            supervisor.Dispose();
            if (pid != 0) try { Process.GetProcessById(pid).Kill(); } catch { /* it has ended */ }
            foreach (string file in new[] { journal, journal + ".1", journal + ".lock" }) try { File.Delete(file); } catch (IOException) { }
        }
    }
}
Console.WriteLine($"{marked} marked");
return 0;
