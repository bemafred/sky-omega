#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Worker/DrHook.Worker.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 138 — what a func-eval that times out leaves behind (finding 28's "Abort safety under a real hang", never run).
//
// Why: a breakpoint condition such as `holder.Sleeps == 1` func-evaluates the getter, for at most 10 s. On a timeout the
// engine calls ICorDebugEval::Abort, does not look at its HRESULT, releases the eval and reports a condition fault. The
// target was running for the eval, and nothing waits for the abort to end. ICorDebug refuses a detach while an eval is
// outstanding (CORDBG_E_DETACH_FAILED_OUTSTANDING_EVALS, 0x80131C18), as it did for an unfinished step (finding 137).
//
// What: the worker's own session, as drhook-mcp's worker runs it, on 138-eval-timeout-target.cs. Launch to the line in Use
// (or, with `attach`, start the target apart and attach to it there), replace that breakpoint with one whose condition calls
// the named getter, continue, then wait 3 s and end the session one of four ways:
//   stop      drhook_stop.
//   detach    drhook_detach; then whether the target's heartbeats go on, and, not on Windows, whether it ends on SIGTERM.
//   continue  clear the breakpoints, set a plain one at the same line, continue to it, then drhook_stop.
//   vanish    this process kills itself, as a debugger that crashes would end: it prints the target's pid and its
//             heartbeat file first, for the caller to look at the target afterwards.
// With the getter None, no breakpoint is set: the target runs, and after 3 s the probe vanishes.
//   foreign   (instead of the 3 s and an ending) a plain breakpoint also in Side, which another thread runs every 50 ms;
//             four continues, each stop told; then drhook_stop. Whether a stop of another thread during the eval is told.
// Every record the session gives (anomalies, logs) is printed with its time.
//
// Hypothesis, for the code of f7303e5:
//   Fast                   the condition holds: the continue stops at the breakpoint at once, and every ending is clean.
//   Sleeps, Waits, Spins   the continue answers after about 10 s with a condition fault. The abort ends the eval within the
//                          3 s, and every ending is clean: the detach is not refused, the target runs on after a detach,
//                          and the next continue stops at the plain breakpoint.
// Falsified by any of: a refused detach, a crash, a target left halted, a continue that reports anything but the plain
// breakpoint, a reply that reads the frames of a target that is not stopped.
//
// Arguments: <getter> <ending> <target dll> [launch|attach]. Run from poc/drhook-engine; build the target first
// (dotnet build 138-eval-timeout-target.cs).

using System.Diagnostics;
using System.Text.Json;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Worker;

string getter = args[0], ending = args[1], targetDll = args[2], mode = args.Length > 3 ? args[3] : "launch";
string source = Path.GetFullPath("138-eval-timeout-target.cs");
int here = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// HERE", StringComparison.Ordinal)) + 1;
string heartbeat = Path.Combine(Path.GetTempPath(), $"drhook-138-{Guid.NewGuid():N}.txt");
var clock = Stopwatch.StartNew();
void Say(string what) => Console.WriteLine($"[{clock.Elapsed.TotalSeconds,6:F2} s] {what}");
string Brief(string json)
{
    using JsonDocument d = JsonDocument.Parse(json);
    var parts = new List<string>();
    foreach (string name in new[] { "status", "error", "stoppedReason", "disposition", "prompt" })
        if (d.RootElement.TryGetProperty(name, out JsonElement e)) parts.Add($"{name}={e}");
    if (d.RootElement.TryGetProperty("currentState", out JsonElement cs) && cs.TryGetProperty("topFrame", out JsonElement top)) parts.Add($"topFrame={top}");
    if (d.RootElement.TryGetProperty("targetExit", out JsonElement te) && te.TryGetProperty("description", out JsonElement ted)) parts.Add($"targetExit={ted}");
    return string.Join(" | ", parts);
}
string Beat() { try { return File.ReadAllText(heartbeat); } catch { return "none"; } }
string Side() { try { return File.ReadAllText(heartbeat + ".side"); } catch { return "none"; } }

Console.WriteLine($"probe 138: getter={getter} ending={ending} mode={mode}");
using var session = new EngineSteppingSession(new Recorder(Say));
int pid = 0;
try
{
    if (mode == "attach")
    {
        // Not this process's child on Linux and macOS (finding 87): a shell starts it in the background, says its pid and ends.
        if (OperatingSystem.IsWindows())
        {
            var direct = new ProcessStartInfo("dotnet") { UseShellExecute = false };
            foreach (string a in new[] { "exec", targetDll, heartbeat }) direct.ArgumentList.Add(a);
            using Process started = Process.Start(direct)!;
            pid = started.Id;
        }
        else
        {
            var shell = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, RedirectStandardOutput = true };
            foreach (string a in new[] { "-c", "\"$0\" \"$@\" >/dev/null 2>&1 & echo $!", "dotnet", "exec", targetDll, heartbeat }) shell.ArgumentList.Add(a);
            using Process started = Process.Start(shell)!;
            pid = int.Parse(started.StandardOutput.ReadLine()!, System.Globalization.CultureInfo.InvariantCulture);
            started.WaitForExit();
        }
        Thread.Sleep(1000);
        Say($"attach: {Brief(await session.AttachAsync(pid, source, here, "stops in Use", CancellationToken.None))}");
    }
    else
    {
        string launch = await session.LaunchAsync("dotnet", new[] { "exec", targetDll, heartbeat }, null, source, here, "stops in Use", null, CancellationToken.None);
        using (JsonDocument d = JsonDocument.Parse(launch)) pid = d.RootElement.GetProperty("pid").GetInt32();
        Say($"launch: {Brief(launch)}");
    }
    await session.ClearBreakpointsAsync(null, CancellationToken.None);
    if (getter == "None")
    {
        // No breakpoint and no eval: the target just runs.
        Say($"continue, no breakpoint: {Brief(await session.ContinueAsync("runs", false, CancellationToken.None))}");
        string b0 = Beat(), s0 = Side(); Thread.Sleep(3000);
        Say($"3 s later; heartbeat {b0} -> {Beat()}, side {s0} -> {Side()}");
        Console.WriteLine($"VANISH pid={pid} beat={heartbeat}");
        Console.Out.Flush();
        Process.GetCurrentProcess().Kill();
    }
    Say($"conditional breakpoint: {Brief(await session.SetBreakpointAsync(source, here, $"holder.{getter} == 1", null, null, null, CancellationToken.None))}");
    if (ending == "foreign")
    {
        int sideLine = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// SIDE", StringComparison.Ordinal)) + 1;
        Say($"breakpoint in Side: {Brief(await session.SetBreakpointAsync(source, sideLine, null, null, null, null, CancellationToken.None))}");
        for (int i = 1; i <= 4; i++)
            Say($"continue {i}: {Brief(await session.ContinueAsync("stops in Use or in Side", true, CancellationToken.None))}");
        Say($"stop: {Brief(await session.StopAsync("ends", CancellationToken.None))}");
        return;
    }
    Say($"continue: {Brief(await session.ContinueAsync("the condition is evaluated", true, CancellationToken.None))}");
    string beat = Beat(), side = Side(); Thread.Sleep(3000);
    Say($"3 s later; heartbeat {beat} -> {Beat()}, side {side} -> {Side()}");
    switch (ending)
    {
        case "stop":
            Say($"stop: {Brief(await session.StopAsync("ends", CancellationToken.None))}");
            break;
        case "detach":
            Say($"detach: {Brief(await session.DetachAsync("runs on", CancellationToken.None))}");
            beat = Beat(); side = Side(); Thread.Sleep(1000);
            string after = Beat(), sideAfter = Side();
            Say($"over 1 s after the detach: heartbeat {beat} -> {after} ({(beat == after ? "STILL" : "runs")}), side {side} -> {sideAfter} ({(side == sideAfter ? "STILL" : "runs")})");
            if (OperatingSystem.IsWindows()) break;
            Process.Start("kill", new[] { "-TERM", pid.ToString() })!.WaitForExit();
            bool ended = false;
            for (int i = 0; i < 20 && !ended; i++) { Thread.Sleep(100); try { ended = Process.GetProcessById(pid).HasExited; } catch (ArgumentException) { ended = true; } }
            Say($"SIGTERM: {(ended ? "ended" : "NOT ended within 2 s")}");
            break;
        case "vanish":
            Console.WriteLine($"VANISH pid={pid} beat={heartbeat}");
            Console.Out.Flush();
            Process.GetCurrentProcess().Kill();
            break;
        case "continue":
            await session.ClearBreakpointsAsync(null, CancellationToken.None);
            await session.SetBreakpointAsync(source, here, null, null, null, null, CancellationToken.None);
            Say($"continue to a plain breakpoint: {Brief(await session.ContinueAsync("stops at the plain breakpoint", true, CancellationToken.None))}");
            Say($"stop: {Brief(await session.StopAsync("ends", CancellationToken.None))}");
            break;
    }
}
catch (Exception ex) { Say($"EXCEPTION {ex.GetType().Name}: {ex.Message}"); }
finally
{
    bool alive = false;
    try { alive = pid != 0 && !Process.GetProcessById(pid).HasExited; } catch (ArgumentException) { }
    if (alive) { Say($"target {pid} still alive at the end; killed"); Process.GetProcessById(pid).Kill(); }
    File.Delete(heartbeat);
}
Console.WriteLine("done");

sealed class Recorder(Action<string> say) : IDebugEventSink
{
    public void OnEvent(string name) { }
    public void OnLog(LogRecord record) => say($"  log: {record.Message}");
    public void OnAnomaly(EngineAnomaly anomaly) => say($"  ANOMALY {anomaly.Kind} {anomaly.Operation}: {anomaly.Observed}");
}
