#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 181 — what .NET's runtime itself logged when a breakpoint's hit is told after its thread has run on.
//
// Why: probe 180 showed that a hit can be told for a thread that has left the breakpoint: a real hit, of that same thread, told after the thread ran on (finding 179). It did
// not show who let the thread run. Two readings are left, and they differ in the program's own order of events:
//   A. the program was continued for real between the thread's sending of its hit and the telling of that hit: the debugger's side continued with the hit not yet told;
//   B. no continue lies between them: the runtime did not hold the thread after it had sent its hit.
// The runtime keeps a log of its own in memory (the stress log), with a line when a thread sends a hit (D::SendIPCEvent DB_IPCE_BREAKPOINT), when it asks for all threads to
// be brought to rest (D::SAT), when they are at rest (D::SC), when they are released at a continue (D::RART), and each time a thread comes back from waiting to running
// managed code while threads are being held (RareDisablePreemptiveGC, with the thread's state: 0x8 in it says "to be held for the debugger"). Each line has its thread.
//
// What: probe 180's program with 12 threads at one line, lap after lap, and six threads that notify the debugger; a breakpoint without a condition, so every hit is a stop.
// The program runs with the stress log on. At the first hit whose thread has left, the probe has the runtime write a dump of the program (dotnet-dump collect, which asks the
// runtime over its diagnostics channel), reads the stress log out of the dump (dotnet-dump analyze, dumplog), deletes the dump and keeps the log.
// It then says, from the log: whether a D::RART lies after the hit thread's last sending of a hit (reading A) or none does (reading B); which threads came back to managed
// code without the mark "to be held" once the threads had been marked; and the lines themselves.
//
// Seen 2026-12-31: on omega, macOS arm64, .NET 10.0.16, 11 of 1,500 sessions; on omega-ubuntu, Linux arm64, 3 of 300 on .NET 10.0.16 and 2 of 300 on .NET 11.0.1. Each is
// reading B, and in each the hit's thread alone came back without the mark, 5 to 35 times after its own sending (finding 179).
// The tool prints the log newest first and, on macOS, every time as 0: the order of the lines is what is read, not their times.
//
// Run from poc/drhook-engine: <dotnet-dump> <folder for the logs> [sessions on each runtime, 300] [sessions at once, 6] [laps, 40] [the runtimes, Minor,LatestMajor]
// dotnet-dump is Microsoft's tool: dotnet tool install dotnet-dump --tool-path <folder>. Its version 11.0.756701 does not read a dump of a program on .NET 11.0.1 on
// macOS arm64 ("Mach-O thread state exceeds its load command"): there the probe is run with `Minor` alone, the program on .NET 10. A Full dump of this program is 7 GB on
// macOS; it is deleted once the log is read, and kept when it cannot be read.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using SkyOmega.DrHook.Engine;

string source = Path.GetFullPath("180-crowd-target.cs");
string[] text = File.ReadAllLines(source);
if (args.Length < 2) { Console.WriteLine("RESULT(2): give the path of dotnet-dump and a folder for the logs"); return 2; }
if (args[0] != "one")
{
    string dumpTool = Path.GetFullPath(args[0]), folder = Path.GetFullPath(args[1]);
    Directory.CreateDirectory(folder);
    int runs = args.Length > 2 ? int.Parse(args[2]) : 300, atOnce = args.Length > 3 ? int.Parse(args[3]) : 6, lapsOfEach = args.Length > 4 ? int.Parse(args[4]) : 40;
    using Process build = Process.Start(new ProcessStartInfo("dotnet", ["build", source, "-c", "Debug", "-v:m"]) { RedirectStandardOutput = true, UseShellExecute = false })!;
    string output = build.StandardOutput.ReadToEnd();
    build.WaitForExit();
    Match built = Regex.Match(output, @"-> (.+\.dll)\s*$", RegexOptions.Multiline);
    if (!built.Success) { Console.WriteLine($"the target did not build:\n{output}"); return 2; }
    string dll = built.Groups[1].Value;
    int caught = 0;
    foreach (string runtime in args.Length > 5 ? args[5].Split(',') : ["Minor", "LatestMajor"])
    {
        var answers = new string[runs];
        var codes = new int[runs];
        Parallel.For(0, runs, new ParallelOptions { MaxDegreeOfParallelism = atOnce }, i =>
        {
            using Process run = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["one", dll, runtime, lapsOfEach.ToString(), dumpTool, folder]) { RedirectStandardOutput = true, UseShellExecute = false })!;
            answers[i] = run.StandardOutput.ReadToEnd();
            run.WaitForExit();
            codes[i] = run.ExitCode;
        });
        Console.WriteLine($"  {runtime}: {codes.Count(c => c == 0)} of {runs} sessions without such a hit, {codes.Count(c => c == 1)} with one, {codes.Count(c => c > 1)} that did not run");
        foreach (int i in Enumerable.Range(0, runs).Where(i => codes[i] != 0)) Console.Write(answers[i]);
        caught += codes.Count(c => c == 1);
    }
    Console.WriteLine(caught == 0 ? "RESULT(0): no hit was told for a thread that had left, so nothing was read" : $"RESULT(1): {caught} such hits, each with what the runtime logged: see above");
    return caught == 0 ? 0 : 1;
}

(string target, string rollForward, string laps, string tool, string logs) = (args[1], args[2], args[3], args[4], args[5]);
new Thread(() => { Thread.Sleep(TimeSpan.FromMinutes(8)); Console.WriteLine($"    RESULT(3): {rollForward} not done in time"); Console.Out.Flush(); Environment.Exit(3); }) { IsBackground = true }.Start();
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(
    Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
var quiet = new Quiet();
// The stress log: the debugger's lines (LF_CORDB, 0x200) and the lines of threads changing mode and being suspended (LF_SYNC, 0x40), up to level 8; 1 MiB a thread.
DebugSession session = DebugSession.Launch(dotnetHost, ["exec", target, laps, "notify"], Path.GetDirectoryName(target), quiet, entryModule: "180-crowd-target", env: new Dictionary<string, string>
{
    ["DOTNET_ROLL_FORWARD"] = rollForward, ["DOTNET_StressLog"] = "1", ["DOTNET_LogFacility"] = "0x240", ["DOTNET_LogLevel"] = "8", ["DOTNET_StressLogSize"] = "100000", ["DOTNET_TotalStressLogSize"] = "8000000",
});
if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.EntryModuleLoaded) { Console.WriteLine("    RESULT(2): no first stop"); return 2; }
string version = Regex.Match(session.EnumerateModules().First(m => m.Contains("System.Private.CoreLib", StringComparison.Ordinal)), @"\d+\.\d+\.\d+").Value;
session.SetBreakpointAtLine(source, Array.FindIndex(text, l => l.EndsWith("// burst 1", StringComparison.Ordinal)) + 1);
int hit = 0;
var lastHits = new Queue<string>();
while (true)
{
    session.Resume();
    StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(60));
    if (stop is null) { Console.WriteLine($"    RESULT(2): .NET {version} no stop in 60 s after {hit} hits"); session.Dispose(); return 2; }
    if (stop.Reason == StopReason.ProcessExited) { session.Dispose(); return 0; }
    if (stop.Reason != StopReason.Breakpoint) { Console.WriteLine($"    RESULT(2): .NET {version} a {stop.Reason} stop after {hit} hits"); session.Dispose(); return 2; }
    hit++;
    int thread = session.StoppedThreadId ?? 0;
    lastHits.Enqueue($"{hit}:{thread:x}{(stop.Detail is null ? "" : "!")}");
    if (lastHits.Count > 30) lastHits.Dequeue();
    if (stop.Detail is null) continue;

    // A hit whose thread has left. The program stands still; the runtime writes the dump from a thread of its own that the debugger does not hold.
    IReadOnlyList<string> stack = session.GetStackFrames();
    string name = $"{rollForward}-{session.ProcessId}";
    string dump = Path.Combine(logs, $"{name}.dmp"), log = Path.Combine(logs, $"{name}-stresslog.txt");
    using (Process collect = Process.Start(new ProcessStartInfo(tool, ["collect", "-p", session.ProcessId.ToString(CultureInfo.InvariantCulture), "--type", "Full", "-o", dump]) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!)
    {
        collect.StandardOutput.ReadToEnd();
        collect.WaitForExit();
    }
    session.Dispose();
    if (!File.Exists(dump)) { Console.WriteLine($"    RESULT(2): .NET {version} hit {hit} of thread {thread:x} had left, but no dump was written"); return 2; }
    string analysis;
    using (Process analyze = Process.Start(new ProcessStartInfo(tool, ["analyze", dump, "-c", $"dumplog {log}", "-c", "exit"]) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!)
    {
        analysis = analyze.StandardOutput.ReadToEnd() + analyze.StandardError.ReadToEnd();
        analyze.WaitForExit();
    }
    if (!File.Exists(log)) { Console.WriteLine($"    RESULT(2): .NET {version} hit {hit} of thread {thread:x} had left, but the log was not read from the dump {dump}, which is kept: {analysis.ReplaceLineEndings(" | ")}"); return 2; }
    File.Delete(dump);

    // A line of the log: the thread in hex, a time, the facility, the message. Newest first in the file: turned here, so that the order is the program's.
    var lines = File.ReadAllLines(log).Select(l => Regex.Match(l, @"^\s*([0-9a-f]+)\s+\d+\.\d+\s+`\S+\s+(.*)$")).Where(m => m.Success)
        .Select(m => (Thread: m.Groups[1].Value, Says: m.Groups[2].Value.Trim())).Reverse().ToList();
    string own = thread.ToString("x", CultureInfo.InvariantCulture);
    int sent = lines.FindLastIndex(l => l.Thread == own && l.Says.Contains("DB_IPCE_BREAKPOINT", StringComparison.Ordinal));
    Console.WriteLine($"    .NET {version}: hit {hit} of thread {own} had left, it is in {(stack.Count == 0 ? "no frame" : stack[0])}; the last hits told (hit:thread, ! for one that had left): {string.Join(" ", lastHits)}");
    if (sent < 0) { Console.WriteLine($"      the log: {log}, {lines.Count} lines; it has no sending of a hit by thread {own}: NOT READ"); return 1; }
    int released = lines.Skip(sent).Count(l => l.Says.Contains("D::RART", StringComparison.Ordinal));
    // The asking for all threads to rest that was under way when the thread sent its hit: the last D::TART before the sending, or the thread's own right after it.
    int trap = lines.FindLastIndex(sent, l => l.Says.Contains("D::TART", StringComparison.Ordinal));
    int before = lines.FindLastIndex(sent, l => l.Says.Contains("D::RART", StringComparison.Ordinal));
    if (trap < before) trap = lines.FindIndex(sent, l => l.Says.Contains("D::TART", StringComparison.Ordinal));
    // Each time a thread comes back to managed code while a stop is under way, the runtime logs its state: 0x8 in it is TS_DebugSuspendPending, "to be held for the
    // debugger". The threads are marked one by one under the thread store lock, and a thread needs that lock to send a hit: so the marking has ended at the first hit
    // sent after the D::TART. From there on every thread that comes back should have the mark.
    int marked = trap < 0 ? -1 : lines.FindIndex(trap, l => l.Says.Contains("DB_IPCE_BREAKPOINT", StringComparison.Ordinal));
    var returns = marked < 0 ? [] : lines.Skip(marked).Select(l => (l.Thread, State: Regex.Match(l.Says, @"Thread state = ([0-9a-f]+)"))).Where(r => r.State.Success)
        .Select(r => (r.Thread, Marked: (int.Parse(r.State.Groups[1].Value, NumberStyles.HexNumber) & 0x8) != 0)).ToList();
    int ownAfterSending = lines.Skip(sent).Count(l => l.Thread == own && Regex.Match(l.Says, @"Thread state = ([0-9a-f]+)") is { Success: true } m && (int.Parse(m.Groups[1].Value, NumberStyles.HexNumber) & 0x8) == 0);
    int atRest = lines.FindIndex(Math.Max(trap, 0), l => l.Says.Contains("D::SC:", StringComparison.Ordinal));
    int afterRest = atRest < 0 ? 0 : lines.Skip(atRest).Count(l => l.Thread == own && l.Says.Contains("RareDisablePreemptiveGC: entering", StringComparison.Ordinal));
    Console.WriteLine($"      the log: {log}, {lines.Count} lines");
    Console.WriteLine($"      after thread {own} last sent a hit, all threads were released (D::RART) {released} times: {(released > 0 ? "A, the program was continued between the sending and the telling" : "B, no continue lies between them")}");
    Console.WriteLine($"      all threads were asked to rest by thread {(trap < 0 ? "?" : lines[trap].Thread)} (D::TART). Once the marking had ended, threads came back to managed code without the mark \"to be held\" (0x8): {(returns.Count == 0 ? "NOT READ" : string.Join(", ", returns.Where(r => !r.Marked).GroupBy(r => r.Thread).Select(g => $"thread {g.Key} {g.Count()} times").DefaultIfEmpty("none")))}; with the mark: {returns.Where(r => r.Marked).Select(r => r.Thread).Distinct().Count()} threads");
    Console.WriteLine($"      thread {own} came back without the mark {ownAfterSending} times after its own sending, {afterRest} times after the runtime had said that all threads were at rest (D::SC)");
    Console.WriteLine($"      what the runtime logged since the release before that, oldest first: the debugger's lines of every thread, and every line of thread {own} (>>)");
    var shown = lines.Skip(Math.Max(before, 0)).Where(l => l.Thread == own || l.Says.StartsWith("D::", StringComparison.Ordinal) || l.Says.StartsWith("DRCT::", StringComparison.Ordinal))
        .Select(l => $"{(l.Thread == own ? ">>" : "  ")} {l.Thread,-8} {l.Says}").ToList();
    for (int i = 0; i < shown.Count; )
    {
        // The thread's coming back and going on, again and again, is shown once with its count.
        int pairs = 0;
        while (i + 2 * pairs + 1 < shown.Count && shown[i + 2 * pairs] == shown[i] && shown[i].Contains("entering", StringComparison.Ordinal) && shown[i + 2 * pairs + 1].Contains("leaving", StringComparison.Ordinal)) pairs++;
        Console.WriteLine(pairs > 1 ? $"        {shown[i]}, and leaving: {pairs} times" : $"        {shown[i]}");
        i += pairs > 1 ? 2 * pairs : 1;
    }
    return 1;
}

sealed class Quiet : IDebugEventSink
{
    public void OnEvent(string name) { }
}
