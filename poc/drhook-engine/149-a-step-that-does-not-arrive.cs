#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 149 — a step that does not arrive: LineSteppingTest.AStepOver_PassesOverTheLoopsHiddenCode on the Windows arm64
// runner, 2026-12-23 (CI run 51412036472).
//
// Why: a step over toward the loop's `for` had no StepComplete in 10 s, though launch, breakpoint and Dispose together took
// 0.2 s. The debugger ran on .NET 11 and the target on .NET 10, which is new since 4a025f7e and what a user with .NET 11
// gets. The test does not print the engine's anomalies, so its log cannot say whether the step was armed.
//
// What: the test's own walk (the same target, the same breakpoint, steps over from the Sleep), for more steps in each of
// many sessions. Every step must arrive within 10 s at the statement the source has next. When one does not, the probe
// prints the anomalies, waits 60 s more for a late one, and then pauses the target and prints where its threads are.
//
// Hypothesis: a step that is armed arrives. Falsified by a step that does not come, with no anomaly from the arming.
// If an anomaly is there, the arming failed and the target ran free, which is a different fault.
//
// The .NET versions follow DOTNET_ROLL_FORWARD: unset, the probe runs on the newest .NET installed and the target on
// .NET 10; `Minor` puts both on .NET 10; `LatestMajor` puts both on the newest.
//
// Arguments: <dotnet> <DrHookSnapshotTarget.dll> <its Program.cs> <sessions> <steps in each>

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using SkyOmega.DrHook.Engine;

string dotnet = args[0], targetDll = Path.GetFullPath(args[1]), source = Path.GetFullPath(args[2]);
int sessions = int.Parse(args[3], CultureInfo.InvariantCulture), stepsEach = int.Parse(args[4], CultureInfo.InvariantCulture);

string[] lines = File.ReadAllLines(source);
int loop = Array.FindIndex(lines, l => l.Contains("for (int beat = 1; beat <= 600; beat++)", StringComparison.Ordinal)) + 1;
int sleep = Array.FindIndex(lines, l => l.Contains("Thread.Sleep(50);", StringComparison.Ordinal)) + 1;
if (loop == 0 || sleep != loop + 4) { Console.WriteLine($"{source} is not the loop this probe knows"); return 2; }
// From the Sleep: the closing brace, beat++, beat <= 600, the opening brace, Compute, Scan, the Sleep again.
int[] walk = [sleep + 1, loop, loop, loop + 1, loop + 2, loop + 3, sleep];

Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, the debugger on .NET {Environment.Version}, "
    + $"DOTNET_ROLL_FORWARD '{Environment.GetEnvironmentVariable("DOTNET_ROLL_FORWARD")}', {Environment.ProcessorCount} cores");
Console.WriteLine($"{sessions} sessions of {stepsEach} steps");

long steps = 0; int lost = 0, wrong = 0; double longest = 0;
for (int s = 1; s <= sessions; s++)
{
    var anomalies = new BoundedAnomalySink(BoundedAnomalySink.SessionCapacity);
    DebugSession session = DebugSession.Launch(dotnet, [targetDll], workingDirectory: null, sink: anomalies, entryModule: "DrHookSnapshotTarget");
    try
    {
        StopReason? first = session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason;
        if (first != StopReason.EntryModuleLoaded) { Console.WriteLine($"session {s}: NO START, {first?.ToString() ?? "nothing in 30 s"}"); lost++; continue; }
        session.SetBreakpointAtLine(source, sleep);
        session.Resume();
        StopReason? hit = session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason;
        if (hit != StopReason.Breakpoint) { Console.WriteLine($"session {s}: NO BREAKPOINT, {hit?.ToString() ?? "nothing in 30 s"}"); lost++; continue; }
        session.ClearBreakpoints();
        if (s == 1) Console.WriteLine($"the target's runtime: {session.EnumerateModules().FirstOrDefault(m => m.Contains("CoreLib", StringComparison.Ordinal))}");

        for (int i = 0; i < stepsEach; i++)
        {
            string toward = $"Program.<Main>$ @ Program.cs:{walk[i % walk.Length]}";
            long started = Stopwatch.GetTimestamp();
            session.StepOver();
            StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(10));
            double ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            steps++;
            if (stop?.Reason == StopReason.Step)
            {
                longest = Math.Max(longest, ms);
                string at = session.GetStackFrames()[0];
                if (at == toward) continue;
                wrong++;
                Console.WriteLine($"session {s}, step {i + 1}: WRONG PLACE, {at} and not {toward}");
                break;
            }

            lost++;
            Console.WriteLine($"session {s}, step {i + 1} toward {toward}: LOST, {stop?.Reason.ToString() ?? "nothing in 10 s"}; {steps} steps so far");
            foreach (EngineAnomaly a in anomalies.Drain().Anomalies)
                Console.WriteLine($"    anomaly {a.Kind} at {a.Operation}: {a.Observed}; {string.Join(", ", a.Context?.Select(c => $"{c.Key}={c.Value}") ?? [])}");
            if (stop is null)
            {
                started = Stopwatch.GetTimestamp();
                StopInfo? late = session.WaitForStop(TimeSpan.FromSeconds(60));
                Console.WriteLine($"    after {10 + Stopwatch.GetElapsedTime(started).TotalSeconds:0.0} s: {late?.Reason.ToString() ?? "still nothing"}");
                if (late is null)
                {
                    session.Pause();
                    Console.WriteLine($"    paused: {session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason.ToString() ?? "no answer in 20 s"}");
                }
                if (late?.Reason != StopReason.ProcessExited)
                    foreach (StoppedThread t in session.GetThreads().Threads) Console.WriteLine($"    thread {t.Id} {t.Name}: {string.Join(" < ", t.Frames.Take(6).Select(f => f.Display))}");
                foreach (EngineAnomaly a in anomalies.Drain().Anomalies) Console.WriteLine($"    anomaly since: {a.Kind} at {a.Operation}: {a.Observed}");
            }
            break;
        }
    }
    catch (Exception e) { lost++; Console.WriteLine($"session {s}: {e.GetType().Name}: {e.Message}"); }
    finally { session.Dispose(); }
    if (s % 50 == 0) Console.WriteLine($"{s} sessions, {steps} steps, {lost} lost, {wrong} at a wrong place, the longest {longest:0} ms");
}
Console.WriteLine($"RESULT: {sessions} sessions, {steps} steps, {lost} lost, {wrong} at a wrong place, the longest step {longest:0} ms");
return lost + wrong == 0 ? 0 : 1;
