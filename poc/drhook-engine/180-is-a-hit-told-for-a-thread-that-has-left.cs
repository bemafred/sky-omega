#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 180 — is a breakpoint's hit told for a thread that has left the breakpoint's place?
//
// Why: on omega-windows, 2026-12-29, one breakpoint stop was judged on a thread whose newest frame was not the program's (a ConditionError stop). Since 2026-12-30 the session checks
// at each hit that the thread stands in the breakpoint's method, and says where it stands if not (AnomalyKind.HitAwayFromItsBreakpoint). That check spoke twice on omega the same
// evening, in probe 170 of the prototypes for ADR-022 and ADR-023: the thread was a worker of the thread pool, idle or firing timers. Probe 170 runs a third of the machine's cores
// in sessions at once, and both virtual machines ran probes on the same host.
//
// What: develop as it is, no prototype. 30 async calls at once come to one line, each after a Task.Delay, on the pool's threads. The line has a breakpoint whose condition reads a
// local and is never true, so the session judges every hit and tells none. Many sessions at once, as in probe 170. The ways:
//   steps   the probe steps over the statements of a loop on a thread of its own all the while;
//   among   it steps over the statements of one of the 30 calls, as probe 170 did, wherever each step ends;
//   runs    it only runs the program;
//   burst   12 threads of their own come to the line at the same moment, lap after lap (a Barrier), and no step;
//   told    as runs, the breakpoint without a condition: every hit is a stop the probe sees with its thread. For a hit whose thread has left it says at which hit that thread
//           was last named while it stood at the line, which threads stood at the line, and which threads the next 20 hits name;
//   notify  as told with the 12 threads of burst, and six more threads that call Debugger.NotifyOfCrossThreadDependency. Each of the 12 passes the line the same number of
//           times, so the probe counts the hits named per thread: a hit given to the wrong thread shows as one thread too many and another too few.
//   logs    the program of notify with a logpoint at the line, whose message reads a parameter, and only runs. Expected: no stop, and one log record for each pass. At a hit
//           whose thread has left, the message cannot be rendered: the record says so, and the session says how many such records it has.
//   getter  the program of notify with a condition at the line that calls a getter and is never true, and only runs (ADR-023: the other threads stand still while the getter
//           runs, and a thread that comes to the line meanwhile keeps its stop). Expected: no stop, and as many hits judged as the program passed the line. A hit whose thread
//           has left is a stop that says so, for its condition cannot be evaluated, and it is counted with the hits: the hits are the passes, no stop is passed over, and
//           nothing else ran for the getter.
// Hypothesis: no stop but the steps' ends and the program's end is told. Falsified by a Breakpoint or ConditionError stop, or by the anomaly: each is printed with what it says.
// A session that is told such a stop goes on to the program's end, and says how many hits the session counted and how many times the program passed the line by its own count: one
// more hit than passes says the hit was an extra one, as many says it was a real pass. It also names the threads that stood in the breakpoint's method.
//
// Run from poc/drhook-engine: [runs of each way on each runtime, 24] [laps of each call, 40] [sessions at once, a third of the cores] [the ways, steps,among,runs].

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using SkyOmega.DrHook.Engine;

string source = Path.GetFullPath("180-crowd-target.cs");
string[] text = File.ReadAllLines(source);
if (args.Length < 4 || args[0] != "one")
{
    int runs = args.Length > 0 ? int.Parse(args[0]) : 24, lapsOfEach = args.Length > 1 ? int.Parse(args[1]) : 40, atOnce = args.Length > 2 ? int.Parse(args[2]) : Math.Max(2, Environment.ProcessorCount / 3);
    using Process build = Process.Start(new ProcessStartInfo("dotnet", ["build", source, "-c", "Debug", "-v:m"]) { RedirectStandardOutput = true, UseShellExecute = false })!;
    string output = build.StandardOutput.ReadToEnd();
    build.WaitForExit();
    Match built = Regex.Match(output, @"-> (.+\.dll)\s*$", RegexOptions.Multiline);
    if (!built.Success) { Console.WriteLine($"the target did not build:\n{output}"); return 2; }
    string dll = built.Groups[1].Value;
    int worst = 0;
    foreach (string runtime in (string[])["Minor", "LatestMajor"])
    {
        string[] ways = args.Length > 3 ? args[3].Split(',') : ["steps", "among", "runs"];
        (string Way, int Run)[] sessions = [.. from way in ways from run in Enumerable.Range(1, runs) select (way, run)];
        var answers = new string[sessions.Length];
        var codes = new int[sessions.Length];
        Parallel.For(0, sessions.Length, new ParallelOptions { MaxDegreeOfParallelism = atOnce }, i =>
        {
            using Process run = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["one", dll, runtime, sessions[i].Way, lapsOfEach.ToString()]) { RedirectStandardOutput = true, UseShellExecute = false })!;
            answers[i] = run.StandardOutput.ReadToEnd();
            run.WaitForExit();
            codes[i] = run.ExitCode;
        });
        foreach (string way in ways)
        {
            int[] of = [.. Enumerable.Range(0, sessions.Length).Where(i => sessions[i].Way == way)];
            long hits = of.Sum(i => Regex.Match(answers[i], @"(\d+) hits not true") is { Success: true } m ? long.Parse(m.Groups[1].Value) : 0);
            long stepped = of.Sum(i => Regex.Match(answers[i], @"(\d+) steps") is { Success: true } m ? long.Parse(m.Groups[1].Value) : 0);
            long withoutMessage = of.Sum(i => Regex.Match(answers[i], @"(\d+) messages not rendered") is { Success: true } m ? long.Parse(m.Groups[1].Value) : 0);
            long toldLate = of.Sum(i => Regex.Match(answers[i], @"(\d+) told late") is { Success: true } m ? long.Parse(m.Groups[1].Value) : 0);
            if (way == "getter") Console.WriteLine($"  {runtime} {way}: {toldLate} hits told late in {of.Count(i => Regex.IsMatch(answers[i], @"[1-9]\d* told late"))} sessions");
            Console.WriteLine($"  {runtime} {way}: {of.Count(i => codes[i] == 0)} of {of.Length} sessions as expected, {hits} hits judged not true and {stepped} steps in all{(way == "logs" ? $", {withoutMessage} messages not rendered in {of.Count(i => answers[i].Contains("; not rendered: ", StringComparison.Ordinal))} sessions" : "")}");
            foreach (int i in of.Where(i => codes[i] != 0 || answers[i].Contains("; not rendered: ", StringComparison.Ordinal))) Console.Write(answers[i]);
        }
        worst = Math.Max(worst, codes.Max());
    }
    Console.WriteLine(worst == 0 ? "RESULT(0): no hit was told for a thread that had left, and no other stop came" : $"RESULT({worst}): see above");
    return worst;
}

(string target, string rollForward, string how, string laps) = (args[1], args[2], args[3], args[4]);
new Thread(() => { Thread.Sleep(TimeSpan.FromMinutes(3)); Console.WriteLine($"    RESULT(3): {rollForward} {how} not done in time"); Console.Out.Flush(); Environment.Exit(3); }) { IsBackground = true }.Start();
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(
    Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
int LineOf(string place) => Array.FindIndex(text, l => l.EndsWith($"// {place}", StringComparison.Ordinal)) + 1;
var quiet = new Quiet();
DebugSession session = DebugSession.Launch(dotnetHost, how is "burst" or "notify" ? ["exec", target, laps, how] : how is "logs" or "getter" ? ["exec", target, laps, "notify"] : ["exec", target, laps], Path.GetDirectoryName(target), quiet, entryModule: "180-crowd-target", env: new Dictionary<string, string> { ["DOTNET_ROLL_FORWARD"] = rollForward });
if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.EntryModuleLoaded) { Console.WriteLine($"    RESULT(2): {how}, no first stop"); return 2; }
string version = Regex.Match(session.EnumerateModules().First(m => m.Contains("System.Private.CoreLib", StringComparison.Ordinal)), @"\d+\.\d+\.\d+").Value;
session.SetBreakpointAtLine(source, LineOf(how == "among" ? "crowd 0" : "walk 1"));
session.Resume();
if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.Breakpoint) { Console.WriteLine($"    RESULT(2): {how} did not begin"); return 2; }
session.ClearBreakpoints();
// The way `told` sets the breakpoint without a condition, so every hit is a stop the probe sees with its thread. It says for a hit whose thread has left: at which hit that
// thread was last named while it stood at the line, which threads stood at the line then, and which threads the next 20 hits name.
int crowd = how is "told" or "notify" ? session.SetBreakpointAtLine(source, LineOf(how == "notify" ? "burst 1" : "crowd 1"))
    : how == "logs" ? session.SetBreakpointAtLine(source, LineOf("burst 1"), session.Compile(new BreakpointPolicySpec(LogMessage: "pass of {which}", Suspend: SuspendPolicy.None)))
    : how == "getter" ? session.SetBreakpointAtLine(source, LineOf("burst 1"), session.Compile(new BreakpointPolicySpec(Condition: "seen.Number == 1000")))
    : session.SetBreakpointAtLine(source, LineOf(how == "burst" ? "burst 1" : "crowd 1"), session.Compile(new BreakpointPolicySpec(Condition: "which == 1000")));
int late = 0; // the way `getter`: stops that say their thread had left
var passedOver = new List<string>();
var othersRan = new List<string>();
int steps = 0;
var told = new List<string>();
var namedAtTheLine = new Dictionary<int, int>();
var timesNamed = new Dictionary<int, int>(); // in the way `notify` each of the 12 threads passes the line the same number of times: a hit given to the wrong thread shows as one thread too many and another too few
int hit = 0, follow = 0, previous = 0; // previous: the thread of the hit before, to say whether it still stands at the line (then the program has not run between the two)
while (told.Count < 400)
{
    if (how is "runs" or "burst" or "told" or "notify" or "logs" or "getter") session.Resume(); else session.StepOver();
    StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(60));
    passedOver.AddRange(session.TakePassedOverStops());
    othersRan.AddRange(session.TakeOthersRan());
    if (stop is null) { told.Add("no stop in 60 s"); break; }
    if (stop.Reason == StopReason.ProcessExited) break;
    if (stop.Reason == StopReason.Step && how is "steps" or "among") { steps++; continue; }
    if (how == "getter" && stop is { Reason: StopReason.Breakpoint, Detail: not null }) { late++; continue; }
    IReadOnlyList<string> stack = session.GetStackFrames();
    if ((how is "told" or "notify") && stop.Reason == StopReason.Breakpoint)
    {
        hit++;
        int thread = session.StoppedThreadId ?? 0;
        timesNamed[thread] = timesNamed.GetValueOrDefault(thread) + 1;
        if (stop.Detail is null)
        {
            namedAtTheLine[thread] = hit;
            previous = thread;
            if (follow > 0) { follow--; told.Add($"hit {hit}: thread {thread}, at the line"); }
            continue;
        }
        int[] standing = [.. session.GetThreads().Threads.Where(t => t.Frames.Count > 0 && (t.Frames[0].Display.Contains("CrowdAsync", StringComparison.Ordinal) || t.Frames[0].Display.Contains("Pass", StringComparison.Ordinal))).Select(t => t.Id)];
        string atTheLine = string.Join(",", standing);
        told.Add($"hit {hit}: thread {thread} HAS LEFT, it is in {(stack.Count == 0 ? "no frame" : stack[0])}; it was last named at the line at hit {namedAtTheLine.GetValueOrDefault(thread)}; the hit before named thread {previous}, which {(standing.Contains(previous) ? "STILL STANDS at the line" : "has LEFT the line")}; newest frame at the line: {atTheLine}");
        previous = thread;
        follow = 20;
        continue;
    }
    string inTheMethod = told.Count >= 2 ? "(not read again)" : string.Join("; ", session.GetThreads().Threads.Where(t => t.Frames.Any(f => f.Display.Contains("CrowdAsync", StringComparison.Ordinal) || f.Display.Contains("Pass", StringComparison.Ordinal)))
        .Select(t => $"{t.Id} at {string.Join(" < ", t.Frames.Take(3).Select(f => f.Line is int line ? $"{f.Display}:{line}" : f.Display))}"));
    told.Add($"after {session.GetBreakpointHits(crowd)} hits a {stop.Reason} stop on thread {session.StoppedThreadId} [{stop.Detail}], its thread at {(stack.Count == 0 ? "no frame" : string.Join(" < ", stack.Take(12)))}; in the breakpoint's method stood: {(inTheMethod.Length == 0 ? "no thread" : inTheMethod)}");
}
int declined = session.GetBreakpointHits(crowd); // the session's own count: it has it after the program's end too
string passed = quiet.Output.FirstOrDefault(l => l.Contains("passed", StringComparison.Ordinal))?.Trim() ?? "the program did not say how many times it passed";
string? otherwise = told.Count == 0 ? null : $"{string.Join(" | ", told)}; the session counted {declined} hits in all, the program {passed}{(how == "notify" ? $"; hits named per thread: {string.Join(", ", timesNamed.OrderBy(t => t.Key).Select(t => $"{t.Key}: {t.Value}"))}" : "")}";
int notRendered = quiet.Logged.Count(l => l.IsFault);
if (how == "logs")
{
    // A hit whose thread has left is this way's subject, not its failure: the anomaly is expected with each record that was not rendered, and only then.
    int away = quiet.Anomalies.Count(a => a.StartsWith("HitAwayFromItsBreakpoint", StringComparison.Ordinal));
    string rendered = string.Join(" ", quiet.Logged.Where(l => !l.IsFault).GroupBy(l => l.Message).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key.Replace("pass of ", "")}:{g.Count()}"));
    if (!passed.Contains($"passed {quiet.Logged.Count} times", StringComparison.Ordinal) || declined != quiet.Logged.Count || away != notRendered || quiet.Anomalies.Count != away)
        otherwise = $"{otherwise ?? "no stop"}; {quiet.Logged.Count} log records, {notRendered} of them not rendered, {declined} hits, {away} hits away of {quiet.Anomalies.Count} anomalies: {string.Join("; ", quiet.Anomalies.Distinct().Take(4))}";
    session.Dispose();
    Console.WriteLine($"    .NET {version,-7} {how}: {(otherwise is null ? "as expected" : $"OTHERWISE: {otherwise}")}, {declined} hits not true, {quiet.Logged.Count} records, {notRendered} messages not rendered, the program {passed}{(notRendered > 0 ? $"; rendered per thread {rendered}; not rendered: {string.Join(" | ", quiet.Logged.Where(l => l.IsFault).Select(l => l.Message).Take(8))}" : "")}");
    return otherwise is null ? 0 : 1;
}
if (how == "getter")
{
    // A hit whose thread has left is this way's subject, not its failure: one stop and one anomaly for each. The session counts it with the hits, which are the program's passes.
    int away = quiet.Anomalies.Count(a => a.StartsWith("HitAwayFromItsBreakpoint", StringComparison.Ordinal));
    if (!passed.Contains($"passed {declined} times", StringComparison.Ordinal) || away != late || quiet.Anomalies.Count != away || passedOver.Count > 0 || othersRan.Count > 0)
        otherwise = $"{otherwise ?? "no other stop"}; {declined} hits, {late} of them stops for a thread that had left, {away} hits away of {quiet.Anomalies.Count} anomalies: {string.Join("; ", quiet.Anomalies.Distinct().Take(4))}; passed over: {string.Join(" | ", passedOver.Take(4))}; others ran: {string.Join(" | ", othersRan.Take(4))}";
    session.Dispose();
    Console.WriteLine($"    .NET {version,-7} {how}: {(otherwise is null ? "as expected" : $"OTHERWISE: {otherwise}")}, {declined} hits not true, {late} told late, the program {passed}");
    return otherwise is null ? 0 : 1;
}
if (quiet.Anomalies.Count > 0) otherwise = $"{otherwise ?? "no stop of it"}; anomalies: {string.Join("; ", quiet.Anomalies.Distinct())}";
session.Dispose();
Console.WriteLine($"    .NET {version,-7} {how}: {(otherwise is null ? $"as expected, {steps} steps" : $"OTHERWISE after {steps} steps: {otherwise}")}{(declined >= 0 ? $", {declined} hits not true" : "")}, the program {passed}");
return otherwise is null ? 0 : 1;

sealed class Quiet : IDebugEventSink
{
    public readonly System.Collections.Concurrent.ConcurrentQueue<string> Anomalies = new();
    public void OnEvent(string name) { }
    public readonly System.Collections.Concurrent.ConcurrentQueue<string> Output = new();
    public void OnConsoleOutput(ConsoleOutputRecord record) => Output.Enqueue(record.Text);
    public readonly System.Collections.Concurrent.ConcurrentQueue<LogRecord> Logged = new();
    public void OnLog(LogRecord record) => Logged.Enqueue(record);
    public void OnAnomaly(EngineAnomaly anomaly) => Anomalies.Enqueue($"{anomaly.Kind} {anomaly.Operation} {anomaly.Observed} {string.Join(", ", anomaly.Context?.Select(c => $"{c.Key}={c.Value}") ?? [])}");
}
