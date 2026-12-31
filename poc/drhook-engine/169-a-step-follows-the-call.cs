#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 169 — does a step that follows the call, and not the thread, hold where that is hard?
//
// Why: the mending of finding 175 lets a step in an async method follow the call through its awaits and to whoever waits for it. Probe 168's cases are plain ones.
//
// What: a target with the hard ones: a call that fails, one of two that are waited for together, one that is waited for later, one nobody waits for, a thread that runs what is
// posted to it, a recursion, collections that move the objects, async lambdas, a generic method, two awaits in a line, awaits in finally, Task.Run, async void, an awaiter of the
// program's own, an async iterator, a pooled ValueTask, await using, and a hundred calls at once. A place `runs-on` means that the step has no end: the program runs to its own.
// A place can say whose call it is, `4=3`: the variable `which` is 3 there. At the end the program tells whether a task of it is still marked for the debugger: none may be,
// unless the step has no end and so is still under way.
// Hypothesis: each step ends at the place the script names. Falsified by one that ends elsewhere, and by a mark left.
//
// Run from poc/drhook-engine; one case alone: with its name.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using SkyOmega.DrHook.Engine;

string source = Path.GetFullPath("169-calls-target.cs");
string[] text = File.ReadAllLines(source);
// A case, the place it begins at, and each step with the place it should end at.
(string Case, int First, string Steps)[] scripts =
[
    ("tail", 4, "in 5, in 6, in 1, in 2"),
    ("tail", 2, "over 7, over 9"),
    ("fails", 6, "over 2, over 3, over 4"),
    ("fails", 6, "out 2, over 3, over 4"),
    ("fails-sync", 6, "over 2, over 3, over 4"),
    ("fails-sync", 6, "out 2, over 3, over 4"),
    ("all", 3, "over 4, over 5, over 1, over 2"),
    ("later", 5, "out 1, over 2, over 3, over 4"),
    ("later", 5, "over 6, over 7, over 8, over 3, over 4"),
    ("later", 7, "out 3, over 4"),
    ("forgotten", 1, "over 2, over 3, over runs-on"),
    ("forgotten", 1, "out runs-on"),
    ("context", 3, "over 4, over 5, over 6, over 7, over 1, over 2"),
    ("recursive", 4, "over 5=3, over 6=3"),
    ("recursive", 3, "over 6=0, over 4=1, over 5=1, over 6=1, over 4=2"),
    ("collected", 1, "over 2, over 3, over 4"),
    ("lambda", 6, "in 2, over 3, over 4, over 5, over 6, over 7, over 9"),
    ("lambda", 8, "over 7, over 9"),
    ("generic", 4, "over 5, over 6, over 1, over 2, over 3"),
    ("two", 1, "over 2, over 3"),
    ("two", 4, "over 5, over 2, over 3"),
    ("finally", 1, "over 2, over 3, over 4, over 5, over 6, over 7, over 8"),
    ("run", 2, "over 3, over 4, over 5, over 1, over 6"),
    ("void", 1, "over 2, over 3, over 4, over 5, over runs-on"),
    ("custom", 1, "over 2, over 3"),
    ("producer", 1, "over 2, over 6, over 7"),
    ("pooled", 3, "over 4, over 5, over 6, over 1, over 2"),
    ("using", 1, "over 2, over 3, over 4"),
    ("race", 1, "over 2, over 3, over 5, over 6"),
    ("run-fails", 2, "over 3, over 4, over 5"),
    ("run-race", 2, "over 3, over 4, over 1"),
    ("limit", 3, "over 4, over 1, over 2"),
    ("limit-fails", 5, "over 2, over 3, over 4"),
    ("limit-over", 1, "over 2, over 3, over 4, over 7, over 6"),
    ("continued", 1, "over 2, over 3, over 4"),
    ("listed", 1, "over 2, over 3, over 7, over 8, over 4, over 5, over 6"),
    ("stream", 4, "over 5, over 6, over 7, over 1, over 2, over 3, over 6, over 8"),
    ("signal", 1, "in 2, over 3, over 4, over 5"),
    ("signal", 1, "over 5"),
    ("value", 3, "over 4, over 5, over 1, over 2"),
    ("any", 3, "over 4, over 1, over 2"),
    ("closes", 3, "over 4, over 8, over 5, over 7"),
    ("each", 1, "over 2, over 3, over 6=1, over 1=1, over 2=1, over 3=1, over 6=2, over 1=2, over 2=2, over 3=2, over 4=, over 5="),
    ("crowd", 1, "over 2, over 3, over 2, over 3, over 2, over 3, over 2, over 4"),
];
if (args.Length < 3)
{
    using Process build = Process.Start(new ProcessStartInfo("dotnet", ["build", source, "-c", "Debug", "-v:m"]) { RedirectStandardOutput = true, UseShellExecute = false })!;
    string output = build.StandardOutput.ReadToEnd();
    build.WaitForExit();
    Match built = Regex.Match(output, @"-> (.+\.dll)\s*$", RegexOptions.Multiline);
    if (!built.Success) { Console.WriteLine($"the target did not build:\n{output}"); return 2; }
    string dll = built.Groups[1].Value;
    // Each case in a debugger of its own, some at a time.
    int worst = 0;
    foreach (string runtime in (string[])["Minor", "LatestMajor"])
    {
        var answers = new string[scripts.Length];
        var codes = new int[scripts.Length];
        Parallel.For(0, scripts.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 3) }, i =>
        {
            if (args.Length == 1 && args[0] != scripts[i].Case) { answers[i] = ""; return; }
            using Process run = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, [dll, runtime, i.ToString()]) { RedirectStandardOutput = true, UseShellExecute = false })!;
            answers[i] = run.StandardOutput.ReadToEnd();
            run.WaitForExit();
            codes[i] = run.ExitCode;
        });
        Console.Write(string.Concat(answers));
        int wrong = codes.Count(c => c != 0);
        Console.WriteLine($"  {runtime}: {(wrong == 0 ? $"RESULT(0): in all {answers.Count(a => a.Length > 0)} cases each step ended at the place named" : $"RESULT(1): {wrong} of {answers.Count(a => a.Length > 0)} cases went elsewhere")}");
        worst = Math.Max(worst, codes.Max());
    }
    return worst;
}

(string target, string rollForward) = (args[0], args[1]);
new Thread(() => { Thread.Sleep(TimeSpan.FromMinutes(1)); Console.WriteLine($"  RESULT(3): {string.Join(' ', args[1..])} not done in time"); Console.Out.Flush(); Environment.Exit(3); }) { IsBackground = true }.Start();
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(
    Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
(string name, int first, string script) = scripts[int.Parse(args[2])];
string Place(IReadOnlyList<string> stack)
{
    if (stack.Count == 0) return "no frame";
    if (Regex.Match(stack[0], @":(\d+)$") is not { Success: true } line) return stack[0]; // a frame without a line
    Match place = Regex.Match(text[int.Parse(line.Groups[1].Value) - 1], @"// ([a-z-]+) (\d+)$");
    return !place.Success ? $"line {line.Groups[1].Value}" : place.Groups[1].Value == name ? place.Groups[2].Value : $"{place.Groups[1].Value} {place.Groups[2].Value}";
}
var quiet = new Quiet();
using DebugSession session = DebugSession.Launch(dotnetHost, ["exec", target, name], Path.GetDirectoryName(target), quiet, entryModule: "169-calls-target", env: new Dictionary<string, string> { ["DOTNET_ROLL_FORWARD"] = rollForward });
if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.EntryModuleLoaded) { Console.WriteLine($"RESULT(2): {name}, no first stop"); return 2; }
string version = Regex.Match(session.EnumerateModules().First(m => m.Contains("System.Private.CoreLib", StringComparison.Ordinal)), @"\d+\.\d+\.\d+").Value;
session.SetBreakpointAtLine(source, Array.FindIndex(text, l => l.EndsWith($"// {name} {first}", StringComparison.Ordinal)) + 1);
session.Resume();
if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.Breakpoint) { Console.WriteLine($"RESULT(2): {name} did not begin"); return 2; }
session.ClearBreakpoints();
string Which() => session.GetArguments().FirstOrDefault(a => a.Name == "which").RawValue?.ToString() ?? "";
string call = Which();
var went = new List<string>();
string from = first.ToString();
long began = Stopwatch.GetTimestamp();
foreach (string step in script.Split(", "))
{
    string how = step.Split(' ')[0], to = step.Split(' ')[1].Split('=')[0], whose = step.Contains('=') ? step.Split('=')[1] : call;
    StopInfo? stop;
    string at;
    int steps = 0;
    do
    {
        if (how == "over") session.StepOver(); else if (how == "in") session.StepInto(); else session.StepOut();
        stop = session.WaitForStop(TimeSpan.FromSeconds(3));
        at = stop is null ? "does not end" : stop.Reason == StopReason.ProcessExited ? "runs-on" : stop.Reason != StopReason.Step ? stop.Reason.ToString() : Place(session.GetStackFrames());
    } while (stop?.Reason == StopReason.Step && at == from && ++steps < 6);
    if (whose.Length > 0 && stop?.Reason == StopReason.Step && Which() is var now && now != whose) at += $" of another call (which={now}, not {whose})";
    went.Add(at == to ? step : $"{how} {to} -> {at}");
    if (at != to) break;
    from = at;
}
double ms = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
// The program goes on to its end, and tells what is left.
if (session.End is null) session.Resume();
while (session.End is null && session.WaitForStop(TimeSpan.FromSeconds(10)) is { Reason: not StopReason.ProcessExited }) session.Resume();
string left = "";
for (int i = 0; i < 20 && left.Length == 0; i++)
{
    left = Regex.Match(string.Concat(quiet.Output), @"done, .*").Value.Trim();
    if (left.Length == 0) Thread.Sleep(50);
}
if (!Regex.IsMatch(left, script.EndsWith("runs-on", StringComparison.Ordinal) ? @"^done, \d+ of \d+ tasks marked$" : @"^done, 0 of \d+ tasks marked$")) went.Add($"left: {(left.Length == 0 ? "the program did not end well" : left)}");
if (quiet.Anomalies.Count > 0) went.Add($"anomalies: {string.Join("; ", quiet.Anomalies.Distinct())}");
bool right = string.Join(", ", went) == script;
Console.WriteLine($"  .NET {version,-7} {(right ? "right" : "WRONG")}  {name,-13} from {first}: {string.Join(", ", went)}  [{ms:F0} ms]");
return right ? 0 : 1;

sealed class Quiet : IDebugEventSink
{
    public readonly System.Collections.Concurrent.ConcurrentQueue<string> Anomalies = new();
    public readonly System.Collections.Concurrent.ConcurrentQueue<string> Output = new();
    public void OnEvent(string name) { }
    public void OnConsoleOutput(ConsoleOutputRecord record) => Output.Enqueue(record.Text);
    public void OnAnomaly(EngineAnomaly anomaly) => Anomalies.Enqueue($"{anomaly.Kind} {anomaly.Operation} {anomaly.Observed}");
}
