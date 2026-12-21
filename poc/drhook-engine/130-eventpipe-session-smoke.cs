#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 130 — what in an EventPipe session keeps finding 129's stall away?
//
// Why: finding 129. A debugged target that starts a thread as it collects stalls on omega for seconds to tens of
// seconds, under DrHook and under Rider alike (Rider with its Monitoring off: 3 of 3). With Rider's Monitoring on, which
// starts the target through a diagnostic port, Rider's runs did not stall (0 of 5); nor did DrHook's with a dotnet-trace
// session of GC events (Microsoft-Windows-DotNETRuntime, keyword GC, informational) opened before the beats (0 of 3,
// against 2 of 2 without). Those traces showed every collection backing off: ThreadSuspend::SuspendEE restarted the
// runtime and tried again, up to 6,034 times in one suspension, while the runtime's debugger counted a thread at an
// unsafe place. Not known: whether the GC events themselves (each restart writes two) or an open session keeps the stall
// away. That decides what a mitigation in DrHook would have to be.
//
// What: probe 129's target ("none yes <beats>": a new thread each beat, no spinner), waiting at a go-file before its
// first beat, in six cases of <runs> runs each. Four are launched under DrHook (DebugSession, no breakpoint after the
// launch's hold): with no session, with a session of GC events, with a session of exception events only (open, and
// writing nothing here, as the target throws none), and with the System.Runtime event counters once a second. Two run
// with no debugger: with the session of GC events, and with none. The session is opened with DrHook's DiagnosticsClient
// before the go-file is made, and read on a thread of its own, which counts the runtime's GC events by id: 1 GCStart,
// 9 GCSuspendEEBegin, 8 GCSuspendEEEnd, 7 GCRestartEEBegin. A restart between a suspension's begin and its end is a
// back-off.
//
// Hypothesis: the GC events keep the stall away, not the open session. Each back-off writes events, and the retries slow
// enough for the new thread to get through. So the session of GC events gives no stall; the session of exception events
// and the counters stall as no session does. With no debugger no case stalls, and the GC events cost no beat over 10 ms.
// Falsified by a stall with GC events, or by none in all runs with exception events only or with the counters.
//
// Arguments: [runs] (default 3) [beats] (default 30) [case] (one case by name, or "all", the default). Run from
// poc/drhook-engine.

using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Tracing;
using SkyOmega.DrHook.Engine;

int runs = args.Length > 0 ? int.Parse(args[0], CultureInfo.InvariantCulture) : 3;
int beats = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 30;
string? only = args.Length > 2 && args[2] != "all" ? args[2] : null;
string source = Path.GetFullPath("129-gc-stall-target.cs");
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
Console.WriteLine($"target: {dll}, none yes {beats}; {runs} runs a case");

// A step that has not returned in 120 s ends the probe: the native calls are not bounded.
var clock = Stopwatch.StartNew();
string step = "build";
long stepAt = 0;
new Thread(() =>
{
    while (true)
    {
        Thread.Sleep(200);
        long ranMs = clock.ElapsedMilliseconds - Volatile.Read(ref stepAt);
        if (ranMs < 120_000) continue;
        Console.WriteLine($"RESULT(3): '{Volatile.Read(ref step)}' has not returned in {ranMs} ms");
        Console.Out.Flush();
        Environment.Exit(3);
    }
}) { IsBackground = true, Name = "watchdog" }.Start();

var runtimeProvider = new Guid("e13c0d23-ccbc-4e12-931b-d9cc2eee27e4"); // Microsoft-Windows-DotNETRuntime
(string Name, bool Debugger, string Session)[] cases =
[
    ("debugger, no session", true, "none"),
    ("debugger, GC events", true, "gc"),
    ("debugger, exception events only", true, "exceptions"),
    ("debugger, event counters", true, "counters"),
    ("no debugger, GC events", false, "gc"),
    ("no debugger, no session", false, "none"),
];

var summary = new List<string>();
foreach (var c in cases)
{
    if (only is not null && c.Name != only) continue;
    int stalledRuns = 0;
    double worstBeat = 0;
    long allRestarts = 0;
    for (int run = 1; run <= runs; run++)
    {
        string report = Path.Combine(Path.GetTempPath(), $"probe130-{Guid.NewGuid():N}.txt");
        string go = report + ".go";
        string[] targetArgs = ["exec", dll, "none", "yes", beats.ToString(CultureInfo.InvariantCulture), report, go];
        var runClock = Stopwatch.StartNew();
        Volatile.Write(ref stepAt, clock.ElapsedMilliseconds); step = $"{c.Name}, run {run}";
        string outcome = "";
        DebugSession? session = null;
        Process? plain = null;
        int pid;
        if (c.Debugger)
        {
            session = DebugSession.Launch(dotnetHost, targetArgs, Path.GetDirectoryName(dll), new AnomalySink(clock),
                entryModule: "129-gc-stall-target");
            pid = session.ProcessId;
        }
        else
        {
            var start = new ProcessStartInfo(dotnetHost) { UseShellExecute = false };
            foreach (string a in targetArgs) start.ArgumentList.Add(a);
            plain = Process.Start(start)!;
            pid = plain.Id;
        }

        EventPipeSession? pipe = null;
        Thread? reader = null;
        int events = 0, collections = 0, suspensions = 0, backedOff = 0, restartsInAll = 0, mostRestarts = 0, restartsNow = 0;
        double suspendedAt = -1, longestSuspensionMs = 0;
        string? readError = null;
        try
        {
            if (session is not null)
            {
                StopInfo? hold = session.WaitForStop(TimeSpan.FromSeconds(15));
                if (hold is not { Reason: StopReason.EntryModuleLoaded }) outcome = $"no hold: {hold?.Reason.ToString() ?? "none within 15 s"}";
                else session.Resume();
            }
            // The report's first line is written before the target waits at the go-file.
            var waitedAt = Stopwatch.StartNew();
            while (outcome == "" && waitedAt.ElapsedMilliseconds < 15_000 && !(File.Exists(report) && new FileInfo(report).Length > 0)) Thread.Sleep(20);
            if (outcome == "" && !(File.Exists(report) && new FileInfo(report).Length > 0)) outcome = "the target did not reach its go-file wait within 15 s";

            if (outcome == "" && c.Session != "none")
            {
                EventPipeProvider[] providers = c.Session switch
                {
                    "gc" => [new EventPipeProvider("Microsoft-Windows-DotNETRuntime", EventLevel.Informational, 0x1)],
                    "exceptions" => [new EventPipeProvider("Microsoft-Windows-DotNETRuntime", EventLevel.Informational, 0x8000)],
                    _ => [new EventPipeProvider("System.Runtime", EventLevel.Informational, 0,
                        new Dictionary<string, string> { ["EventCounterIntervalSec"] = "1" })],
                };
                pipe = new DiagnosticsClient(pid).StartEventPipeSession(providers, requestRundown: false, circularBufferMB: 16);
                EventPipeSession opened = pipe;
                reader = new Thread(() =>
                {
                    try
                    {
                        using var stream = new EventPipeEventSource(opened.EventStream);
                        stream.AllEvents += e =>
                        {
                            events++;
                            if (e.ProviderGuid != runtimeProvider) return;
                            switch ((int)e.ID)
                            {
                                case 1: collections++; break;
                                case 9: suspendedAt = e.TimeStampRelativeMSec; restartsNow = 0; break;
                                case 7: if (suspendedAt >= 0) restartsNow++; break;
                                case 8:
                                    if (suspendedAt < 0) break;
                                    suspensions++;
                                    if (restartsNow > 0) backedOff++;
                                    restartsInAll += restartsNow;
                                    mostRestarts = Math.Max(mostRestarts, restartsNow);
                                    longestSuspensionMs = Math.Max(longestSuspensionMs, e.TimeStampRelativeMSec - suspendedAt);
                                    suspendedAt = -1;
                                    break;
                            }
                        };
                        stream.Process();
                    }
                    catch (Exception ex) { readError = $"{ex.GetType().Name}: {ex.Message}"; }
                }) { IsBackground = true, Name = "session reader" };
                reader.Start();
                Thread.Sleep(200);
            }

            if (outcome == "")
            {
                File.WriteAllText(go, "");
                if (session is not null)
                {
                    StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(60));
                    outcome = stop is null ? "did not end within 60 s; killed" : stop.Reason == StopReason.ProcessExited ? "ended" : $"a {stop.Reason} stop";
                }
                else
                {
                    bool ended = plain!.WaitForExit(60_000);
                    outcome = ended ? $"ended, exit {plain.ExitCode}" : "did not end within 60 s; killed";
                }
            }
        }
        finally
        {
            // A target still running is killed before the dispose: the detach needs the target synchronized, and a
            // stalled one may not let the debugger synchronize it.
            try
            {
                using Process target = Process.GetProcessById(pid);
                if (!target.HasExited) { target.Kill(); target.WaitForExit(10_000); }
            }
            catch (ArgumentException) { /* gone */ }
            if (pipe is not null)
            {
                try { pipe.Stop(); }
                catch (Exception ex) when (ex is ServerNotAvailableException or ServerErrorException or IOException or TimeoutException) { /* the target has ended */ }
                reader?.Join(10_000);
                pipe.Dispose();
            }
            session?.Dispose();
            plain?.Dispose();
            try { File.Delete(go); } catch (IOException) { }
        }

        string[] reported = File.Exists(report) ? File.ReadAllLines(report) : [];
        string targetRuntime = reported.FirstOrDefault(l => l.StartsWith("runtime ", StringComparison.Ordinal))?["runtime ".Length..] ?? "not reported";
        try { File.Delete(report); } catch (IOException) { }
        double[] beatMs = reported.Where(l => l.StartsWith("beat ", StringComparison.Ordinal))
            .Select(l => double.Parse(l.Split(' ')[2], CultureInfo.InvariantCulture)).ToArray();
        double worst = beatMs.Length > 0 ? beatMs.Max() : 0;
        int slow = beatMs.Count(ms => ms > 1000);
        bool stalled = slow > 0 || beatMs.Length < beats;
        if (stalled) stalledRuns++;
        worstBeat = Math.Max(worstBeat, worst);
        allRestarts += restartsInAll;
        string observed = c.Session == "none" ? "no session"
            : $"session: {events} events, {collections} collections, {backedOff} of {suspensions} suspensions backed off, " +
              $"{restartsInAll} restarts, the most in one {mostRestarts}, the longest suspension {longestSuspensionMs:F1} ms" +
              (readError is null ? "" : $", read error {readError}");
        Console.WriteLine($"{c.Name}, run {run} (target on .NET {targetRuntime}): {outcome}; {beatMs.Length} of {beats} beats reported, " +
            $"the longest {worst:F1} ms, {slow} over 1 s; {observed}; {runClock.ElapsedMilliseconds} ms");
    }
    summary.Add($"{c.Name}: {stalledRuns} of {runs} runs stalled (a beat over 1 s, or beats missing); the longest beat {worstBeat:F1} ms" +
        (c.Session == "gc" ? $"; {allRestarts} back-off restarts seen" : ""));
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
