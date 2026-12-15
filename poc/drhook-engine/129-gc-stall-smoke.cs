#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 129 — what does a debugged target need, to stall in its GC after a continue (finding 128)?
//
// Why: probe 128's target, with a thread counting in a loop that makes no call, sometimes made no progress after a
// breakpoint stop and a continue, for 5 s to more than 60 s, and never without a debugger. A sample showed its GC in
// ThreadSuspend::SuspendEE's branch that backs off while the runtime's debugger counts a thread stopped at an unsafe
// place (release/10.0, threadsuspend.cpp), though DrHook had continued and its pump waited for a callback. In the
// runtime's debugger that count is raised by a thread that sends an event from an unsafe place, until the debugger
// answers it. Each beat of that target started a thread, which sends CreateThread, just as the main thread collects.
//
// What: probe 129's target in eight cases, <runs> runs of <beats> beats each: the spinning thread with no call, with a
// call, or none; a new thread each beat or not; and launched under DrHook with a breakpoint stop each beat, launched under
// DrHook and never stopped, or run with no debugger. The target times each beat itself (allocation, thread start,
// GC.Collect(0)) and writes it to a report, so a stall measures itself in any case. A run is bounded: 30 s for a stop,
// 60 s for a run with none; then the target is killed.
//
// Hypothesis: the stall needs the spinning thread that makes no call, and an event the runtime's debugger must send
// while the GC suspends the runtime: the new threads' CreateThread, or the breakpoint's. So it comes with the tight
// spinner and new threads, with breakpoint stops and without them; never with no spinner, with the spinner that calls,
// or with no debugger. Unknown: whether the tight spinner with breakpoint stops and no new threads stalls. Falsified by
// a beat over 1 s in a case predicted not to stall, or by none in 5 runs of the tight spinner with new threads.
//
// Arguments: [runs] (default 5) [beats] (default 30) [case] (one case by name, or "all", the default) [runtime] (the
// target's runtime version, pinned with dotnet exec --fx-version; default the newest patch installed). Run from
// poc/drhook-engine.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using SkyOmega.DrHook.Engine;

int runs = args.Length > 0 ? int.Parse(args[0], CultureInfo.InvariantCulture) : 5;
int beats = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 30;
string? only = args.Length > 2 && args[2] != "all" ? args[2] : null;
string? fxVersion = args.Length > 3 ? args[3] : null;   // the target's runtime, pinned with dotnet exec --fx-version
string source = Path.GetFullPath("129-gc-stall-target.cs");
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
Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, .NET {Environment.Version}, {Environment.ProcessorCount} cores");
Console.WriteLine($"target: {dll}; breakpoint at {Path.GetFileName(source)}:{marker}; {runs} runs of {beats} beats a case");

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

(string Name, string Spinner, string Sleepers, string Debugger)[] cases =
[
    ("tight, new threads, stops", "tight", "yes", "stops"),
    ("tight, new threads, no stops", "tight", "yes", "attached"),
    ("tight, no new threads, stops", "tight", "no", "stops"),
    ("tight, no new threads, no stops", "tight", "no", "attached"),
    ("no spinner, new threads, stops", "none", "yes", "stops"),
    ("no spinner, new threads, no stops", "none", "yes", "attached"),
    ("calling spinner, new threads, stops", "call", "yes", "stops"),
    ("tight, new threads, no debugger", "tight", "yes", "none"),
];

var summary = new List<string>();
foreach (var c in cases)
{
    if (only is not null && c.Name != only) continue;
    int stalledRuns = 0;
    double worstBeat = 0;
    for (int run = 1; run <= runs; run++)
    {
        string report = Path.Combine(Path.GetTempPath(), $"probe129-{Guid.NewGuid():N}.txt");
        string[] targetArgs = fxVersion is null
            ? ["exec", dll, c.Spinner, c.Sleepers, beats.ToString(CultureInfo.InvariantCulture), report]
            : ["exec", "--fx-version", fxVersion, dll, c.Spinner, c.Sleepers, beats.ToString(CultureInfo.InvariantCulture), report];
        var runClock = Stopwatch.StartNew();
        string outcome;
        long longestWaitMs = 0;
        Volatile.Write(ref stepAt, clock.ElapsedMilliseconds); step = $"{c.Name}, run {run}";
        if (c.Debugger == "none")
        {
            var start = new ProcessStartInfo(dotnetHost) { UseShellExecute = false };
            foreach (string a in targetArgs) start.ArgumentList.Add(a);
            using Process target = Process.Start(start)!;
            bool ended = target.WaitForExit(60_000);
            if (!ended) { target.Kill(); target.WaitForExit(); }
            outcome = ended ? $"ended, exit {target.ExitCode}" : "did not end within 60 s; killed";
        }
        else
        {
            DebugSession session = DebugSession.Launch(dotnetHost, targetArgs, Path.GetDirectoryName(dll), new AnomalySink(clock),
                entryModule: "129-gc-stall-target");
            int pid = session.ProcessId;
            try
            {
                StopInfo? hold = session.WaitForStop(TimeSpan.FromSeconds(15));
                if (hold is not { Reason: StopReason.EntryModuleLoaded }) outcome = $"no hold: {hold?.Reason.ToString() ?? "none within 15 s"}";
                else if (c.Debugger == "stops")
                {
                    session.SetBreakpointAtLine(source, marker);
                    int stops = 0;
                    string? end = null;
                    while (end is null)
                    {
                        long resumedAt = runClock.ElapsedMilliseconds;
                        session.Resume();
                        StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(30));
                        longestWaitMs = Math.Max(longestWaitMs, runClock.ElapsedMilliseconds - resumedAt);
                        if (stop is null) end = $"no stop within 30 s, after {stops} stops; killed";
                        else if (stop.Reason == StopReason.ProcessExited) end = $"ended after {stops} stops";
                        else if (stop.Reason == StopReason.Breakpoint) stops++;
                        else end = $"a {stop.Reason} stop after {stops} stops";
                    }
                    outcome = end;
                }
                else
                {
                    session.Resume();
                    StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(60));
                    outcome = stop is null ? "did not end within 60 s; killed" : stop.Reason == StopReason.ProcessExited ? "ended" : $"a {stop.Reason} stop";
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
                session.Dispose();
            }
        }

        string[] reported = File.Exists(report) ? File.ReadAllLines(report) : [];
        string targetRuntime = reported.FirstOrDefault(l => l.StartsWith("runtime ", StringComparison.Ordinal))?["runtime ".Length..] ?? "not reported";
        string[] lines = reported.Where(l => l.StartsWith("beat ", StringComparison.Ordinal)).ToArray();
        try { File.Delete(report); } catch (IOException) { }
        double[] beatMs = lines.Select(l => double.Parse(l.Split(' ')[2], CultureInfo.InvariantCulture)).ToArray();
        double worst = beatMs.Length > 0 ? beatMs.Max() : 0;
        int slow = beatMs.Count(ms => ms > 1000);
        bool stalled = slow > 0 || beatMs.Length < beats;
        if (stalled) stalledRuns++;
        worstBeat = Math.Max(worstBeat, worst);
        Console.WriteLine($"{c.Name}, run {run} (target on .NET {targetRuntime}): {outcome}; {beatMs.Length} of {beats} beats reported, the longest {worst:F1} ms, " +
            $"{slow} over 1 s{(c.Debugger == "stops" ? $"; the longest wait for a stop {longestWaitMs} ms" : "")}; {runClock.ElapsedMilliseconds} ms");
    }
    summary.Add($"{c.Name}: {stalledRuns} of {runs} runs stalled (a beat over 1 s, or beats missing); the longest beat {worstBeat:F1} ms");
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
