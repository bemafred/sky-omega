#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false
#:property AssemblyName=Probe153

// Probe 153 — armed, and not taken: a step or a breakpoint that the target runs past, as often as can be.
//
// Why: on the Windows arm64 runner probe 149 lost 2 of 13,979 steps (run 51532450290) and probe 150 one breakpoint in 250
// sessions (run 51532424065), 2026-12-24. Nothing said that the arming failed, and the target ran on to its end. Those
// probes arm once in 65 ms at most, and a session costs a second.
//
// What: the target is this program itself, in a loop with no wait in it. `step` steps over from line to line. `break` sets
// a breakpoint in the loop, runs to it and removes it, over and over. When a stop does not come in 3 s, the probe pauses the
// target twice, tells where its threads are and in which round, and arms a new breakpoint: does one armed now work?
//
// `step-waits` and `break-waits` do the same in a loop that sleeps 1 ms in each round, as probe 149's target sleeps 50 ms.
//
// `step-backed` and `step-backed-waits` set breakpoints at the loop's other lines beside each step: does one catch the target
// when the step is lost? Then the stop is a Breakpoint and not a Step.
// A breakpoint that stops the target first leaves its step to come at the next stop, "where it was": 1,900 of 1,900 on omega,
// which loses no step. A breakpoint without that late step after it has caught a lost one, and the probe counts those.
//
// `break-kept` and `break-kept-waits` leave the breakpoint set, as a user does: to run on from it, .NET passes over the patched
// instruction with the same single-step flag (DebuggerPatchSkip, controller.cpp). `break` removes it first and never does that.
//
// Hypothesis: the loss is per arming, and not per session: some thousand armings in one session lose one. Refuted if a
// hundred thousand armings lose none where probe 149 loses 1 in 7,000.
//
// Measured on omega-windows, 2026-12-24: 107,760 steps and 77,693 breakpoints without the wait, 0 lost.
// On the runners the same day (run 51544467530): Windows arm64 lost 6 steps, 5 of them of 177,469 in the loop that waits, and
// 0 of 315,175 breakpoints. The other five platforms lost none of 2,716,972. The cause is finding 154.
//
// From 2026-12-25 DrHook guards a step itself on Windows arm64 (ADR-021). `step` and `step-waits` then lose none, and count the steps a
// guard ended: on a machine that loses none that is 0 in these loops, so the count is of lost steps that were caught. `step-backed` no longer
// tells one: the late end of a step that was given up is no stop any more, "where it was" does not come, and its count is not to be used.
// From 2026-12-29 the guards are out of the engine (ADR-024, decision 11): on Windows arm64 a step is made of breakpoints, and none is
// counted as ended by a guard.
//
// Arguments: <step|break|step-waits|break-waits|step-backed|step-backed-waits|break-kept|break-kept-waits> <seconds> <sessions>

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using SkyOmega.DrHook.Engine;

if (args[0] == "target-waits")
{
    for (long round = 1; round < long.MaxValue; round++)
    {
        long twice = round * 2; // WAIT_BREAK_HERE
        Thread.Sleep(1);
        GC.KeepAlive(twice);
    }
    return 0;
}
if (args[0] == "target")
{
    long sum = 0;
    for (long round = 1; round < long.MaxValue; round++)
    {
        long twice = round * 2; // BREAK_HERE
        sum += twice;
        sum ^= round;
    }
    Console.WriteLine(sum);
    return 0;
}

bool kept = args[0].StartsWith("break-kept", StringComparison.Ordinal);
bool backed = args[0].StartsWith("step-backed", StringComparison.Ordinal);
var backedStops = new SortedDictionary<string, int>();
bool waits = args[0].EndsWith("-waits", StringComparison.Ordinal);
string mode = args[0].Split('-')[0], source = SourcePath(), marker = waits ? "; // WAIT_BREAK_HERE" : "; // BREAK_HERE";
int seconds = int.Parse(args[1], CultureInfo.InvariantCulture), sessions = int.Parse(args[2], CultureInfo.InvariantCulture);
int line = Array.FindIndex(File.ReadAllLines(source), l => l.Contains(marker, StringComparison.Ordinal) && !l.Contains("marker", StringComparison.Ordinal)) + 1;
Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, the debugger on .NET {Environment.Version}, {Environment.ProcessorCount} cores; {args[0]}, {sessions} sessions of {seconds} s, line {line}");
string dotnet = Path.Combine(Environment.GetEnvironmentVariable("DOTNET_ROOT") ?? Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..")), OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");

long armed = 0; int lost = 0;
for (int s = 1; s <= sessions; s++)
{
    var anomalies = new BoundedAnomalySink(BoundedAnomalySink.SessionCapacity);
    DebugSession session = DebugSession.Launch(dotnet, [Path.Combine(AppContext.BaseDirectory, "Probe153.dll"), waits ? "target-waits" : "target"], workingDirectory: null, sink: anomalies, entryModule: "Probe153");
    try
    {
        if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.EntryModuleLoaded) { Console.WriteLine($"session {s}: NO START"); return 2; }
        int breakpoint = session.SetBreakpointAtLine(source, line);
        session.Resume();
        if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.Breakpoint) { Console.WriteLine($"session {s}: NO FIRST BREAKPOINT"); lost++; continue; }
        session.RemoveBreakpoint(breakpoint);
        int loopThread = session.GetThreads().Threads.First(t => t.Frames.Any(f => f.Line == line)).Id;

        var clock = Stopwatch.StartNew();
        long here = 0;
        string last = "start";
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            long before = Round(session);
            string from = session.GetStackFrameLocations()[0].Display;
            if (backed)
                foreach (int other in new[] { line - 2, line, line + 1, line + 2 })
                    if (other != session.GetStackFrameLocations()[0].Line) session.SetBreakpointAtLine(source, other);
            if (mode == "step") session.StepOver();
            else { if (!kept || here == 0) breakpoint = session.SetBreakpointAtLine(source, line); session.Resume(); }
            armed++; here++;
            StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(3));
            if (backed && stop?.Reason is StopReason.Step or StopReason.Breakpoint)
            {
                string seen = $"{stop.Reason} {(session.GetStackFrameLocations()[0].Display == from ? "where it was" : "at another place")}";
                string pair = $"[{last} -> {seen}]";
                backedStops[pair] = backedStops.GetValueOrDefault(pair) + 1;
                last = seen;
                session.ClearBreakpoints();
                continue;
            }
            if (stop?.Reason == (mode == "step" ? StopReason.Step : StopReason.Breakpoint))
            {
                if (mode == "break" && !kept) session.RemoveBreakpoint(breakpoint);
                continue;
            }

            lost++;
            Console.WriteLine($"session {s}, arming {here} at round {before} from {from}: LOST, {stop?.Reason.ToString() ?? "nothing in 3 s"}");
            foreach (EngineAnomaly a in anomalies.Drain().Anomalies) Console.WriteLine($"    anomaly {a.Kind} at {a.Operation}: {a.Observed}");
            if (stop is not null) break;
            // Where the loop's thread is, twice with 1 s between: a thread that ran past the stop is in another round, a held one is not.
            for (int look = 1; look <= 2; look++)
            {
                session.Pause();
                StopInfo? paused = session.WaitForStop(TimeSpan.FromSeconds(10));
                Console.WriteLine($"    look {look}: {paused?.Reason.ToString() ?? "no answer to the pause in 10 s"}");
                if (paused?.Reason != StopReason.Pause) break;
                foreach (StoppedThread t in session.GetThreads().Threads)
                    Console.WriteLine($"      thread {t.Id}{(t.Id == loopThread ? $", the loop's, round {string.Join("", session.GetLocals(thread: t.Id, frame: t.Frames.ToList().FindIndex(f => f.Display.Contains("<Main>$", StringComparison.Ordinal))).Where(l => l.Name == "round").Select(l => $"{l.RawValue} "))}" : "")}: {string.Join(" < ", t.Frames.Take(4).Select(f => f.Display))}");
                if (look == 2) { session.ClearBreakpoints(); session.SetBreakpointAtLine(source, line); }
                session.Resume();
                Console.WriteLine($"    {(look == 2 ? "a breakpoint armed now" : "let go for 1 s")}: {session.WaitForStop(TimeSpan.FromSeconds(look == 2 ? 3 : 1))?.Reason.ToString() ?? "nothing"}");
            }
            break;
        }
    }
    finally { session.Abandon(); session.Dispose(); }
}
if (backed) Console.WriteLine($"CAUGHT by a breakpoint, the step itself never came: {backedStops.Where(b => b.Key.StartsWith("[Breakpoint", StringComparison.Ordinal) && !b.Key.EndsWith("-> Step where it was]", StringComparison.Ordinal)).Sum(b => b.Value)} of {backedStops.Where(b => b.Key.StartsWith("[Breakpoint", StringComparison.Ordinal)).Sum(b => b.Value)}");
if (backed) Console.WriteLine($"the stops of {args[0]}: {string.Join(", ", backedStops.Select(b => $"{b.Value} {b.Key}"))}");
Console.WriteLine($"RESULT {args[0]}: {armed} armed, {lost} lost, in {sessions} sessions");
return lost == 0 ? 0 : 1;

// Both loops of the target have a `round`; the one of the loop that does not run is 0.
static long Round(DebugSession session) => session.GetLocals().Where(l => l.Name == "round").Select(l => Convert.ToInt64(l.RawValue, CultureInfo.InvariantCulture)).DefaultIfEmpty(-1).Max();
static string SourcePath([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
