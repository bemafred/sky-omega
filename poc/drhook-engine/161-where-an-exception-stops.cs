#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 161 — which frame is on top when an exception stops the target, on .NET 10 and on .NET 11?
//
// Why: CI 51996908013: at a first-chance stop ChainsTest read the variables of a runtime frame (System.Runtime.StackFrameIterator), on .NET 11 alone.
// Hypothesis: on .NET 11 frames of the runtime's own exception handling (System.Runtime.EH) stand above the throwing method at every kind of
// exception stop, and below a filter that runs; on .NET 10 none are seen. Falsified by any stop where the two agree, or by other frames.
// A step over from the stop, and a condition that names a local, are tried as well.
//
// Run from poc/drhook-engine, once as it is and once with DOTNET_ROLL_FORWARD=LatestMajor.

using System.Diagnostics;
using System.Runtime.InteropServices;
using SkyOmega.DrHook.Engine;

string source = Path.GetFullPath("161-thrower-target.cs");
string dotnet = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
new Thread(() => { Thread.Sleep(100_000); Console.WriteLine("RESULT(3): not done in time"); Console.Out.Flush(); Environment.Exit(3); }) { IsBackground = true }.Start();
string? dll = null;
using (Process b = Process.Start(new ProcessStartInfo("dotnet", ["build", source, "-v:m"]) { RedirectStandardOutput = true, UseShellExecute = false })!)
{
    foreach (string line in b.StandardOutput.ReadToEnd().Split('\n'))
        if (line.IndexOf("-> ", StringComparison.Ordinal) is >= 0 and int arrow && line.TrimEnd().EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) dll = line[(arrow + 3)..].Trim();
    if (dll is null) { Console.WriteLine("the target did not build"); return 2; }
}
Console.WriteLine($"{RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, roll forward: {Environment.GetEnvironmentVariable("DOTNET_ROLL_FORWARD") ?? "as built"}");
string[] lines = File.ReadAllLines(source);

foreach (string from in new[] { "FirstChance", "CatchHandlerFound", "Unhandled", "filter" })
foreach (Way way in from == "Unhandled" ? new[] { Way.StepOver } : [Way.StepOver, Way.StepInto, Way.StepOut])
{
    DebugSession session = DebugSession.Launch(dotnet, ["exec", dll], null, new BoundedAnomalySink(256), entryModule: "161-thrower-target");
    int pid = session.ProcessId;
    try
    {
        session.WaitForStop(TimeSpan.FromSeconds(20));
        if (from == "filter") session.SetBreakpointAtLine(source, Array.FindIndex(lines, l => l.EndsWith("// FILTER", StringComparison.Ordinal)) + 1);
        else session.ArmExceptionFilter(from == "Unhandled" ? "System.DivideByZeroException" : "System.InvalidOperationException", Enum.Parse<ExceptionStopKind>(from));
        session.Resume();
        StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(20));
        Console.WriteLine($"== {from}: {stop?.Reason} {stop?.ExceptionKind}");
        if (stop is null || stop.Reason == StopReason.ProcessExited) continue;
        if (way == Way.StepOver) foreach (FrameLocation f in session.GetStackFrameLocations()) Console.WriteLine($"     {f.Display}");
        Console.WriteLine($"   arguments: {string.Join(", ", session.GetArguments().Select(a => $"{a.Name}={a.RawValue}"))}; locals: {string.Join(", ", session.GetLocals().Select(l => $"{l.Name}={l.RawValue}"))}");
        if (way == Way.StepOver) session.StepOver(); else if (way == Way.StepInto) session.StepInto(); else session.StepOut();
        StopInfo? next = session.WaitForStop(TimeSpan.FromSeconds(10));
        Console.WriteLine($"   {way}: {next?.Reason}{(next is { Reason: StopReason.Step } ? " at " + session.GetStackFrameLocations()[0].Display : "")}");
    }
    finally
    {
        try { using Process target = Process.GetProcessById(pid); target.Kill(); target.WaitForExit(10_000); } catch (ArgumentException) { /* gone */ }
        session.Dispose();
    }
}
return 0;
enum Way { StepOver, StepInto, StepOut }
