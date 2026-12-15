#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 128 — which of a target's process metrics can DrHook read at a stop, at what cost, and what does the reading
// do to the target?
//
// Why: DRHOOK.md promised that every step, continue and pause response carries the target's working set, private
// bytes, thread count, GC heap size and collection counts, with deltas from the previous capture. Since the switch to
// DrHook.Engine at 1.8.1 the responses carry a placeholder; before it, under netcoredbg, they carried the first three,
// read with System.Diagnostics.Process, and never the GC numbers (EventPipe does not start while the target is
// stopped). Before restoring them, what each way of reading gives on each platform is not known: the BCL's Process for
// a stopped process (private bytes may have no meaning on macOS), and a func-eval of GC.CollectionCount and
// GC.GetTotalMemory, which runs code in the target, and while it runs may let the target's other threads run too.
//
// What: probe 128's target keeps 16 MB more, starts one more sleeping thread and collects each beat, then reads its own
// numbers into locals and reaches its marker. At <stops> stops there the probe reads, timing each: the BCL's Process for
// the target's pid (working set, private bytes, thread count), the target's own numbers from its locals, and a
// func-eval of GC.CollectionCount(0, 1, 2) and of GC.GetTotalMemory, with a spinning thread's count read before and
// after the evals. Then a Pause stop, with no thread: the Process read, and one eval.
//
// Hypothesis: the Process read works on a stopped target, in milliseconds, and its working set and thread count follow
// the target's own (+16 MB and +1 thread a beat); private bytes are unknown on macOS. A func-eval of
// GC.CollectionCount gives the counts the target read itself just before; whether the spinning thread advances during
// the evals is unknown. At the Pause stop the Process read works and an eval cannot be made. Falsified by a Process
// read that fails or reads zero for a stopped target, or counts that differ from the target's own.
//
// Arguments: [stops] (default 5) [no-eval]. Run from poc/drhook-engine.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Engine.Diagnostics;

int stops = args.Length > 0 ? int.Parse(args[0], CultureInfo.InvariantCulture) : 5;
bool evaluate = args.Length <= 1 || args[1] != "no-eval";
string source = Path.GetFullPath("128-process-metrics-target.cs");
if (!File.Exists(source)) { Console.WriteLine($"no target at {source}: run from poc/drhook-engine"); return 2; }
int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("METRICS_HERE", StringComparison.Ordinal)) + 1;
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
Console.WriteLine($"target: {dll}; breakpoint at {Path.GetFileName(source)}:{marker}; {stops} stops");

// Every wait below is bounded but the native calls are not: a step that has not returned in 60 s ends the probe.
var clock = Stopwatch.StartNew();
string step = "launch";
long stepAt = 0;
new Thread(() =>
{
    while (true)
    {
        Thread.Sleep(200);
        long ranMs = clock.ElapsedMilliseconds - Volatile.Read(ref stepAt);
        if (ranMs < 60_000) continue;
        Console.WriteLine($"RESULT(3): '{Volatile.Read(ref step)}' has not returned in {ranMs} ms");
        Console.Out.Flush();
        Environment.Exit(3);
    }
}) { IsBackground = true, Name = "watchdog" }.Start();

DebugSession session = DebugSession.Launch(dotnetHost, new[] { "exec", dll }, Path.GetDirectoryName(dll), new PrintingSink(clock),
    entryModule: "128-process-metrics-target");
int failures = 0;
Console.WriteLine($"target pid: {session.ProcessId}");
try
{
    Volatile.Write(ref stepAt, clock.ElapsedMilliseconds); step = "hold";
    StopInfo? hold = session.WaitForStop(TimeSpan.FromSeconds(15));
    Console.WriteLine($"hold: {hold?.Reason.ToString() ?? "none within 15 s"}");
    if (session.SetBreakpointAtLine(source, marker) == 0) { Console.WriteLine("RESULT(2): the breakpoint did not set"); return 2; }

    for (int n = 1; n <= stops; n++)
    {
        Volatile.Write(ref stepAt, clock.ElapsedMilliseconds); step = $"stop {n}";
        session.Resume();
        long resumedAt = clock.ElapsedMilliseconds;
        StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(5));
        if (stop is null)
        {
            // A stall: the next beat comes within 100 ms. Wait on, doing nothing else, so that what ends it is not
            // something this process does.
            Console.WriteLine($"stall: no stop within 5 s of the resume at {resumedAt} ms; waiting up to 40 s more");
            Volatile.Write(ref stepAt, clock.ElapsedMilliseconds);
            stop = session.WaitForStop(TimeSpan.FromSeconds(40));
            Console.WriteLine($"stall: {stop?.Reason.ToString() ?? "no stop"} at {clock.ElapsedMilliseconds} ms, {clock.ElapsedMilliseconds - resumedAt} ms after the resume");
        }
        if (stop is not { Reason: StopReason.Breakpoint })
        {
            Console.WriteLine($"stop {n}: {stop?.Reason.ToString() ?? "none within 45 s"}");
            failures++;
            if (stop is null)
            {
                // Where this process's threads are while no stop comes: the callback pump parked at a stop, or waiting
                // for a callback, or in a native call.
                Console.WriteLine("this process's managed stacks, sampled for 1 s:");
                try
                {
                    ObservationSnapshot snapshot = new StackInspector().CaptureAsync(Environment.ProcessId, 1000,
                        "probe 128: where the pump is while no stop comes", CancellationToken.None).GetAwaiter().GetResult();
                    Console.WriteLine(snapshot.ToJson());
                }
                catch (Exception e) { Console.WriteLine($"the capture failed: {e.GetType().Name}: {e.Message}"); }
            }
            break;
        }

        var read = Stopwatch.StartNew();
        string outside;
        try
        {
            using Process p = Process.GetProcessById(session.ProcessId);
            outside = $"working set {p.WorkingSet64 / 1048576.0:F1} MB, private {p.PrivateMemorySize64 / 1048576.0:F1} MB, " +
                $"virtual {p.VirtualMemorySize64 / 1048576.0:F1} MB, {p.Threads.Count} threads";
        }
        catch (Exception e) { outside = $"failed: {e.GetType().Name}: {e.Message}"; failures++; }
        long readMs = read.ElapsedMilliseconds;

        IReadOnlyList<LocalValue> locals = session.GetLocals(depth: 1);
        string Local(string name) => Convert.ToString(locals.FirstOrDefault(l => l.Name == name).RawValue, CultureInfo.InvariantCulture) ?? "?";
        double ws = Convert.ToDouble(locals.FirstOrDefault(l => l.Name == "workingSet").RawValue ?? 0L, CultureInfo.InvariantCulture) / 1048576.0;
        double total = Convert.ToDouble(locals.FirstOrDefault(l => l.Name == "totalMemory").RawValue ?? 0L, CultureInfo.InvariantCulture) / 1048576.0;
        object? SpinCount() => session.GetLocals(depth: 1).FirstOrDefault(l => l.Name == "spinner").Fields?.FirstOrDefault(f => f.Name == "Count").RawValue;

        Console.WriteLine($"stop {n}, beat {Local("beat")}:");
        Console.WriteLine($"  Process, from outside, {readMs} ms: {outside}");
        Console.WriteLine($"  the target's own:      working set {ws:F1} MB, GC.GetTotalMemory {total:F1} MB, collections {Local("gen0")}/{Local("gen1")}/{Local("gen2")}, {Local("threads")} threads");

        object? spinBefore = SpinCount();
        if (!evaluate) { Console.WriteLine($"  the spinning thread's count: {spinBefore}; no evals"); continue; }
        var evals = new List<string>();
        foreach (int gen in new[] { 0, 1, 2 })
        {
            var e = Stopwatch.StartNew();
            EvalStatus status = session.TryEvalStaticCallInt("System.Private.CoreLib", "System.GC", "CollectionCount", gen, TimeSpan.FromSeconds(5), out ArgumentValue value);
            evals.Add($"gen{gen} {status} {value.RawValue} in {e.ElapsedMilliseconds} ms");
            if (status == EvalStatus.Completed && Local($"gen{gen}") != Convert.ToString(value.RawValue, CultureInfo.InvariantCulture)) failures++;
        }
        var t = Stopwatch.StartNew();
        EvalStatus totalStatus = session.TryEvalStaticCallInt("System.Private.CoreLib", "System.GC", "GetTotalMemory", 0, TimeSpan.FromSeconds(5), out ArgumentValue totalValue);
        evals.Add($"GetTotalMemory(false) {totalStatus} {totalValue.RawValue} in {t.ElapsedMilliseconds} ms");
        object? spinAfter = SpinCount();
        Console.WriteLine($"  func-eval:             {string.Join("; ", evals)}");
        Console.WriteLine($"  the spinning thread's count: {spinBefore} before the evals, {spinAfter} after");
    }

    // A Pause stop names no thread.
    Volatile.Write(ref stepAt, clock.ElapsedMilliseconds); step = "pause";
    session.ClearBreakpoints();
    session.Resume();
    Thread.Sleep(200);
    session.Pause();
    StopInfo? paused = session.WaitForStop(TimeSpan.FromSeconds(15));
    Console.WriteLine($"pause: {paused?.Reason.ToString() ?? "none within 15 s"}");
    if (paused is { Reason: StopReason.Pause })
    {
        try
        {
            using Process p = Process.GetProcessById(session.ProcessId);
            Console.WriteLine($"  Process, from outside: working set {p.WorkingSet64 / 1048576.0:F1} MB, private {p.PrivateMemorySize64 / 1048576.0:F1} MB, {p.Threads.Count} threads");
        }
        catch (Exception e) { Console.WriteLine($"  Process failed: {e.GetType().Name}: {e.Message}"); failures++; }
        try
        {
            EvalStatus status = session.TryEvalStaticCallInt("System.Private.CoreLib", "System.GC", "CollectionCount", 0, TimeSpan.FromSeconds(5), out ArgumentValue value);
            Console.WriteLine($"  func-eval at the Pause stop: {status} {value.RawValue}");
        }
        catch (Exception e) { Console.WriteLine($"  func-eval at the Pause stop threw {e.GetType().Name}: {e.Message}"); }
    }
    else failures++;
}
finally
{
    Volatile.Write(ref stepAt, clock.ElapsedMilliseconds); step = "dispose";
    session.Dispose();
}
Console.WriteLine(failures == 0 ? "RESULT(0): every read completed, and every completed count matched the target's own" : $"RESULT(1): {failures} failures");
return failures == 0 ? 0 : 1;

sealed class PrintingSink(Stopwatch clock) : IDebugEventSink
{
    // Each callback's name, with its time, when the PROBE_128_EVENTS environment variable is set.
    private readonly bool _print = Environment.GetEnvironmentVariable("PROBE_128_EVENTS") is not null;
    public void OnEvent(string name) { if (_print) Console.WriteLine($"  event at {clock.ElapsedMilliseconds} ms: {name}"); }
    public void OnAnomaly(EngineAnomaly anomaly) =>
        Console.WriteLine($"  anomaly at {clock.ElapsedMilliseconds} ms: {anomaly.Kind} {anomaly.Operation}: {anomaly.Observed}");
}
