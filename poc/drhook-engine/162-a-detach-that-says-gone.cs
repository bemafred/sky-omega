#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 162 — does Detach say "terminated" (0x80131301) of a target that runs, and what is that target then?
//
// Why: CI 51982235328, Linux x64, target on .NET 10: a session ended inside a step, Detach said the target was gone, and it ran 500 ms later.
// Finding 102 had the same answer 4 times in November, once for a target known to have run on. In .NET's source (v10.0.16, v11.0.1) that
// answer needs the target's process handle to be signaled, and that is done only when waitpid or kill says the process has gone.
//
// The first run on GitHub (52072876273) had 0 in 14,763 sessions on Linux x64, in the first three states below. What the known cases had besides: in finding
// 102 the target started threads all the time, and the CI test had breakpoints of the debugger's still set, on a machine busy with other tests.
//
// What: sessions, each with a new target, end in five states: a step that sleeps, a running target, a target at a breakpoint, a running one with
// breakpoints set that it does not reach, a running one that starts threads. Beside them two threads of the probe use a core each. When DrHook reports
// GoneTargetAlive the probe reads at once what /proc says of the target, and afterwards how the target ended.
// Hypothesis: the answer comes on Linux x64 for a target that is alive and unharmed: it answers its exit request and ends with 0.
// Falsified by: a target that is a zombie or gone at the report (DrHook's own check would be the wrong one), or one that does not end.
//
// Every other one of those at the same time has its targets on .NET 10, the others on the newest: the debugger library is the target's own version.
//
// Arguments: [seconds] (default 45) [how many at the same time] (default 4). Run from poc/drhook-engine.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using SkyOmega.DrHook.Engine;

int seconds = args.Length > 0 ? int.Parse(args[0], CultureInfo.InvariantCulture) : 45;
int many = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 4;
string source = Path.GetFullPath("162-detach-target.cs");
if (!File.Exists(source)) { Console.WriteLine($"no target at {source}: run from poc/drhook-engine"); return 2; }
int sleepLine = Array.FindIndex(File.ReadAllLines(source), l => l.EndsWith("// SLEEP", StringComparison.Ordinal)) + 1;
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(
    Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
string? dll = args.Length > 2 ? args[2] : null;
if (dll is null)
{
    Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, .NET {Environment.Version}, {Environment.ProcessorCount} cores, DOTNET_ROLL_FORWARD={Environment.GetEnvironmentVariable("DOTNET_ROLL_FORWARD")}");
    using (Process b = Process.Start(new ProcessStartInfo("dotnet", ["build", source, "-c", "Debug", "-v:m"]) { RedirectStandardOutput = true, UseShellExecute = false })!)
    {
        string output = b.StandardOutput.ReadToEnd();
        b.WaitForExit();
        foreach (string line in output.Split('\n'))
            if (line.IndexOf("-> ", StringComparison.Ordinal) is >= 0 and int arrow && line.TrimEnd().EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) dll = line[(arrow + 3)..].Trim();
        if (dll is null) { Console.WriteLine($"the target did not build:\n{output}"); return 2; }
    }
    // Each a debugger process of its own.
    Process[] each = [.. Enumerable.Range(1, many).Select(i => Process.Start(new ProcessStartInfo(Environment.ProcessPath!, [args.Length > 0 ? args[0] : "45", "1", dll, i % 2 == 1 ? "Minor" : "LatestMajor"]) { UseShellExecute = false })!)];
    for (int i = 0; i < 2; i++) new Thread(() => { while (true) Thread.SpinWait(1_000_000); }) { IsBackground = true }.Start();
    foreach (Process one in each) one.WaitForExit();
    Console.WriteLine($"exit codes: {string.Join(" ", each.Select(e => e.ExitCode))}");
    return each.Max(e => e.ExitCode);
}
new Thread(() => { Thread.Sleep(TimeSpan.FromSeconds(seconds + 180)); Console.WriteLine("RESULT(3): not done in time"); Console.Out.Flush(); Environment.Exit(3); }) { IsBackground = true, Name = "watchdog" }.Start();

string[] states = ["in a step", "running", "at a breakpoint", "breakpoints set", "starting threads"];
int[] sessions = new int[5], gone = new int[5], unharmed = new int[5];
int[] unreached = [.. Enumerable.Range(1, File.ReadAllLines(source).Length).Where(i => File.ReadAllLines(source)[i - 1].EndsWith("// ENDS", StringComparison.Ordinal))];
string told = Path.Combine(Path.GetTempPath(), $"probe-162-{Environment.ProcessId}");
string? runtime = null;
int launchedAgain = 0, noFirst = 0;
var ran = Stopwatch.StartNew();
for (int turn = 0; ran.Elapsed.TotalSeconds < seconds; turn++)
{
    int state = turn % 5;
    var sink = new AtReport();
    DebugSession session = DebugSession.Launch(dotnetHost, ["exec", dll, told, state == 4 ? "threads" : "none"], Path.GetDirectoryName(dll), sink, entryModule: "162-detach-target", env: new Dictionary<string, string> { ["DOTNET_ROLL_FORWARD"] = args[3] });
    sink.Pid = session.ProcessId;
    try
    {
        long launched = Stopwatch.GetTimestamp();
        StopInfo? first = session.WaitForStop(TimeSpan.FromSeconds(20));
        if (first?.Reason != StopReason.EntryModuleLoaded)
        {
            // What came instead, what DrHook has reported, the target's threads as the kernel has them, and whether the stop only comes late.
            string threads = OperatingSystem.IsLinux() && Directory.Exists($"/proc/{sink.Pid}/task")
                ? string.Join(", ", Directory.GetDirectories($"/proc/{sink.Pid}/task").Select(t => File.ReadAllText(t + "/comm").Trim() + " " + File.ReadAllText(t + "/stat").Split(") ")[^1][0])) : "none read";
            StopInfo? late = first is null ? session.WaitForStop(TimeSpan.FromSeconds(40)) : null;
            noFirst++;
            Console.WriteLine($"  session {turn}, {ran.Elapsed.TotalSeconds:0} s: no first stop: {first?.ToString() ?? "nothing in 20 s"}; then {late?.Reason.ToString() ?? "nothing"} after {Stopwatch.GetElapsedTime(launched).TotalSeconds:0} s; ended: {session.TargetExitWithin(TimeSpan.Zero)?.ToString() ?? "no"}; the first launch unanswered: {session.UnansweredLaunch?.ToString() ?? "no"}; events {sink.Events}, last {sink.Last}; reports: {string.Join(" | ", sink.Reports)}; threads: {threads}");
            continue;
        }
        int sleep = session.SetBreakpointAtLine(source, sleepLine);
        session.Resume();
        if (session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason != StopReason.Breakpoint) { Console.WriteLine($"  session {turn}: no breakpoint"); continue; }
        runtime ??= session.EnumerateModules().FirstOrDefault(m => m.Contains("System.Private.CoreLib", StringComparison.Ordinal));
        session.RemoveBreakpoint(sleep);
        if (state == 0) session.StepOver();
        if (state == 3) foreach (int line in unreached) session.SetBreakpointAtLine(source, line);
        if (state is 1 or 3 or 4) session.Resume();
        Thread.Sleep(Random.Shared.Next(0, 150)); // somewhere inside the target's sleep
    }
    finally { session.Dispose(); }
    sessions[state]++;
    var end = session.TargetExitWithin(TimeSpan.FromSeconds(10));
    string last = File.Exists(told) ? File.ReadAllText(told) : "no file";
    foreach (string report in sink.Reports)
    {
        if (report.StartsWith("LaunchRepeated", StringComparison.Ordinal)) { launchedAgain++; Console.WriteLine($"  session {turn}, {ran.Elapsed.TotalSeconds:0} s: {report}"); continue; }
        Console.WriteLine($"  session {turn}, {states[state]}, {ran.Elapsed.TotalSeconds:0} s: {report}\n    the target's end: {end?.ToString() ?? "none in 10 s"}; its last word: {last}");
        if (report.StartsWith("GoneTargetAlive", StringComparison.Ordinal)) { gone[state]++; if (last == "asked") unharmed[state]++; }
    }
    if (end is null) { Console.WriteLine($"  session {turn}, {states[state]}: the target did not end in 10 s"); try { using Process p = Process.GetProcessById(sink.Pid); p.Kill(); } catch (ArgumentException) { /* gone */ } }
}
File.Delete(told);
Console.WriteLine($"RESULT on {runtime}: {string.Join("; ", Enumerable.Range(0, 5).Select(i => $"{states[i]} {sessions[i]} sessions, {gone[i]} said gone of a running target, {unharmed[i]} of those ended as asked"))}; {launchedAgain} launched again, {noFirst} with no first stop");
return 0;

// Reads the target at the report itself: the engine calls this inside Detach, before the exit request.
sealed class AtReport : IDebugEventSink
{
    public int Pid;
    public readonly System.Collections.Concurrent.ConcurrentQueue<string> Reports = new();
    public int Events;
    public volatile string Last = "";
    public void OnEvent(string name) { Interlocked.Increment(ref Events); Last = name; }
    public void OnAnomaly(EngineAnomaly anomaly)
    {
        string kernel = "";
        if (OperatingSystem.IsLinux())
            try
            {
                kernel = "; /proc: " + string.Join(", ", File.ReadLines($"/proc/{Pid}/status").Where(l => l.StartsWith("State", StringComparison.Ordinal) || l.StartsWith("PPid", StringComparison.Ordinal) || l.StartsWith("Threads", StringComparison.Ordinal)).Select(l => l.Replace("\t", " ")))
                    + $", the debugger is {Environment.ProcessId}";
            }
            catch (IOException e) { kernel = $"; /proc: {e.Message}"; }
        Reports.Enqueue($"{anomaly.Kind} {anomaly.Operation}: {anomaly.Observed}{kernel}");
    }
}
