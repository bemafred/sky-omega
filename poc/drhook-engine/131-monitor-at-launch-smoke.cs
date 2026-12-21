#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 131 — how is a session of GC events open before a launched target's first statement?
//
// Why: ADR-019 (Proposed) puts an EventPipe session of GC events beside every debug session. It keeps finding 129's stall
// away (finding 130) and gives the replies the GC's numbers. It has to be open before the target starts its first thread,
// and a session cannot be opened while the debugger holds the target at a stop. The runtime's startup (release/10.0
// 77a1a81, ceemain.cpp EEStartupHelper) runs its diagnostics server first (line 723), pauses there if its port is set to
// suspend (724), and only then starts its debugger (853), which waits for dbgshim.
//
// What: DebugSession.Launch of 131-monitor-at-launch-target.cs, whose first statement starts a thread and the second
// collects, in seven cases of <runs> runs each:
// - "no session": the control.
// - "after the launch": the session is requested as Launch returns, while the runtime loads its first modules. At the
//   entry-module hold the probe waits up to 500 ms for it before it resumes.
// - "at the hold": requested at the hold, and the target resumed at once.
// - "port suspend": DOTNET_DefaultDiagnosticPortSuspend=1. The runtime waits at its start; a thread finds it by a token in
//   its environment, opens the session and resumes it, while Launch is still waiting for the runtime.
// - "port suspend, cleared": the same, and before the resume the client sets the variable to 0 in the target.
// - "environment": the session comes from DOTNET_EnableEventPipe and its companions, into a file read after the end.
// - "startup callback": opened in Launch's whileRuntimeHeld, while dbgshim's startup callback holds the runtime. Added after
//   the first runs, first in an engine variant (findings/131-monitor-at-launch/engine-variant.diff), then in the engine.
// Per run: when the session was open against when the hold came; the first collection it saw (GCStart's Count, 1 for the
// first); the first beat and the longest; whether the target's own .NET child ended; and the session's numbers beside the
// target's own (collections by generation, pause, heap size).
//
// Hypothesis:
// - "after the launch" is open before the hold in every run, and sees collection 1.
// - "at the hold" races the first statement, and misses collection 1 in some runs.
// - "port suspend" sees collection 1, and the target's child never ends: it inherits the variable, and nobody resumes it.
//   Cleared, the child ends.
// - "environment" sees collection 1, and leaves a second file, the child's.
// - The session's collections equal the target's own when it saw collection 1.
// Falsified, for the way to build: a run of "after the launch" that misses collection 1 or has a beat over 1 s.
//
// Arguments: [runs] (default 3) [beats] (default 30) [case] (one case by name, or "all", the default). Run from
// poc/drhook-engine.

using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;
using SkyOmega.DrHook.Engine;

int runs = args.Length > 0 ? int.Parse(args[0], CultureInfo.InvariantCulture) : 3;
int beats = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 30;
string? only = args.Length > 2 && args[2] != "all" ? args[2] : null;
string source = Path.GetFullPath("131-monitor-at-launch-target.cs");
if (!File.Exists(source)) { Console.WriteLine($"no target at {source}: run from poc/drhook-engine"); return 2; }
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(
    Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");

var build = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
foreach (string a in new[] { "build", source, "-c", "Debug", "-v:m" }) build.ArgumentList.Add(a);
string? dll = null;
using (Process b = Process.Start(build)!)
{
    string output = b.StandardOutput.ReadToEnd();
    b.StandardError.ReadToEnd();
    b.WaitForExit();
    foreach (string line in output.Split('\n'))
    {
        int arrow = line.IndexOf("-> ", StringComparison.Ordinal);
        if (arrow >= 0 && line.TrimEnd().EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) dll = line[(arrow + 3)..].Trim();
    }
    if (dll is null) { Console.WriteLine($"the target did not build:\n{output}"); return 2; }
}
Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, .NET {Environment.Version}, {Environment.ProcessorCount} cores");
Console.WriteLine($"target: {dll}, {beats} beats; {runs} runs a case");

// A run that has not ended in 150 s ends the probe: the native calls are not bounded.
var clock = Stopwatch.StartNew();
string step = "build";
long stepAt = 0;
new Thread(() =>
{
    while (true)
    {
        Thread.Sleep(200);
        long ranMs = clock.ElapsedMilliseconds - Volatile.Read(ref stepAt);
        if (ranMs < 150_000) continue;
        Console.WriteLine($"RESULT(3): '{Volatile.Read(ref step)}' has not returned in {ranMs} ms");
        Console.Out.Flush();
        Environment.Exit(3);
    }
}) { IsBackground = true, Name = "watchdog" }.Start();

EventPipeProvider[] gcEvents = [new EventPipeProvider("Microsoft-Windows-DotNETRuntime", EventLevel.Informational, 0x1)];
string[] cases = ["no session", "after the launch", "at the hold", "port suspend", "port suspend, cleared", "environment", "startup callback"];
var summary = new List<string>();
foreach (string c in cases)
{
    if (only is not null && c != only) continue;
    int stalledRuns = 0, sawFirst = 0, openBeforeHold = 0, childEnded = 0, sameCounts = 0;
    double worstBeat = 0, worstFirst = 0;
    for (int run = 1; run <= runs; run++)
    {
        Volatile.Write(ref stepAt, clock.ElapsedMilliseconds); step = $"{c}, run {run}";
        string token = Guid.NewGuid().ToString("N");
        string report = Path.Combine(Path.GetTempPath(), $"probe131-{token}.txt");
        string traces = Path.Combine(Path.GetTempPath(), $"probe131-{token}");
        Directory.CreateDirectory(traces);
        var env = new Dictionary<string, string> { ["PROBE131"] = token };
        if (c.StartsWith("port suspend", StringComparison.Ordinal)) env["DOTNET_DefaultDiagnosticPortSuspend"] = "1";
        if (c == "environment")
        {
            env["DOTNET_EnableEventPipe"] = "1";
            env["DOTNET_EventPipeConfig"] = "Microsoft-Windows-DotNETRuntime:0x1:4";
            env["DOTNET_EventPipeOutputPath"] = Path.Combine(traces, "{pid}.nettrace");
            env["DOTNET_EventPipeCircularMB"] = "16";
        }

        // What the session saw. Written by the reader's thread, read after it has ended.
        int gen0 = 0, gen1 = 0, gen2 = 0, firstSeen = 0, backedOff = 0, restarts = 0, restartsNow = 0;
        double suspendedAt = -1, pauseMs = 0;
        long heapBytes = 0;
        bool suspended = false;
        string? readError = null;
        void Read(Stream trace)
        {
            try
            {
                using var events = new EventPipeEventSource(trace);
                events.Clr.GCStart += e =>
                {
                    if (firstSeen == 0) firstSeen = e.Count;
                    gen0++;
                    if (e.Depth >= 1) gen1++;
                    if (e.Depth >= 2) gen2++;
                };
                events.Clr.GCSuspendEEStart += e =>
                {
                    if (e.Reason is not (GCSuspendEEReason.SuspendForGC or GCSuspendEEReason.SuspendForGCPrep)) return;
                    suspendedAt = e.TimeStampRelativeMSec; suspended = false; restartsNow = 0;
                };
                events.Clr.GCSuspendEEStop += _ =>
                {
                    if (suspendedAt < 0) return;
                    suspended = true;
                    if (restartsNow > 0) backedOff++;
                    restarts += restartsNow;
                };
                events.Clr.GCRestartEEStart += _ => { if (suspendedAt >= 0 && !suspended) restartsNow++; };
                events.Clr.GCRestartEEStop += e =>
                {
                    if (suspendedAt < 0 || !suspended) return;
                    pauseMs += e.TimeStampRelativeMSec - suspendedAt; suspendedAt = -1;
                };
                events.Clr.GCHeapStats += e => heapBytes = e.TotalHeapSize;
                events.Process();
            }
            catch (Exception ex) { readError = $"{ex.GetType().Name}: {ex.Message}"; }
        }

        var runClock = Stopwatch.StartNew();
        double requestedMs = -1, openedMs = -1, launchedMs = -1, holdMs = -1;
        string? openError = null;
        EventPipeSession? pipe = null;
        Thread? reader = null, opener = null;
        using var opened = new ManualResetEventSlim(false);

        // Opens the session on the target, retrying while its diagnostics server is not up, and starts the reader.
        void Open(int targetPid)
        {
            requestedMs = runClock.Elapsed.TotalMilliseconds;
            while (true)
            {
                try
                {
                    EventPipeSession started = new DiagnosticsClient(targetPid).StartEventPipeSession(gcEvents, requestRundown: false, circularBufferMB: 16);
                    openedMs = runClock.Elapsed.TotalMilliseconds;
                    pipe = started;
                    reader = new Thread(() => Read(started.EventStream)) { IsBackground = true, Name = "session reader" };
                    reader.Start();
                    return;
                }
                catch (ServerNotAvailableException) when (runClock.Elapsed.TotalMilliseconds - requestedMs < 15_000) { Thread.Sleep(2); }
            }
        }

        if (c.StartsWith("port suspend", StringComparison.Ordinal))
        {
            HashSet<int> before = [.. DiagnosticsClient.GetPublishedProcesses()];
            opener = new Thread(() =>
            {
                try
                {
                    while (runClock.ElapsedMilliseconds < 20_000)
                    {
                        foreach (int candidate in DiagnosticsClient.GetPublishedProcesses())
                        {
                            if (before.Contains(candidate)) continue;
                            var client = new DiagnosticsClient(candidate);
                            try { if (client.GetProcessEnvironment().GetValueOrDefault("PROBE131") != token) { before.Add(candidate); continue; } }
                            catch (ServerNotAvailableException) { continue; }
                            Open(candidate);
                            if (c.EndsWith("cleared", StringComparison.Ordinal)) client.SetEnvironmentVariable("DOTNET_DefaultDiagnosticPortSuspend", "0");
                            client.ResumeRuntime();
                            return;
                        }
                        Thread.Sleep(2);
                    }
                    openError = "the target was not found within 20 s";
                }
                catch (Exception ex) { openError = $"{ex.GetType().Name}: {ex.Message}"; }
                finally { opened.Set(); }
            }) { IsBackground = true, Name = "session opener" };
            opener.Start();
        }

        string outcome;
        DebugSession session = DebugSession.Launch(dotnetHost, ["exec", dll, beats.ToString(CultureInfo.InvariantCulture), report],
            Path.GetDirectoryName(dll), new AnomalySink(clock), entryModule: "131-monitor-at-launch-target", env: env,
            whileRuntimeHeld: c != "startup callback" ? null : heldPid =>
            {
                try { Open(heldPid); }
                catch (Exception ex) { openError = $"{ex.GetType().Name}: {ex.Message}"; }
            });
        launchedMs = runClock.Elapsed.TotalMilliseconds;
        int pid = session.ProcessId;
        try
        {
            if (c == "after the launch")
            {
                opener = new Thread(() =>
                {
                    try { Open(pid); }
                    catch (Exception ex) { openError = $"{ex.GetType().Name}: {ex.Message}"; }
                    finally { opened.Set(); }
                }) { IsBackground = true, Name = "session opener" };
                opener.Start();
            }
            StopInfo? hold = session.WaitForStop(TimeSpan.FromSeconds(20));
            holdMs = runClock.Elapsed.TotalMilliseconds;
            if (hold is not { Reason: StopReason.EntryModuleLoaded }) outcome = $"no hold: {hold?.Reason.ToString() ?? "none within 20 s"}";
            else
            {
                if (c == "after the launch") opened.Wait(500);
                if (c == "at the hold")
                {
                    opener = new Thread(() =>
                    {
                        try { Open(pid); }
                        catch (Exception ex) { openError = $"{ex.GetType().Name}: {ex.Message}"; }
                        finally { opened.Set(); }
                    }) { IsBackground = true, Name = "session opener" };
                    opener.Start();
                }
                session.Resume();
                StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(90));
                outcome = stop is null ? "did not end within 90 s; killed" : stop.Reason == StopReason.ProcessExited ? "ended" : $"a {stop.Reason} stop";
            }
        }
        finally
        {
            // A target still running is killed before the dispose: a stalled one may not let the debugger synchronize it.
            try
            {
                using Process target = Process.GetProcessById(pid);
                if (!target.HasExited) { target.Kill(); target.WaitForExit(10_000); }
            }
            catch (ArgumentException) { /* gone */ }
            opener?.Join(20_000);
            if (pipe is not null)
            {
                try { pipe.Stop(); }
                catch (Exception ex) when (ex is ServerNotAvailableException or ServerErrorException or IOException or TimeoutException) { /* the target has ended */ }
                reader?.Join(10_000);
                pipe.Dispose();
            }
            session.Dispose();
        }

        string[] files = Directory.GetFiles(traces);
        if (c == "environment" && File.Exists(Path.Combine(traces, $"{pid}.nettrace")))
        {
            using FileStream trace = File.OpenRead(Path.Combine(traces, $"{pid}.nettrace"));
            Read(trace);
        }
        string[] reported = File.Exists(report) ? File.ReadAllLines(report) : [];
        try { File.Delete(report); Directory.Delete(traces, recursive: true); } catch (IOException) { }

        double[] beatMs = reported.Where(l => l.StartsWith("beat ", StringComparison.Ordinal))
            .Select(l => double.Parse(l.Split(' ')[2], CultureInfo.InvariantCulture)).ToArray();
        double worst = beatMs.Length > 0 ? beatMs.Max() : 0;
        int slow = beatMs.Count(ms => ms > 1000);
        if (slow > 0 || beatMs.Length < beats) stalledRuns++;
        worstBeat = Math.Max(worstBeat, worst);
        if (beatMs.Length > 0) worstFirst = Math.Max(worstFirst, beatMs[0]);
        string child = reported.FirstOrDefault(l => l.StartsWith("child ", StringComparison.Ordinal)) ?? "child not reported";
        if (child.StartsWith("child ended", StringComparison.Ordinal)) childEnded++;
        if (firstSeen == 1) sawFirst++;
        bool beforeHold = openedMs >= 0 && holdMs >= 0 && openedMs < holdMs;
        if (beforeHold) openBeforeHold++;

        string[]? own = reported.FirstOrDefault(l => l.StartsWith("own ", StringComparison.Ordinal))?.Split(' ');
        string compared = own is null ? "the target's own numbers not reported"
            : string.Create(CultureInfo.InvariantCulture, $"session gen0/1/2 {gen0}/{gen1}/{gen2}, pause {pauseMs:F1} ms, heap {heapBytes}; own {own[1]}/{own[2]}/{own[3]}, pause {own[4]} ms, heap {own[5]}");
        if (own is not null && own[1] == $"{gen0}" && own[2] == $"{gen1}" && own[3] == $"{gen2}") sameCounts++;
        string opening = c switch
        {
            "no session" => "",
            "environment" => $"; {files.Length} trace files",
            _ => string.Create(CultureInfo.InvariantCulture, $"; requested at {requestedMs:F0} ms, open at {openedMs:F0} ms, {(beforeHold ? "before" : "after")} the hold"),
        };
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{c}, run {run}: {outcome}; launch returned at {launchedMs:F0} ms, hold at {holdMs:F0} ms{opening}; first collection seen {firstSeen}; {beatMs.Length} of {beats} beats, the first {(beatMs.Length > 0 ? beatMs[0] : 0):F1} ms, the longest {worst:F1} ms, {slow} over 1 s; {backedOff} suspensions backed off, {restarts} restarts; {compared}; {child}{(openError is null ? "" : $"; open error {openError}")}{(readError is null ? "" : $"; read error {readError}")}; {runClock.ElapsedMilliseconds} ms"));
    }
    summary.Add(string.Create(CultureInfo.InvariantCulture,
        $"{c}: {stalledRuns} of {runs} runs stalled; the longest first beat {worstFirst:F1} ms, the longest beat {worstBeat:F1} ms; open before the hold {openBeforeHold}, saw collection 1 {sawFirst}, same counts as the target's own {sameCounts}, the target's child ended {childEnded}, each of {runs}"));
}
Console.WriteLine();
foreach (string line in summary) Console.WriteLine(line);
Console.WriteLine("RESULT(0): every run completed");
return 0;

sealed class AnomalySink(Stopwatch clock) : IDebugEventSink
{
    public void OnEvent(string name) { }
    public void OnAnomaly(EngineAnomaly anomaly) =>
        Console.WriteLine($"  anomaly at {clock.ElapsedMilliseconds} ms: {anomaly.Kind} {anomaly.Operation}: {anomaly.Observed}");
}
