#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 168 — does a step end where the author of the code would look for it: at an await, in an iterator, in a lambda, when the line throws?
//
// Why: line stepping had been observed in plain methods only (1.12.0's notes say so). The compiler cuts an async method in pieces: at an await whose task is not complete the
// method returns, to the framework, and goes on later in another call, maybe on another thread. A step is the runtime's own, on one thread, and knows nothing of that.
//
// What: a target with a case for each. The probe stops at the case's first place, makes the steps, and says at which place each ended. A line can hold several statements, such as
// a foreach's, so a step is made until it leaves the line. The target is a Debug build, on .NET 10 and on the newest .NET installed.
// Hypothesis: each step ends at the place the script names. Falsified by one that ends elsewhere, or not within 3 s, which is far more than any case needs.
//
// Run from poc/drhook-engine.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using SkyOmega.DrHook.Engine;

string source = Path.GetFullPath("168-steps-target.cs");
if (args.Length == 0)
{
    using Process build = Process.Start(new ProcessStartInfo("dotnet", ["build", source, "-c", "Debug", "-v:m"]) { RedirectStandardOutput = true, UseShellExecute = false })!;
    string output = build.StandardOutput.ReadToEnd();
    build.WaitForExit();
    Match built = Regex.Match(output, @"-> (.+\.dll)\s*$", RegexOptions.Multiline);
    if (!built.Success) { Console.WriteLine($"the target did not build:\n{output}"); return 2; }
    int worst = 0;
    foreach (Process run in ((string[])["Minor", "LatestMajor"]).Select(r => Process.Start(new ProcessStartInfo(Environment.ProcessPath!, [built.Groups[1].Value, r]) { RedirectStandardOutput = true, UseShellExecute = false })!).ToList())
    {
        Console.Write(run.StandardOutput.ReadToEnd());
        run.WaitForExit();
        worst = Math.Max(worst, run.ExitCode);
    }
    return worst;
}

(string target, string rollForward) = (args[0], args[1]);
new Thread(() => { Thread.Sleep(TimeSpan.FromMinutes(4)); Console.WriteLine("RESULT(3): not done in time"); Console.Out.Flush(); Environment.Exit(3); }) { IsBackground = true }.Start();
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(
    Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
string[] text = File.ReadAllLines(source);
int wrong = 0;
string version = "";
// A case, the place it begins at, and each step with the place it should end at.
(string Case, int First, string Steps)[] scripts =
[
    ("completed", 1, "over 2, over 3, over 4"),
    ("yields", 1, "over 2, over 3, over 4, over 5, over 6"),
    ("loop", 1, "over 2, over 3, over 4, over 5, over 6, over 2, over 3, over 4, over 5, over 6, over 2, over 7"),
    ("beside", 1, "over 2, over 3, over 4"),
    ("value", 1, "over 2, over 3, over 4"),
    ("into", 1, "in 3, over 4, over 8, over 5, over 6, over 7, over 1, over 2"),
    ("into", 1, "over 2"),
    ("into", 4, "out 1, over 2"),
    ("into", 5, "out 1, over 2"),
    ("into", 5, "over 6, over 7, over 1, over 2"),
    ("iterator", 1, "over 2, over 1, over 2, over 1, over 3"),
    ("iterator", 1, "in 4, over 5, over 1, over 2"),
    ("iterator", 5, "out 1, over 2"),
    ("stream", 1, "over 2, over 3, over 2, over 4"),
    ("lambda", 1, "over 2, over 4, in 3, out 4, over 5, over 7"),
    ("lambda", 5, "in 6, out 5, over 7"),
    ("lambda", 6, "over 5, over 7"),
    ("throws", 1, "over 2, over 3, over 4"),
    ("throws-async", 1, "over 2, over 3, over 4"),
];
foreach ((string name, int first, string script) in scripts)
{
    string Place(IReadOnlyList<string> stack)
    {
        if (stack.Count == 0) return "no frame";
        if (Regex.Match(stack[0], @":(\d+)$") is not { Success: true } line) return stack[0]; // a frame without a line
        Match place = Regex.Match(text[int.Parse(line.Groups[1].Value) - 1], @"// ([a-z-]+) (\d+)$");
        return !place.Success ? $"line {line.Groups[1].Value}" : place.Groups[1].Value == name ? place.Groups[2].Value : $"{place.Groups[1].Value} {place.Groups[2].Value}";
    }
    using DebugSession session = DebugSession.Launch(dotnetHost, ["exec", target, name], Path.GetDirectoryName(target), new Quiet(), entryModule: "168-steps-target", env: new Dictionary<string, string> { ["DOTNET_ROLL_FORWARD"] = rollForward });
    if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.EntryModuleLoaded) { Console.WriteLine($"RESULT(2): {name}, no first stop"); return 2; }
    if (version.Length == 0) version = Regex.Match(session.EnumerateModules().First(m => m.Contains("System.Private.CoreLib", StringComparison.Ordinal)), @"\d+\.\d+\.\d+").Value;
    session.SetBreakpointAtLine(source, Array.FindIndex(text, l => l.EndsWith($"// {name} {first}", StringComparison.Ordinal)) + 1);
    session.Resume();
    if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.Breakpoint) { Console.WriteLine($"RESULT(2): {name} did not begin"); return 2; }
    session.ClearBreakpoints();
    // Which of the eight calls that run at once this is: a step has to stay in it.
    string call = session.GetArguments().FirstOrDefault(a => a.Name == "which").RawValue?.ToString() ?? "";
    var went = new List<string>();
    string from = first.ToString();
    foreach (string step in script.Split(", "))
    {
        (string how, string to) = (step.Split(' ')[0], step.Split(' ')[1]);
        StopInfo? stop;
        string at;
        int steps = 0;
        do
        {
            if (how == "over") session.StepOver(); else if (how == "in") session.StepInto(); else session.StepOut();
            stop = session.WaitForStop(TimeSpan.FromSeconds(3));
            at = stop is null ? "does not end" : stop.Reason != StopReason.Step ? $"the program's end ({stop.Reason})" : Place(session.GetStackFrames());
        } while (stop?.Reason == StopReason.Step && at == from && ++steps < 6);
        if (call.Length > 0 && stop?.Reason == StopReason.Step && session.GetArguments().FirstOrDefault(a => a.Name == "which").RawValue?.ToString() is var now && now != call) at += $" of another call (which={now}, not {call})";
        went.Add(at == to ? step : $"{how} {to} -> {at}");
        if (at != to) break;
        from = at;
    }
    bool right = string.Join(", ", went) == script;
    if (!right) wrong++;
    Console.WriteLine($"  .NET {version,-7} {(right ? "right" : "WRONG")}  {name,-13} from {first}: {string.Join(", ", went)}");
}
Console.WriteLine($"  .NET {version}: {(wrong == 0 ? $"RESULT(0): in all {scripts.Length} cases each step ended at the place named" : $"RESULT(1): {wrong} of {scripts.Length} cases went elsewhere")}");
return wrong == 0 ? 0 : 1;

sealed class Quiet : IDebugEventSink { public void OnEvent(string name) { } }
