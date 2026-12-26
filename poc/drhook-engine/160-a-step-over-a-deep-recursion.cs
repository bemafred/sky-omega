#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 160 — does a step over a deep recursion get lost on Windows arm64, once its guards are taken away?
//
// Why: CI 51982809389, Windows arm64: AStepOverADeepRecursion_PassesTheDeeperHits_AndEndsInItsOwnFrame had no stop within 60 s. ADR-021 rule 8:
// after 1,000 hits that are not the step's own its guards go, "a step lost after that is not caught", and the number was never measured on a
// machine that loses steps. The log does not tell a lost step from a slow one.
//
// What: the outermost of 400 calls is stepped over, with the session's own guards, again and again. A step with no stop within 20 s is
// looked at from outside: the target writes the turn it is in to a file, and one that reached a later turn ran past the step's end. Then it is
// paused. The first version asked by a breakpoint after a pause, and on the runner (51996906750) the pause had no answer in 20 s either.
// Hypothesis: on GitHub's Windows arm64 runner some steps are lost so, and on omega and omega-windows none.
// Falsified by: no step without a stop in some hundreds on the runner; or one whose target is still in the turn it was stepped in (slow).
//
// Arguments: [seconds] (default 45). Run from poc/drhook-engine.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using SkyOmega.DrHook.Engine;

int seconds = args.Length > 0 ? int.Parse(args[0], CultureInfo.InvariantCulture) : 45;
string source = Path.GetFullPath("160-deep-recursion-target.cs");
if (!File.Exists(source)) { Console.WriteLine($"no target at {source}: run from poc/drhook-engine"); return 2; }
string[] lines = File.ReadAllLines(source);
int turnLine = Array.FindIndex(lines, l => l.EndsWith("// TURN", StringComparison.Ordinal)) + 1, callLine = Array.FindIndex(lines, l => l.EndsWith("// CALL", StringComparison.Ordinal)) + 1,
    returnLine = Array.FindIndex(lines, l => l.EndsWith("// RETURN", StringComparison.Ordinal)) + 1;
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(
    Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, .NET {Environment.Version}, {Environment.ProcessorCount} cores");
new Thread(() => { Thread.Sleep(TimeSpan.FromSeconds(seconds + 120)); Console.WriteLine("RESULT(3): not done in time"); Console.Out.Flush(); Environment.Exit(3); }) { IsBackground = true, Name = "watchdog" }.Start();

string? dll = null;
using (Process b = Process.Start(new ProcessStartInfo("dotnet", ["build", source, "-c", "Debug", "-v:m"]) { RedirectStandardOutput = true, UseShellExecute = false })!)
{
    string output = b.StandardOutput.ReadToEnd();
    b.WaitForExit();
    foreach (string line in output.Split('\n'))
        if (line.IndexOf("-> ", StringComparison.Ordinal) is >= 0 and int arrow && line.TrimEnd().EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) dll = line[(arrow + 3)..].Trim();
    if (dll is null) { Console.WriteLine($"the target did not build:\n{output}"); return 2; }
}

int own = 0, byGuard = 0, elsewhere = 0, lost = 0, slow = 0, sessions = 0;
var took = new List<double>();
string told = Path.Combine(Path.GetTempPath(), $"probe-160-turn-{Environment.ProcessId}");
var ran = Stopwatch.StartNew();
while (ran.Elapsed.TotalSeconds < seconds)
{
    sessions++;
    var sink = new Counting();
    DebugSession session = DebugSession.Launch(dotnetHost, ["exec", dll, told], Path.GetDirectoryName(dll), sink, entryModule: "160-deep-recursion-target");
    int pid = session.ProcessId;
    try
    {
        if (session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason != StopReason.EntryModuleLoaded) { Console.WriteLine("no first stop"); continue; }
        while (ran.Elapsed.TotalSeconds < seconds)
        {
            int turn = session.SetBreakpointAtLine(source, turnLine);
            session.Resume();
            if (session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason != StopReason.Breakpoint) { Console.WriteLine("no turn"); break; }
            session.RemoveBreakpoint(turn);
            session.StepOver(); // past the line, so that `now` has this turn's number
            session.WaitForStop(TimeSpan.FromSeconds(20));
            long stepped = Convert.ToInt64(session.GetLocals().First(l => l.Name == "now").RawValue, CultureInfo.InvariantCulture);
            int call = session.SetBreakpointAtLine(source, callLine);
            session.Resume();
            if (session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason != StopReason.Breakpoint) { Console.WriteLine("no call"); break; }
            session.RemoveBreakpoint(call);
            int depth = session.GetStackFrames().Count;

            long at = Stopwatch.GetTimestamp();
            session.StepOver();
            StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(20));
            took.Add(Stopwatch.GetElapsedTime(at).TotalMilliseconds);
            if (stop is { Reason: StopReason.Step })
            {
                if (stop.StepEndedByGuard) byGuard++;
                else if (session.GetStackFrames().Count == depth && session.GetStackFrameLocations()[0].Line == returnLine) own++;
                else { elsewhere++; Console.WriteLine($"  a step ended at {session.GetStackFrames()[0]}, {session.GetStackFrames().Count - depth} frames deeper"); }
                continue;
            }
            // No stop. The target says itself which turn it is in: read twice, 2 s apart, with its processor time and the debugger's events.
            using Process target = Process.GetProcessById(pid);
            (long turnA, TimeSpan cpuA, int eventsA) = (TurnIn(told), target.TotalProcessorTime, sink.Events);
            Thread.Sleep(2_000);
            target.Refresh();
            (long turnB, TimeSpan cpuB, int eventsB) = (TurnIn(told), target.TotalProcessorTime, sink.Events);
            if (turnA > stepped) lost++; else slow++;
            Console.WriteLine($"  step {took.Count}, {ran.Elapsed.TotalSeconds:0} s: {stop?.Reason.ToString() ?? "no stop"} in 20 s. Stepped in turn {stepped}, then turn {turnA} and 2 s later {turnB}; processor {(cpuB - cpuA).TotalMilliseconds:0} ms of the 2 s; events {eventsA}, then {eventsB}, last {sink.Last}");
            at = Stopwatch.GetTimestamp();
            session.Pause();
            StopInfo? pause = session.WaitForStop(TimeSpan.FromSeconds(30));
            Console.WriteLine($"    a pause: {pause?.Reason.ToString() ?? "no stop"} after {Stopwatch.GetElapsedTime(at).TotalMilliseconds:0} ms, turn {TurnIn(told)}, events {sink.Events}, last {sink.Last}{(pause is { EndsSession: false } ? ", at " + session.GetStackFrameLocations()[0].Display + ", " + (session.GetStackFrames().Count - depth) + " frames deeper" : "")}");
            foreach (string a in sink.Anomalies) Console.WriteLine($"    anomaly: {a}");
            break;
        }
    }
    finally
    {
        try { using Process target = Process.GetProcessById(pid); if (!target.HasExited) { target.Kill(); target.WaitForExit(10_000); } }
        catch (ArgumentException) { /* gone */ }
        session.Dispose();
    }
}
took.Sort();
Console.WriteLine($"RESULT: {took.Count} steps in {sessions} sessions: {own} ended by themselves, {byGuard} at a guard, {elsewhere} elsewhere, {lost} LOST (the target ran past), {slow} slow; median {(took.Count == 0 ? 0 : took[took.Count / 2]):0} ms, longest {(took.Count == 0 ? 0 : took[^1]):0} ms");
File.Delete(told);
return 0;

static long TurnIn(string file)
{
    var eight = new byte[8];
    using FileStream read = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
    read.ReadExactly(eight);
    return BitConverter.ToInt64(eight);
}

sealed class Counting : IDebugEventSink
{
    private int _events;
    public int Events => Volatile.Read(ref _events);
    public volatile string Last = "";
    public readonly System.Collections.Concurrent.ConcurrentQueue<string> Anomalies = new();
    public void OnEvent(string name) { Interlocked.Increment(ref _events); Last = name; }
    public void OnAnomaly(EngineAnomaly anomaly) => Anomalies.Enqueue($"{anomaly.Kind} {anomaly.Operation}: {anomaly.Observed}");
}
