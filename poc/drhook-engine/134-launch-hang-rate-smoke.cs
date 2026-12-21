#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 134 — does the monitor make a launch that never reaches its first stop (finding 125) more frequent?
//
// Why: finding 125. About once in 1,700 launches on omega-ubuntu the target's runtime loses a message while its debugger
// transport is opening, and the launch never gives a stop. ADR-019's monitor holds the runtime in dbgshim's startup callback
// and opens an EventPipe session there, which changes the timing of just that moment. On 2026-12-21, the day it was built,
// two launches on Linux gave no stop: one in the integration suite on omega-ubuntu, one of probe 131's on the Linux x64
// runner, with a session from the environment.
//
// What: <attempts> launches of a target that ends at once (133-monitor-latency-target.cs with no beats), in turn:
// - "plain": DebugSession.Launch as before ADR-019;
// - "held": with a whileRuntimeHeld that does nothing, so the startup callback is held and released at once;
// - "monitor": with a whileRuntimeHeld that opens the engine's GcMonitor, as drhook-worker does.
// Each waits 10 s for the entry-module hold. A launch without it ends this run, after the counts so far: finding 125's
// cleanup waits for ever in ICorDebugController::Stop, and a later launch in the same process then blocks too. So a rate is
// taken over many runs, started one after another.
//
// Hypothesis: the three have the same rate, and it is about one in 1,700. Falsified by a rate of "monitor" or "held" that
// is clearly above "plain"'s.
//
// Arguments: [attempts] of each (default 500) [case] (one of the three, or "all", the default). Run from poc/drhook-engine.
// Several can run at the same time. Exit code 4: a launch gave no stop.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Engine.Monitoring;

int attempts = args.Length > 0 ? int.Parse(args[0], CultureInfo.InvariantCulture) : 500;
string? only = args.Length > 1 && args[1] != "all" ? args[1] : null;
string source = Path.GetFullPath("133-monitor-latency-target.cs");
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(
    Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
string? dll = Environment.GetEnvironmentVariable("PROBE134_TARGET"); // built once by the caller when several run together
if (dll is null)
{
    var build = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (string a in new[] { "build", source, "-c", "Debug", "-v:m" }) build.ArgumentList.Add(a);
    using Process b = Process.Start(build)!;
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
Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, .NET {Environment.Version}, {Environment.ProcessorCount} cores; {attempts} attempts a case; target {dll}");

string[] cases = only is null ? ["plain", "held", "monitor"] : [only];
var hung = cases.ToDictionary(c => c, _ => 0);
var noMonitor = 0;
var launchMs = cases.ToDictionary(c => c, _ => new List<double>());
int made = 0;
bool stopped = false;
for (int n = 1; n <= attempts && !stopped; n++)
{
    foreach (string c in cases)
    {
        GcMonitor? monitor = null;
        Action<int>? whileHeld = c switch
        {
            "held" => _ => { },
            "monitor" => pid => monitor = GcMonitor.TryOpen(pid, TimeSpan.FromSeconds(5), out string? _),
            _ => null,
        };
        var clock = Stopwatch.StartNew();
        DebugSession session = DebugSession.Launch(dotnetHost, ["exec", dll, "0", "no"], Path.GetDirectoryName(dll), new QuietSink(),
            entryModule: "133-monitor-latency-target", whileRuntimeHeld: whileHeld);
        StopInfo? hold = session.WaitForStop(TimeSpan.FromSeconds(10));
        if (hold is null)
        {
            hung[c]++;
            Console.WriteLine($"{DateTime.Now:HH:mm:ss} {c}, attempt {n}: no stop within 10 s (pid {session.ProcessId})");
            Console.Out.Flush();
            try { using Process target = Process.GetProcessById(session.ProcessId); target.Kill(); } catch (ArgumentException) { /* gone */ }
            stopped = true;
            GC.KeepAlive(session); // never disposed
            break;
        }
        launchMs[c].Add(clock.Elapsed.TotalMilliseconds);
        if (c == "monitor" && monitor is null) noMonitor++;
        session.Resume();
        session.WaitForStop(TimeSpan.FromSeconds(10));
        session.Dispose();
        monitor?.Dispose();
    }
    if (!stopped) made = n;
    if (n % 50 == 0) { Console.WriteLine($"round {n}"); Console.Out.Flush(); }
}
foreach (string c in cases)
{
    launchMs[c].Sort();
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"{c}: {hung[c]} of {launchMs[c].Count + hung[c]} launches gave no stop; to the hold, median {(launchMs[c].Count > 0 ? launchMs[c][launchMs[c].Count / 2] : 0):F0} ms{(c == "monitor" ? $"; {noMonitor} without a monitor" : "")}"));
}
Console.WriteLine(stopped ? $"RESULT(4): a launch gave no stop, after {made} full rounds" : "RESULT(0): every attempt made");
Console.Out.Flush();
Environment.Exit(stopped ? 4 : 0); // a hung session's threads do not end
return 0;

sealed class QuietSink : IDebugEventSink
{
    public void OnEvent(string name) { }
    public void OnAnomaly(EngineAnomaly anomaly) { }
}
