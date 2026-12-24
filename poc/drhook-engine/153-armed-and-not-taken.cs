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
// target, tells how many rounds it has run since, and lets it run for 3 s more with a new breakpoint: does one armed now work?
//
// `step-waits` and `break-waits` do the same in a loop that sleeps 1 ms in each round, as probe 149's target sleeps 50 ms.
//
// Hypothesis: the loss is per arming, and not per session: some thousand armings in one session lose one. Refuted if a
// hundred thousand armings lose none where probe 149 loses 1 in 7,000.
//
// Measured on omega-windows, 2026-12-24: 107,760 steps and 77,693 breakpoints without the wait, 0 lost.
//
// Arguments: <step|break|step-waits|break-waits> <seconds> <sessions>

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

        var clock = Stopwatch.StartNew();
        long here = 0;
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            long before = Round(session);
            if (mode == "step") session.StepOver();
            else { breakpoint = session.SetBreakpointAtLine(source, line); session.Resume(); }
            armed++; here++;
            StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(3));
            if (stop?.Reason == (mode == "step" ? StopReason.Step : StopReason.Breakpoint))
            {
                if (mode == "break") session.RemoveBreakpoint(breakpoint);
                continue;
            }

            lost++;
            Console.WriteLine($"session {s}, arming {here} at round {before}: LOST, {stop?.Reason.ToString() ?? "nothing in 3 s"}");
            foreach (EngineAnomaly a in anomalies.Drain().Anomalies) Console.WriteLine($"    anomaly {a.Kind} at {a.Operation}: {a.Observed}");
            if (stop is not null) break;
            session.Pause();
            Console.WriteLine($"    paused: {session.WaitForStop(TimeSpan.FromSeconds(10))?.Reason.ToString() ?? "no answer"}, at round {Round(session)}, {string.Join(" < ", session.GetStackFrames().Take(3))}; breakpoints {string.Join("; ", session.ListBreakpoints())}");
            session.Resume();
            Console.WriteLine($"    3 s more, with nothing armed anew: {session.WaitForStop(TimeSpan.FromSeconds(3))?.Reason.ToString() ?? "nothing"}");
            session.Pause();
            session.WaitForStop(TimeSpan.FromSeconds(10));
            session.ClearBreakpoints();
            session.SetBreakpointAtLine(source, line);
            session.Resume();
            Console.WriteLine($"    a breakpoint armed now: {session.WaitForStop(TimeSpan.FromSeconds(3))?.Reason.ToString() ?? "nothing"}");
            break;
        }
    }
    finally { session.Abandon(); session.Dispose(); }
}
Console.WriteLine($"RESULT {args[0]}: {armed} armed, {lost} lost, in {sessions} sessions");
return lost == 0 ? 0 : 1;

static long Round(DebugSession session) => session.GetLocals().Where(l => l.Name == "round").Select(l => Convert.ToInt64(l.RawValue, CultureInfo.InvariantCulture)).FirstOrDefault(-1);
static string SourcePath([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
