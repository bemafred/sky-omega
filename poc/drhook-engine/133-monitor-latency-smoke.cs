#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 133 — when has the monitor a collection's events, if the target stops just after it?
//
// Why: ADR-019 has every reply summarize the collections since the previous reply. The runtime sends an EventPipe
// session's events in batches 100 ms apart, from a thread of its own (ep-session.c, streaming_thread). A stop halts the
// target's managed threads; if a collection's events are not read by then, the reply would report none. A first version
// of this probe read the session with TraceEvent, and at every stop the last collection was missing: TraceEvent keeps the
// newest events until a later one arrives (EventCache.cs), and at a stop none does. So the engine has a reader of its own.
//
// What: 133-monitor-latency-target.cs under DebugSession, with the engine's GcMonitor opened while dbgshim holds the
// runtime. Two parts:
// - "stops": a breakpoint just after each beat's collection. At each stop the probe asks the monitor every millisecond,
//   with the target held, until it has that collection, at most 1 s, and notes how long after the stop that was.
// - "stall": no breakpoint, and a new thread each beat (finding 129). While the target runs, the probe asks the monitor
//   every 20 ms whether a collection is waiting on the debugger, and notes the longest wait it was told of. At the end it
//   compares that with the longest pause.
//
// Hypothesis: every collection is there within GcMonitor.BatchArrival of the stop, and none is counted at a wrong stop;
// during a stall the monitor says that a collection waits, to within a batch of its length. Falsified by a collection
// later than that, or by a pause over 500 ms of which the monitor told less than half while it lasted.
//
// Arguments: [beats] (default 40). Run from poc/drhook-engine.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Engine.Monitoring;

int beats = args.Length > 0 ? int.Parse(args[0], CultureInfo.InvariantCulture) : 40;
string source = Path.GetFullPath("133-monitor-latency-target.cs");
if (!File.Exists(source)) { Console.WriteLine($"no target at {source}: run from poc/drhook-engine"); return 2; }
int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("BEAT_HERE", StringComparison.Ordinal)) + 1;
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
Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, .NET {Environment.Version}, {Environment.ProcessorCount} cores; {beats} beats");

// The native calls are not bounded: the probe ends after 150 s whatever they do.
new Thread(() => { Thread.Sleep(150_000); Console.WriteLine("RESULT(3): not done in 150 s"); Console.Out.Flush(); Environment.Exit(3); })
{ IsBackground = true, Name = "watchdog" }.Start();

foreach (string part in new[] { "stops", "stall" })
{
    GcMonitor? monitor = null;
    string? whyNot = null;
    DebugSession session = DebugSession.Launch(dotnetHost, ["exec", dll, beats.ToString(CultureInfo.InvariantCulture), part == "stall" ? "yes" : "no"],
        Path.GetDirectoryName(dll), new AnomalySink(), entryModule: "133-monitor-latency-target",
        whileRuntimeHeld: held => monitor = GcMonitor.TryOpen(held, TimeSpan.FromSeconds(5), out whyNot));
    int pid = session.ProcessId;
    try
    {
        if (monitor is null) { Console.WriteLine($"{part}: no monitor: {whyNot}"); return 1; }
        StopInfo? hold = session.WaitForStop(TimeSpan.FromSeconds(20));
        if (hold is not { Reason: StopReason.EntryModuleLoaded }) { Console.WriteLine($"{part}: no hold ({hold?.Reason})"); return 1; }
        if (part == "stops")
        {
            session.SetBreakpointAtLine(source, marker);
            session.Resume();
            var latencies = new List<double>();
            int missing = 0, wrong = 0;
            for (int n = 1; n <= beats; n++)
            {
                StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(30));
                long stoppedAt = Stopwatch.GetTimestamp();
                if (stop is not { Reason: StopReason.Breakpoint }) { Console.WriteLine($"stops: stop {n} is {stop?.Reason.ToString() ?? "none"}"); break; }
                int seen = 0;
                while ((seen += monitor.Summarize(null).Gen0) == 0 && Stopwatch.GetElapsedTime(stoppedAt).TotalMilliseconds < 1000) Thread.Sleep(1);
                if (seen == 0) missing++; else latencies.Add(Stopwatch.GetElapsedTime(stoppedAt).TotalMilliseconds);
                if (seen > 1) wrong++;
                session.Resume();
            }
            latencies.Sort();
            Console.WriteLine("stops, by 10 ms after the stop: " + string.Join(", ", latencies.GroupBy(l => (int)(l / 10) * 10).Select(g => $"{g.Key}: {g.Count()}")));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"stops: {latencies.Count} of {beats} collections were there while the target was held; after the stop: least {latencies.FirstOrDefault():F1}, median {(latencies.Count > 0 ? latencies[latencies.Count / 2] : 0):F1}, most {latencies.LastOrDefault():F1} ms, {latencies.Count(l => l > GcMonitor.BatchArrival.TotalMilliseconds)} after more than {GcMonitor.BatchArrival.TotalMilliseconds} ms; {missing} not within 1 s, {wrong} stops with more than one"));
            session.ClearBreakpoints();
            session.WaitForStop(TimeSpan.FromSeconds(30));
        }
        else
        {
            session.Resume();
            double toldOf = 0;
            StopInfo? end = null;
            var ran = Stopwatch.StartNew();
            while (end is null && ran.Elapsed.TotalSeconds < 90)
            {
                end = session.WaitForStop(TimeSpan.FromMilliseconds(20));
                if (monitor.WaitingOnDebugger is { } wait) toldOf = Math.Max(toldOf, wait.TotalMilliseconds);
            }
            GcSummary all = monitor.SummarizeAtTheEnd(TimeSpan.FromSeconds(2));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"stall: the target {(end is { Reason: StopReason.ProcessExited } ? "ended" : $"gave {end?.Reason.ToString() ?? "no stop"} within 90 s")}; {all.Gen0} collections, {all.DelayedByDebugger} delayed by the debugger with {all.Restarts} restarts; the longest pause {all.LongestPauseMs:F0} ms, of which the monitor told {toldOf:F0} ms while it lasted"));
        }
        if (monitor.Ended is { } ended) Console.WriteLine($"{part}: the monitor's events ended: {ended}");
    }
    finally
    {
        try { using Process target = Process.GetProcessById(pid); if (!target.HasExited) { target.Kill(); target.WaitForExit(10_000); } }
        catch (ArgumentException) { /* gone */ }
        session.Dispose();
        monitor?.Dispose();
    }
}
Console.WriteLine("RESULT(0): both parts completed");
return 0;

sealed class AnomalySink : IDebugEventSink
{
    public void OnEvent(string name) { }
    public void OnAnomaly(EngineAnomaly anomaly) => Console.WriteLine($"  anomaly: {anomaly.Kind} {anomaly.Operation}: {anomaly.Observed}");
}
