#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 165 — does DrHook know a program's variables by the names their author gave them, wherever the compiler keeps them?
//
// Why: used live on 2026-12-27, drhook_locals listed one variable in an async method, `this`, of a type the compiler had made, with the method's own variables
// under names such as <said>5__2; a condition on one of them was refused; and a parameter that a lambda captures was shown with an old value (finding 173).
//
// What: the target's lines marked SEE say which variables are in scope there, and the values of some. At the first hit of each, this compares them with what DrHook
// lists, and with what a logpoint at the line writes for each that has a value. On .NET 10 and on the newest.
// Hypothesis, of a Debug build, which is what DrHook asks for: no line differs. Falsified by a name that is missing, one too many, another value, or a logpoint without them.
// Of a Release build, which is what one meets by attaching to a program that is installed: the compiler has taken away variables and places to stop, but nothing
// that is told is untrue. Falsified by a name that is not in scope, or another value. What it no longer has is told, and is no failure.
//
// Found, on omega, .NET 10.0.16 and 11.0.1: before the change 0 of the 23 lines it had then as written; after it 39 of 39 in a Debug build, and nothing untrue in a Release
// build, whose compiler left 8 of the lines no place to stop.
//
// Arguments: [all: tell every line, not only those that differ]. Run from poc/drhook-engine.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using SkyOmega.DrHook.Engine;

string source = Path.GetFullPath("165-names-target.cs");
if (!File.Exists(source)) { Console.WriteLine($"no target at {source}: run from poc/drhook-engine"); return 2; }

if (args.Length < 2)
{
    int worst = 0;
    foreach (string built in (string[])["Debug", "Release"])
    {
        string? dll = null;
        using (Process b = Process.Start(new ProcessStartInfo("dotnet", ["build", source, "-c", built, "-v:m"]) { RedirectStandardOutput = true, UseShellExecute = false })!)
        {
            string output = b.StandardOutput.ReadToEnd();
            b.WaitForExit();
            foreach (string line in output.Split('\n'))
                if (line.IndexOf("-> ", StringComparison.Ordinal) is >= 0 and int arrow && line.TrimEnd().EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) dll = line[(arrow + 3)..].Trim();
            if (dll is null) { Console.WriteLine($"the target did not build:\n{output}"); return 2; }
        }
        // A debugger process of its own for each runtime: it keeps to the version of its first target.
        foreach (string runtime in (string[])["Minor", "LatestMajor"])
            using (Process one = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, [dll, runtime, built, .. args]) { UseShellExecute = false })!)
            {
                one.WaitForExit();
                worst = Math.Max(worst, one.ExitCode);
            }
    }
    return worst;
}

(string target, string rollForward, string configuration, bool all) = (args[0], args[1], args[2], args.Contains("all"));
new Thread(() => { Thread.Sleep(TimeSpan.FromMinutes(3)); Console.WriteLine("RESULT(3): not done in time"); Console.Out.Flush(); Environment.Exit(3); }) { IsBackground = true }.Start();
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(
    Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");

bool optimized = configuration == "Release";

// What each marked line says: name, value or null, and whether it belongs to the method around.
var says = new Dictionary<int, List<(string Name, string? Value, bool Around)>>();
string[] text = File.ReadAllLines(source);
for (int i = 0; i < text.Length; i++)
    if (text[i].IndexOf("// SEE ", StringComparison.Ordinal) is >= 0 and int at)
        says[i + 1] = Regex.Matches(text[i][(at + 7)..], @"(\^?)(\w+)(?:=(""[^""]*""|\S+))?").Select(m => (m.Groups[2].Value, m.Groups[3].Success ? m.Groups[3].Value : null, m.Groups[1].Length > 0)).ToList();

var log = new Log();
using DebugSession session = DebugSession.Launch(dotnetHost, ["exec", target], Path.GetDirectoryName(target), log, entryModule: "165-names-target",
    env: new Dictionary<string, string> { ["DOTNET_ROLL_FORWARD"] = rollForward });
if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.EntryModuleLoaded) { Console.WriteLine("no first stop"); return 2; }
var breakpoints = new Dictionary<int, int>();
foreach ((int line, List<(string Name, string? Value, bool Around)> variables) in says)
    breakpoints[line] = session.SetBreakpointAtLine(source, line, session.Compile(new BreakpointPolicySpec(LogMessage: string.Join("; ", variables.Where(v => v.Value is not null).Select(v => $"{v.Name}={{{v.Name}}}")))));
string version = "";
int same = 0, differ = 0, shown = 0, gone = 0;
session.Resume();
while (session.WaitForStop(TimeSpan.FromSeconds(30)) is { Reason: StopReason.Breakpoint or StopReason.ConditionError } stop)
{
    if (version.Length == 0) version = Regex.Match(session.EnumerateModules().First(m => m.Contains("System.Private.CoreLib", StringComparison.Ordinal)), @"\d+\.\d+\.\d+").Value;
    int line = session.GetStackFrameLocations()[0].Line ?? 0;
    if (!says.Remove(line, out List<(string Name, string? Value, bool Around)>? expected)) { Console.WriteLine($"  a stop at line {line}"); session.Resume(); continue; }
    session.RemoveBreakpoint(breakpoints[line]);

    var listed = new List<(string Name, string Value, bool There, string? Type, bool Around)>();
    foreach (ArgumentValue a in session.GetArguments()) listed.Add((a.Name, a.StringValue is { } s ? $"\"{s}\"" : Convert.ToString(a.RawValue, CultureInfo.InvariantCulture) ?? "", a.IsAvailable, a.TypeName, false));
    foreach (LocalValue l in session.GetLocals()) listed.Add((l.Name, l.StringValue is { } s ? $"\"{s}\"" : Convert.ToString(l.RawValue, CultureInfo.InvariantCulture) ?? "", l.IsAvailable, l.TypeName, l.Captured));
    List<string> wrong = [], without = [];
    foreach ((string name, string? value, bool around) in expected)
    {
        var found = listed.Where(l => l.Name == name).ToList();
        if (found.Count > 1) wrong.Add($"{found.Count} of {name}");
        if (found.Count == 0 || !found[0].There) { (optimized ? without : wrong).Add(found.Count == 0 ? $"no {name}" : $"{name} not available"); continue; }
        if (value is not null && found[0].Value != value) wrong.Add($"{name} is {found[0].Value}");
        if (found[0].Around != around) wrong.Add($"{name} is told as {(around ? "the method's own" : "of the method around")}");
        if (name == "this" && found[0].Type?.StartsWith('<') != false) wrong.Add($"this is {found[0].Type}");
        shown++;
    }
    gone += without.Count;
    wrong.AddRange(listed.Where(l => expected.All(e => e.Name != l.Name)).Select(l => $"{l.Name} too"));
    string written = log.Take();
    string wanted = string.Join("; ", expected.Where(v => v.Value is not null).Select(v => $"{v.Name}={v.Value!.Trim('"')}"));
    if (written != wanted && !(without.Count > 0 && written.StartsWith("<log fault: ", StringComparison.Ordinal))) wrong.Add($"the logpoint: {written}");
    if (wrong.Count == 0) same++; else differ++;
    if (wrong.Count + without.Count > 0 || all) Console.WriteLine($"  line {line,3} {text[line - 1][..text[line - 1].IndexOf("// SEE", StringComparison.Ordinal)].Trim()}: {(wrong.Count == 0 ? "true" : string.Join(", ", wrong))}{(without.Count == 0 ? "" : $"; the build has {string.Join(", ", without)}")}");
    session.Resume();
}
foreach (int line in says.Keys) Console.WriteLine($"  line {line,3}: never reached");
foreach (string anomaly in log.Anomalies) Console.WriteLine($"  anomaly: {anomaly}");
Console.WriteLine($"RESULT {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, a {configuration} build on .NET {version}: " + (optimized
    ? $"{same} lines with nothing untrue, {differ} with something; {shown} variables told, {gone} no longer there, {says.Count} lines without a place to stop"
    : $"{same} lines as their author sees them, {differ} not, {says.Count} not reached; {shown} variables"));
return differ + (optimized ? 0 : says.Count) > 0 ? 1 : 0;

sealed class Log : IDebugEventSink
{
    private readonly System.Text.StringBuilder _written = new();
    public readonly List<string> Anomalies = [];
    public void OnEvent(string name) { }
    public void OnLog(LogRecord record) { lock (_written) _written.Append(record.Message); }
    public void OnAnomaly(EngineAnomaly anomaly) { lock (_written) Anomalies.Add($"{anomaly.Kind} {anomaly.Operation}: {anomaly.Observed}"); }
    public string Take() { lock (_written) { string all = _written.ToString(); _written.Clear(); return all; } }
}
