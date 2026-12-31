#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 170 — what does a step in an async method leave behind when something else stops the program, or ends the session?
//
// Why: beside such a step DrHook sets breakpoints of its own and marks tasks of the program (finding 175). The call it follows may wait for long, and the user, the program and other
// calls do not stand still meanwhile.
//
// What: a call that waits, and then ends before anybody fetches its result. In both times: the user's breakpoint in another call, an exception, a pause, a detach, and the program's
// own end; breakpoints whose conditions are never true, a plain one and one that runs the program's code; the user's breakpoint on the line the step goes to; 30 calls at once with
// such a breakpoint in all of them; and 300 laps of a loop.
// Hypothesis: the step ends where it should, or is given up without a trace: no stop comes later, no task stays marked, no anomaly. Falsified by any of these.
//
// Run from poc/drhook-engine; one scenario alone: with its name.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using SkyOmega.DrHook.Engine;

string source = Path.GetFullPath("170-meets-target.cs");
string[] text = File.ReadAllLines(source);
// A scenario: the program's case, the place it begins at, a breakpoint (place, and a condition or none) or an exception type, and what is done, each with what follows.
// `over 2` ends at place 2 as a step, `over at 5` is stopped by the breakpoint there, `go at 5` the same after a continue, `go end` runs to the program's end. `waits` begins a step
// over that does not end within 30 ms; `pause`, `detach` and `throws` are what comes then.
(string Name, string Case, int First, string Stop, string Script)[] scenarios =
[
    ("plain", "meets", 1, "", "over 2, over 3, over 4, over 8, over 7"),
    ("breakpoint, waiting", "meets", 1, "5", "over 2, over at 5, go end"),
    ("breakpoint, waiting, then a step", "meets", 1, "5", "over 2, over at 5, over ?, go end"),
    ("breakpoint, ended", "meets", 1, "6", "over 2, over 3, over 4, over 8, over at 6, go end"),
    ("exception, waiting", "meets", 1, "System.InvalidOperationException", "over 2, over throws, go end"),
    ("exception, ended", "meets", 1, "System.ArgumentException", "over 2, over 3, over 4, over 8, over throws, go end"),
    ("pause, waiting", "meets", 1, "", "over 2, waits, pause, go end"),
    ("pause, ended", "meets", 1, "", "over 2, over 3, over 4, over 8, waits, pause, go end"),
    ("detach, waiting", "meets", 1, "", "over 2, waits, detach"),
    ("detach, ended", "meets", 1, "", "over 2, over 3, over 4, over 8, waits, detach"),
    ("the program ends, waiting", "exits", 1, "", "over 2, over end"),
    ("never true, waiting", "meets", 1, "5 exits", "over 2, over 3, over 4, over 8, over 7"),
    ("never true, ended", "meets", 1, "6 exits", "over 2, over 3, over 4, over 8, over 7"),
    ("never true and runs code, waiting", "meets", 1, "5 work.Number == 1000", "over 2, over 3, over 4, over 8, over 7"),
    ("never true and runs code, ended", "meets", 1, "6 work.Number == 1000", "over 2, over 3, over 4, over 8, over 7"),
    ("breakpoint where the step goes", "meets", 1, "3", "over 2, over at 3, over 4"),
    ("breakpoint at whoever waits", "meets", 1, "7", "over 2, over 3, over 4, over 8, over at 7, go end"),
    .. Enumerable.Range(1, 6).Select(i => ($"crowd {i}, never true", "crowd", 1, "5 which == 1000", "over 2, over 3, over 4, over 5, over 6, over 2, over 3, over 4, over 5, over 6, over 2, over 3, over 4, over 5")),
    .. Enumerable.Range(1, 12).Select(i => ($"crowd {i}, never true and runs code", "crowd", 1, "5 work.Number == 1000", "over 2, over 3, over 4, over 5, over 6, over 2, over 3, over 4, over 5, over 6, over 2, over 3, over 4, over 5")),
    .. Enumerable.Range(1, 4).Select(i => ($"crowd {i}, never true and needs a thread", "crowd", 1, "5 work.Waited == 1000", "over 2, over 3, over 4, over 5, over 6, over 2, over 3, over 4, over 5, over 6, over 2, over 3, over 4, over 5")),
    .. Enumerable.Range(1, 4).Select(i => ($"threads {i}, never true and needs a thread", "threads", 1, "5 work.Waited == 1000", "over 2, over 3, over 4, over 5, over 6, over 2, over 3, over 4, over 5, over 6, over 2, over 3, over 4, over 5")),
    .. Enumerable.Range(1, 3).Select(i => ($"threads {i}, never true", "threads", 1, "5 which == 1000", "over 2, over 3, over 4, over 5, over 6, over 2, over 3, over 4, over 5, over 6, over 2, over 3, over 4, over 5")),
    .. Enumerable.Range(1, 6).Select(i => ($"threads {i}, never true and runs code", "threads", 1, "5 work.Number == 1000", "over 2, over 3, over 4, over 5, over 6, over 2, over 3, over 4, over 5, over 6, over 2, over 3, over 4, over 5")),
    ("laps", "laps", 1, "", string.Join(", ", Enumerable.Repeat("over 2, over 3, over 4, over 5, over 1", 60))),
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
        var answers = new string[scenarios.Length];
        var codes = new int[scenarios.Length];
        Parallel.For(0, scenarios.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 3) }, i =>
        {
            if (args.Length == 1 && !scenarios[i].Name.Contains(args[0])) { answers[i] = ""; return; }
            using Process run = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, [dll, runtime, i.ToString()]) { RedirectStandardOutput = true, UseShellExecute = false })!;
            answers[i] = run.StandardOutput.ReadToEnd();
            run.WaitForExit();
            codes[i] = run.ExitCode;
        });
        Console.Write(string.Concat(answers));
        int wrong = codes.Count(c => c != 0);
        Console.WriteLine($"  {runtime}: {(wrong == 0 ? $"RESULT(0): as expected in all {answers.Count(a => a.Length > 0)} scenarios" : $"RESULT(1): {wrong} of {answers.Count(a => a.Length > 0)} scenarios went otherwise")}");
        worst = Math.Max(worst, codes.Max());
    }
    return worst;
}

(string target, string rollForward) = (args[0], args[1]);
(string name, string of, int first, string stopAt, string script) = scenarios[int.Parse(args[2])];
new Thread(() => { Thread.Sleep(TimeSpan.FromMinutes(1)); Console.WriteLine($"  RESULT(3): {rollForward} {name} not done in time"); Console.Out.Flush(); Environment.Exit(3); }) { IsBackground = true }.Start();
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(
    Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
int LineOf(string place) => Array.FindIndex(text, l => l.EndsWith($"// {(of == "exits" ? "meets" : of)} {place}", StringComparison.Ordinal)) + 1;
var quiet = new Quiet();
string report = Path.Combine(Path.GetTempPath(), $"probe-170-{Environment.ProcessId}.txt");
DebugSession session = DebugSession.Launch(dotnetHost, ["exec", target, of], Path.GetDirectoryName(target), quiet, entryModule: "170-meets-target", env: new Dictionary<string, string> { ["DOTNET_ROLL_FORWARD"] = rollForward, ["PROBE_170"] = report });
if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.EntryModuleLoaded) { Console.WriteLine($"RESULT(2): {name}, no first stop"); return 2; }
string version = Regex.Match(session.EnumerateModules().First(m => m.Contains("System.Private.CoreLib", StringComparison.Ordinal)), @"\d+\.\d+\.\d+").Value;
session.SetBreakpointAtLine(source, LineOf(first.ToString()));
session.Resume();
if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.Breakpoint) { Console.WriteLine($"RESULT(2): {name} did not begin"); return 2; }
session.ClearBreakpoints();
int set = 0;
if (stopAt.StartsWith("System.", StringComparison.Ordinal)) session.ArmExceptionFilter(stopAt, ExceptionStopKind.FirstChance);
else if (stopAt.Length > 0)
    set = session.SetBreakpointAtLine(source, LineOf(stopAt.Split(' ')[0]), stopAt.Contains(' ') ? session.Compile(new BreakpointPolicySpec(Condition: stopAt[(stopAt.IndexOf(' ') + 1)..])) : null);
string Which() => session.GetArguments().FirstOrDefault(a => a.Name == "which").RawValue?.ToString() ?? "";
string At(StopInfo? stop)
{
    if (stop is null) return "nothing";
    if (stop.Reason == StopReason.ProcessExited) return "end";
    if (stop.Reason == StopReason.Exception) return "throws";
    if (stop.Reason == StopReason.Pause) return "pause";
    IReadOnlyList<string> stack = session.GetStackFrames();
    string at = stack.Count == 0 ? "no frame" : Regex.Match(stack[0], @":(\d+)$") is { Success: true } line
        ? Regex.Match(text[int.Parse(line.Groups[1].Value) - 1], @"// [a-z-]+ (\d+)$") is { Success: true } place ? place.Groups[1].Value : $"line {line.Groups[1].Value}" : stack[0];
    return stop.Reason switch { StopReason.Step => at, StopReason.Breakpoint => $"at {at}", _ => $"{stop.Reason} {at} [{stop.Detail}]" };
}
string call = Which(), from = first.ToString();
var went = new List<string>();
var laps = new List<double>();
bool detached = false;
int saidUnderWay = 0; // the program's lines before the step was given up
foreach (string step in script.Split(", "))
{
    string how = step.Split(' ')[0], to = step.Contains(' ') ? step[(step.IndexOf(' ') + 1)..] : step, at;
    if (how is "go" or "detach" && File.Exists(report)) saidUnderWay = File.ReadAllLines(report).Length;
    long began = Stopwatch.GetTimestamp();
    switch (how)
    {
        case "waits":
            session.StepOver();
            at = session.WaitForStop(TimeSpan.FromMilliseconds(30)) is { } early ? At(early) : "waits";
            break;
        case "pause":
            session.Pause();
            at = At(session.WaitForStop(TimeSpan.FromSeconds(5)));
            break;
        case "detach":
            session.DetachLeaveRunning();
            (at, detached) = ("detach", true);
            break;
        case "go":
            session.Resume();
            at = At(session.WaitForStop(TimeSpan.FromSeconds(5)));
            break;
        default:
            int steps = 0;
            do
            {
                session.StepOver();
                at = At(session.WaitForStop(TimeSpan.FromSeconds(20)));
            } while (at == from && ++steps < 6);
            if (at == "nothing") at = "does not end";
            else if (call.Length > 0 && session.End is null && Which() is var now && now != call) at += $" of another call (which={now}, not {call})";
            break;
    }
    laps.Add(Stopwatch.GetElapsedTime(began).TotalMilliseconds);
    bool expected = at == to || to == "?";
    went.Add(expected ? step : $"{how} {to} -> {at}");
    if (!expected) break;
    from = at;
}
bool ran = went.Count == script.Split(", ").Length && went[^1].StartsWith(script.Split(", ")[^1], StringComparison.Ordinal);
int declined = set > 0 ? session.GetBreakpointHits(set) : 0;
// What is left: the program runs to its end, and nothing stops it any more.
if (!detached && session.End is null)
{
    session.ClearBreakpoints();
    session.ClearExceptionFilters();
    session.Resume();
    if (At(session.WaitForStop(TimeSpan.FromSeconds(10))) is not "end" and var late) went.Add($"later: {late}");
}
string[] said = [];
for (int i = 0; i < 100 && !(said.Length > 0 && (of == "exits" || said[^1].StartsWith("at the end", StringComparison.Ordinal))); i++)
{
    if (i > 0) Thread.Sleep(50);
    said = File.Exists(report) ? File.ReadAllLines(report) : [];
}
File.Delete(report);
// A step under way may have marks: they count from the moment it was given up.
string[] left = said.Skip(script.Contains("go") || script.Contains("detach") ? saidUnderWay : said.Length - 1).Where(l => !l.Contains(", 0 ")).ToArray();
if (left.Length > 0) went.Add($"left: {string.Join("; ", left)}");
if (of != "exits" && (said.Length == 0 || !said[^1].StartsWith("at the end", StringComparison.Ordinal))) went.Add("the program did not come to its end");
if (quiet.Anomalies.Count > 0) went.Add($"anomalies: {string.Join("; ", quiet.Anomalies.Distinct())}");
session.Dispose();
bool right = ran && string.Join(", ", went) == script;
string took = of == "laps" ? $"{laps.Count} steps, the first 50 in {laps.Take(50).Sum():F0} ms, the last 50 in {laps.TakeLast(50).Sum():F0} ms" : string.Join(", ", went);
Console.WriteLine($"  .NET {version,-7} {(right ? "right" : "WRONG")}  {name}: {(right || of != "laps" ? took : string.Join(", ", went.TakeLast(4)))}{(declined > 0 ? $"  [{declined} times not true]" : "")}  {(said.Length > 0 ? $"({string.Join("; ", said)})" : "")}");
return right ? 0 : 1;

sealed class Quiet : IDebugEventSink
{
    public readonly System.Collections.Concurrent.ConcurrentQueue<string> Anomalies = new();
    public readonly System.Collections.Concurrent.ConcurrentQueue<string> Output = new();
    public void OnEvent(string name) { }
    public void OnConsoleOutput(ConsoleOutputRecord record) => Output.Enqueue(record.Text);
    public void OnAnomaly(EngineAnomaly anomaly) => Anomalies.Enqueue($"{anomaly.Kind} {anomaly.Operation} {anomaly.Observed}");
}
