#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 127 — where does a step over, into and out land, now that a step over or into runs over its statement's IL
// range (StepRange) instead of one IL instruction (Step)?
//
// Why: the step tools promise a source line, and until 2026-12-15 a step was one IL instruction: a step over
// `Total += contribution;` stayed on its line. The engine now asks the PDB for the IL range of the current statement
// (from its sequence point to the next) and steps until the thread leaves it. What it does at a statement's edges is
// not known: a statement whose method returns, a call into code with no PDB, hidden sequence points, a loop's header.
//
// What: the Snapshot target, a breakpoint at SNAPSHOT_HERE (Worker.Compute), then a fixed sequence of steps, each
// printed with the stop's reason, its top two frames and its time: over to the end of Compute and back into Main's
// loop, into Scan (whose call first calls the framework's AsSpan, which has no PDB here), over and out of it, round the
// loop's header, into the next call and out again. Anomalies the engine raises are printed as they come.
//
// Hypothesis: each step over lands on the next statement's line in the same method, or in the caller after the
// method's last one; a step into Compute lands on its first statement; a step out lands in the caller. Unknown, and
// printed as observed: where a step into a call to code without a PDB lands, and where the loop header's steps land.
// Falsified by a step that stays on its line in a method with a PDB, or one that does not stop within 10 s.
//
// Arguments: <snapshot target dll> <its Program.cs>. Run from poc/drhook-engine.

using System.Diagnostics;
using System.Runtime.InteropServices;
using SkyOmega.DrHook.Engine;

string dll = Path.GetFullPath(args[0]);
string source = Path.GetFullPath(args[1]);
int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(
    Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, .NET {Environment.Version}");
Console.WriteLine($"target: {dll}; breakpoint at {Path.GetFileName(source)}:{marker}");

var clock = Stopwatch.StartNew();
DebugSession session = DebugSession.Launch(dotnetHost, new[] { "exec", dll }, Path.GetDirectoryName(dll), new PrintingSink(clock),
    entryModule: "DrHookSnapshotTarget");
int failures = 0;
try
{
    StopInfo? hold = session.WaitForStop(TimeSpan.FromSeconds(15));
    Console.WriteLine($"hold: {hold?.Reason.ToString() ?? "none within 15 s"}");
    session.SetBreakpointAtLine(source, marker);
    session.Resume();
    StopInfo? first = session.WaitForStop(TimeSpan.FromSeconds(15));
    Console.WriteLine($"first: {first?.Reason.ToString() ?? "none"} at {Where()}");
    session.ClearBreakpoints();

    string[] plan =
    [
        "over", "over", "over", "over",      // 89 -> 90 -> 91 -> 92 -> back in Main
        "over",                              // to Scan's line
        "into",                              // AsSpan first (no PDB), or Scan
        "over", "over", "over", "over",      // through what the step into reached, back to Main
        "over", "over", "over", "over",      // Sleep, the loop's end, its header
        "over", "over",                      // on through the loop's body
        "into",                              // the first statement of the next call with a PDB
        "out",                               // back to Main
    ];
    foreach (string step in plan)
    {
        long at = clock.ElapsedMilliseconds;
        switch (step)
        {
            case "over": session.StepOver(); break;
            case "into": session.StepInto(); break;
            case "out": session.StepOut(); break;
        }
        StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(10));
        long ms = clock.ElapsedMilliseconds - at;
        if (stop is null) { Console.WriteLine($"{step,-5} no stop within 10 s"); failures++; break; }
        Console.WriteLine($"{step,-5} {stop.Reason,-10} {ms,5} ms  {Where()}");
        if (stop.EndsSession) { failures++; break; }
    }
}
catch (Exception e)
{
    Console.WriteLine($"failed: {e.GetType().Name}: {e.Message}");
    failures++;
}
finally
{
    session.Dispose();
}
Console.WriteLine(failures == 0 ? "RESULT(0): every step stopped; compare the lines with the hypothesis" : $"RESULT(1): {failures} step(s) did not stop as a step");
return failures == 0 ? 0 : 1;

string Where() => string.Join("  <  ", session.GetStackFrames().Take(2));

sealed class PrintingSink(Stopwatch clock) : IDebugEventSink
{
    public void OnEvent(string name) { }
    public void OnAnomaly(EngineAnomaly anomaly) =>
        Console.WriteLine($"  anomaly at {clock.ElapsedMilliseconds} ms: {anomaly.Kind} {anomaly.Operation}: {anomaly.Observed}");
}
