#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 171 — does a breakpoint whose condition runs the program's code see each hit, when several threads come to it?
//
// Why: probe 170 showed a step ending elsewhere while another thread's condition was evaluated. DrHook lets every thread run during an evaluation (ADR-020), and passes over what
// stops meanwhile. .NET expects a debugger to run an evaluation alone, and tells it when the code needs another thread (Debugger.NotifyOfCrossThreadDependency).
//
// What: 8 threads come to one line 25 times each, or 10. The condition is true once for each thread. It reads two locals; or runs a getter; or one that waits for a task; or one that takes a
// lock the other threads hold now and then; or one that collects garbage; or one that waits for the finalizers.
// Hypothesis: a condition that runs no code sees all 200 hits and stops 8 times; one that does misses hits, and so stops. Falsified when it sees them all.
//
// Run from poc/drhook-engine; one case alone: with its name.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using SkyOmega.DrHook.Engine;

const int Threads = 8;
string source = Path.GetFullPath("171-hits-target.cs");
int line = Array.FindIndex(File.ReadAllLines(source), l => l.EndsWith("// here", StringComparison.Ordinal)) + 1;
(string Name, string Condition, int Laps, string Goes)[] cases =
[
    ("runs no code", "lap == 7", 25, "alone"),
    ("runs a getter", "work.Number >= 0 && lap == 7", 25, "alone"),
    ("waits for a task", "work.FromATask == 1 && lap == 7", 25, "alone"),
    ("takes a lock", "work.UnderALock == 1 && lap == 7", 25, "in-turn"),
    ("collects", "work.Collected == 1 && lap == 7", 25, "alone"),
    ("needs the pool", "work.FromThePool == 1 && lap == 7", 10, "gives-back"), // the threads are the pool's, for four processors
    ("needs a full pool", "work.FromThePool == 1 && lap == 7", 10, "keeps"),
    ("runs finalizers", "work.Finalized == 1 && lap == 7", 10, "alone"), // .NET does not tell of this wait: 0.2 s for each hit
];
if (args.Length < 3)
{
    using Process build = Process.Start(new ProcessStartInfo("dotnet", ["build", source, "-c", "Debug", "-v:m"]) { RedirectStandardOutput = true, UseShellExecute = false })!;
    string output = build.StandardOutput.ReadToEnd();
    build.WaitForExit();
    Match built = Regex.Match(output, @"-> (.+\.dll)\s*$", RegexOptions.Multiline);
    if (!built.Success) { Console.WriteLine($"the target did not build:\n{output}"); return 2; }
    string dll = built.Groups[1].Value;
    int worst = 0;
    foreach (string runtime in (string[])["Minor", "LatestMajor"])
    {
        var answers = new string[cases.Length];
        var codes = new int[cases.Length];
        Parallel.For(0, cases.Length, i =>
        {
            answers[i] = "";
            if (args.Length == 1 && cases[i].Name != args[0]) return;
            using Process run = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, [dll, runtime, i.ToString()]) { RedirectStandardOutput = true, UseShellExecute = false })!;
            answers[i] = run.StandardOutput.ReadToEnd();
            run.WaitForExit();
            codes[i] = run.ExitCode;
        });
        Console.Write(string.Concat(answers));
        worst = Math.Max(worst, codes.Max());
    }
    Console.WriteLine($"RESULT({worst}): {(worst == 0 ? "each condition saw each hit" : "hits were missed")}");
    return worst;
}

(string target, string rollForward) = (args[0], args[1]);
(string name, string condition, int laps, string goes) = cases[int.Parse(args[2])];
new Thread(() => { Thread.Sleep(TimeSpan.FromMinutes(1)); Console.WriteLine($"  RESULT(3): {rollForward} {name} not done in time"); Console.Out.Flush(); Environment.Exit(3); }) { IsBackground = true }.Start();
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(
    Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
var quiet = new Quiet();
using DebugSession session = DebugSession.Launch(dotnetHost, ["exec", target, Threads.ToString(), laps.ToString(), goes], Path.GetDirectoryName(target), quiet, entryModule: "171-hits-target",
    env: new Dictionary<string, string> { ["DOTNET_ROLL_FORWARD"] = rollForward, ["DOTNET_PROCESSOR_COUNT"] = goes is "keeps" or "gives-back" ? "4" : "" });
if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.EntryModuleLoaded) { Console.WriteLine($"RESULT(2): {name}, no first stop"); return 2; }
string version = Regex.Match(session.EnumerateModules().First(m => m.Contains("System.Private.CoreLib", StringComparison.Ordinal)), @"\d+\.\d+\.\d+").Value;
int breakpoint = session.SetBreakpointAtLine(source, line, session.Compile(new BreakpointPolicySpec(Condition: condition)));
var stopped = new List<string>();
var times = new List<double>();
var othersRan = new List<string>();
var faults = new List<string>();
int passedOver = 0;
long began = Stopwatch.GetTimestamp();
while (true)
{
    session.Resume();
    StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(30));
    times.Add(Stopwatch.GetElapsedTime(began).TotalMilliseconds);
    foreach (string told in session.TakePassedOverStops())
        if (told.StartsWith("breakpoint", StringComparison.Ordinal)) passedOver += Regex.Match(told, @"(\d+) times") is { Success: true } often ? int.Parse(often.Groups[1].Value) : 1;
    othersRan.AddRange(session.TakeOthersRan());
    if (stop is null) { faults.Add("nothing for 30 s"); break; }
    if (stop.EndsSession) break;
    if (stop.Reason == StopReason.Breakpoint) stopped.Add(session.GetArguments().First(a => a.Name == "which").RawValue!.ToString()!);
    else faults.Add($"{stop.Reason} {stop.Detail}");
    if (faults.Count > 3) break;
}
double took = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
if (Environment.GetEnvironmentVariable("PROBE_171_TIMES") == "1") Console.WriteLine($"  {name}: {string.Join(' ', times.Select(t => $"{t:F0}"))}");
int judged = session.GetBreakpointHits(breakpoint);
string said = string.Concat(quiet.Output).Trim();
bool right = stopped.Count == Threads && stopped.Distinct().Count() == Threads && judged == Threads * laps && faults.Count == 0 && quiet.Anomalies.IsEmpty;
Console.WriteLine($"  .NET {version,-7} {(right ? "right" : "WRONG")}  {name,-17} {judged,3} of {Threads * laps} hits judged, {passedOver,3} told as passed over, stopped for {stopped.Count} of {Threads} threads, {took:F0} ms, the program: {said}"
    + (faults.Count > 0 ? $"; {string.Join("; ", faults)}" : "") + (quiet.Anomalies.IsEmpty ? "" : $"; anomalies: {string.Join("; ", quiet.Anomalies.Distinct())}"));
// Why the other threads ran for an evaluation, as the session told it, each telling with how many times: where the evaluated code stood says what it waited for.
foreach (var told in othersRan.GroupBy(t => Regex.Replace(t, @", \d+ times$", "")).OrderByDescending(g => g.Count()))
    Console.WriteLine($"      the others ran, told {told.Sum(t => Regex.Match(t, @", (\d+) times$") is { Success: true } often ? int.Parse(often.Groups[1].Value) : 1)} times: {told.Key}");
return right ? 0 : 1;

sealed class Quiet : IDebugEventSink
{
    public readonly System.Collections.Concurrent.ConcurrentQueue<string> Anomalies = new();
    public readonly System.Collections.Concurrent.ConcurrentQueue<string> Output = new();
    public void OnEvent(string name) { }
    public void OnConsoleOutput(ConsoleOutputRecord record) => Output.Enqueue(record.Text);
    public void OnAnomaly(EngineAnomaly anomaly) => Anomalies.Enqueue($"{anomaly.Kind} {anomaly.Operation} {anomaly.Observed}");
}
