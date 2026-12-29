#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 173 — on Windows arm64, does a program of 30 threads come to its end when one of them is stepped, or a breakpoint's condition is judged on all of them?
//
// Why: probe 170 on omega-windows, 2026-12-28, on develop 16b08f16 and on the prototypes alike. In its scenarios of 30 plain threads, with no evaluation, (1) the program gave no
// event any more after another thread's stop at a step's guard was declined, and the step never ended; (2) the session stopped for an unhandled exception on a thread with no frame,
// and the program did not come to its end. Neither came on omega or omega-ubuntu.
//
// What: 30 threads run one method 4 laps each. A breakpoint at the method's first line is hit once and cleared. Then, each way in a debugger of its own:
//   steps        the thread that stopped is stepped over until it leaves the method, as DrHook steps on Windows arm64. Until 2026-12-29 that was .NET's step
//                with guards beside it (ADR-021); since then it is a step made of breakpoints alone (ADR-024)
//   unguarded    the same steps with .NET's own step alone: the probe puts the engine's NoStepBreakpoints in the session
//   breakpoints  no step: a breakpoint at every line of the method whose condition, `which == 1000`, reads an argument and is never true
//   own          the same thread is taken through the method with no step of .NET's: a breakpoint at every line whose condition is true of that thread alone, and the
//                program is let run from each stop to the next. Every other thread's hit is a stop that is declined.
// And in a second program, whose threads each call a method of the program's own that sleeps, with DrHook as it is, the thread brought to each place by such breakpoints:
//   into         the thread is stepped into the call at each lap, and nothing else is stepped
//   out          the thread is stepped out of the called method at each lap, while it sleeps there and the other threads come back to the same place.
//                Since 2026-12-29 that step too is made of a breakpoint
//   madeinto     as into, and
//   madeout      as out, with the step made of breakpoints on every platform: the probe puts the engine's BreakpointStep in the session
//   rests        no step: in that second program, 100 laps a thread, a breakpoint at the called method's first line whose condition, `which == 1000`,
//                is never true. Each of its 3,000 hits is judged on the thread that hit, which then sleeps in that method. On 2026-12-29 one step out
//                of 3,500 on omega-windows was answered with a condition-error stop on a thread whose top frame was not the method's: if a hit is
//                told for a thread that has gone on, its condition cannot be read there, and this way shows it without any step
// A run is right when the program says "30 done" and its end is seen. Otherwise the probe tells what it met: at an exception stop the exception's type and the thread's frames;
// when no stop comes in 20 s, whether the program lives and works, and what a pause shows of its threads. A dump of the program is asked for first (up to 4 in the folder given),
// and the program is started so that .NET writes one itself at a fatal error.
// First run, 2026-12-28 on omega-windows, develop 16b08f16, with the ways plain, condition (one such breakpoint), steps, both: wrong in 0, 0, 2 and 1 of 24 runs, each time
// "Fatal error. Internal CLR error. (0x80131506)" from the program, all three on .NET 11.0.1.
// Hypothesis: all the ways are right in every run. If `unguarded` goes wrong, .NET's step among threads is enough for the fault; if `breakpoints` does, many declined hits are;
// if `own` does, a thread that stops at every line among them is, and a step made of breakpoints is no way around the fault.
//
// Run from poc/drhook-engine: dotnet run 173-does-the-program-survive.cs [rounds] [folder for dumps] [ways, with commas between]

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using SkyOmega.DrHook.Engine;

string[] second = ["into", "out", "madeinto", "madeout"];
string Source(string way) => Path.GetFullPath(second.Contains(way) || way == "rests" ? "173-calls-target.cs" : "173-threads-target.cs");
string[] ways = args.Length == 3 ? args[2].Split(',') : ["steps", "unguarded", "breakpoints", "own"];
if (args.Length < 4)
{
    var built = new Dictionary<string, string>();
    foreach (string program in ways.Select(Source).Distinct())
    {
        using Process build = Process.Start(new ProcessStartInfo("dotnet", ["build", program, "-c", "Debug", "-v:m"]) { RedirectStandardOutput = true, UseShellExecute = false })!;
        string output = build.StandardOutput.ReadToEnd();
        build.WaitForExit();
        Match dll = Regex.Match(output, @"-> (.+\.dll)\s*$", RegexOptions.Multiline);
        if (!dll.Success) { Console.WriteLine($"the target did not build:\n{output}"); return 2; }
        built[program] = dll.Groups[1].Value;
    }
    string dumps = Path.GetFullPath(args.Length > 1 ? args[1] : Path.Combine(Path.GetTempPath(), "probe-173-dumps"));
    Directory.CreateDirectory(dumps);
    var wrong = new Dictionary<string, int>();
    var took = ways.ToDictionary(w => w, _ => new List<long>()); // of the right runs, in ms
    int rounds = args.Length > 0 ? int.Parse(args[0]) : 10;
    for (int round = 0; round < rounds; round++)
        foreach (string runtime in (string[])["Minor", "LatestMajor"])
            foreach (string way in ways)
            {
                var watch = Stopwatch.StartNew();
                using Process run = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, [built[Source(way)], runtime, way, dumps]) { RedirectStandardOutput = true, UseShellExecute = false })!;
                string answer = run.StandardOutput.ReadToEnd();
                run.WaitForExit();
                if (run.ExitCode == 0) took[way].Add(watch.ElapsedMilliseconds);
                if (run.ExitCode != 0 || round == 0) Console.Write(answer); // the first round is shown whole: how many steps a run takes
                if (run.ExitCode != 0) wrong[way] = wrong.GetValueOrDefault(way) + 1;
            }
    Console.WriteLine($"RESULT({(wrong.Count == 0 ? 0 : 1)}): of {rounds * 2} runs each, wrong: {string.Join(", ", ways.Select(w => $"{w} {wrong.GetValueOrDefault(w)}"))}");
    Console.WriteLine($"a right run took, median: {string.Join(", ", ways.Where(w => took[w].Count > 0).Select(w => $"{w} {took[w].Order().ElementAt(took[w].Count / 2)} ms"))}");
    return wrong.Count == 0 ? 0 : 1;
}

(string target, string rollForward, string what, string dumpFolder) = (args[0], args[1], args[2], args[3]);
new Thread(() => { Thread.Sleep(TimeSpan.FromMinutes(3)); Console.WriteLine($"  RESULT(3): {rollForward} {what} not done in 3 minutes"); Console.Out.Flush(); Environment.Exit(3); }) { IsBackground = true }.Start();
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(
    Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
string source = Source(what);
string[] text = File.ReadAllLines(source);
int LineOf(string place) => Array.FindIndex(text, l => l.EndsWith($"// {place}", StringComparison.Ordinal)) + 1;
var quiet = new Quiet();
DebugSession session = DebugSession.Launch(dotnetHost, ["exec", target, "30", what == "rests" ? "100" : "4"], Path.GetDirectoryName(target), quiet, entryModule: Path.GetFileNameWithoutExtension(source),
    env: new Dictionary<string, string>
    {
        ["DOTNET_ROLL_FORWARD"] = rollForward, ["DOTNET_DbgEnableMiniDump"] = "1", ["DOTNET_DbgMiniDumpType"] = "2",
        ["DOTNET_DbgMiniDumpName"] = Path.Combine(dumpFolder, $"173-fatal-{what}-{rollForward}-%p.dmp"), ["DOTNET_CreateDumpDiagnostics"] = "1",
    });
if (what is "madeinto" or "madeout")
    typeof(DebugSession).GetField("_stepBreakpoints", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
        .SetValue(session, typeof(DebugSession).GetMethod("BreakpointStepOfThis", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(session, null));
if (what == "unguarded")
    typeof(DebugSession).GetField("_stepBreakpoints", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
        .SetValue(session, Activator.CreateInstance(typeof(DebugSession).Assembly.GetType("SkyOmega.DrHook.Engine.NoStepBreakpoints")!));
if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.EntryModuleLoaded) { Console.WriteLine($"  RESULT(2): {what}, no first stop"); return 2; }
string version = Regex.Match(session.EnumerateModules().First(m => m.Contains("System.Private.CoreLib", StringComparison.Ordinal)), @"\d+\.\d+\.\d+").Value;
int pid = session.ProcessId;
session.SetBreakpointAtLine(source, LineOf("first"));
session.Resume();
if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.Breakpoint) { Console.WriteLine($"  RESULT(2): {what}, the first line was not reached"); return 2; }
session.ClearBreakpoints();
int never = 0;
if (what == "breakpoints")
    for (int line = LineOf("first"); line <= LineOf("last"); line++)
        if (session.SetBreakpointAtLine(source, line, session.Compile(new BreakpointPolicySpec(Condition: "which == 1000"))) > 0) never++;

if (what == "rests" && session.SetBreakpointAtLine(source, LineOf("inside"), session.Compile(new BreakpointPolicySpec(Condition: "which == 1000"))) > 0) never++;

var met = new List<string>();
string Dump(string why)
{
    if (!OperatingSystem.IsWindows()) return "no dump: only on Windows";
    if (Directory.GetFiles(dumpFolder, "*.dmp").Length >= 3) return "no dump: three are kept already";
    string file = Path.Combine(dumpFolder, $"173-{why}-{what}-{version}-{pid}.dmp");
    // createdump takes no process id on Windows any more ("The pid argument is no longer supported", .NET 11.0.1), and .NET wrote no dump of its own at the fatal error.
    try
    {
        using Process p = Process.GetProcessById(pid);
        using FileStream to = File.Create(file);
        const uint WithFullMemory = 0x2, WithHandleData = 0x4, WithUnloadedModules = 0x20, WithThreadInfo = 0x1000;
        return Dbghelp.MiniDumpWriteDump(p.Handle, (uint)pid, to.SafeFileHandle, WithFullMemory | WithHandleData | WithUnloadedModules | WithThreadInfo, 0, 0, 0)
            ? $"dump {file}" : $"no dump: MiniDumpWriteDump error 0x{Marshal.GetLastWin32Error():X}";
    }
    catch (Exception e) { return $"no dump: {e.GetType().Name} {e.Message}"; }
}
// What the program is doing, seen from outside: whether it lives, and the processor time it used in a second.
string Alive()
{
    try
    {
        using Process p = Process.GetProcessById(pid);
        TimeSpan before = p.TotalProcessorTime;
        Thread.Sleep(1000); // one second of the program's work is what is measured
        p.Refresh();
        return $"the program lives, {p.Threads.Count} threads, {(p.TotalProcessorTime - before).TotalMilliseconds:F0} ms of processor time in 1 s";
    }
    catch (ArgumentException) { return "the program is gone"; }
    catch (InvalidOperationException) { return "the program is gone"; }
}
string Threads()
{
    ThreadsAtStop all = session.GetThreads();
    return $"{all.Threads.Count} threads with code, {all.WithoutManagedCode} without: " + string.Join(" | ", all.Threads.Select(t => $"{t.Id}: {string.Join(" < ", t.Frames.Take(3).Select(f => f.Display))}"));
}
// A stop that is not the program's end: told, examined, and the program goes on. Null: no stop in 20 s.
bool ended = false;
void Examine(StopInfo? stop, string during)
{
    if (stop is null)
    {
        met.Add($"no stop in 20 s {during}: {Alive()}; {Dump("silent")}");
        try
        {
            session.Pause();
            StopInfo? paused = session.WaitForStop(TimeSpan.FromSeconds(10));
            met.Add(paused is null ? "a pause got no answer in 10 s" : $"a pause was answered with {paused.Reason}: {(paused.EndsSession ? "" : Threads())}");
            if (paused is null || paused.EndsSession) ended = true;
        }
        catch (Exception e) { met.Add($"the pause threw {e.GetType().Name}: {e.Message}"); ended = true; }
        return;
    }
    if (stop.EndsSession) { ended = true; if (stop.Reason != StopReason.ProcessExited) met.Add($"{stop.Reason} {stop.Detail}"); return; }
    if (stop.Reason == StopReason.Exception)
    {
        met.Add($"{stop.ExceptionKind} exception {during}: {session.GetCurrentExceptionTypeName() ?? "no type"}; frames: {string.Join(" < ", session.GetStackFrames().Take(6))}; {Dump("throws")}; {Threads()}");
        return;
    }
    met.Add($"{stop.Reason} {during} at {session.GetStackFrames().FirstOrDefault() ?? "no frame"}{(stop.Reason == StopReason.ConditionError ? $": \"{stop.Detail}\"; on thread {session.StoppedThreadId}; frames: {string.Join(" < ", session.GetStackFrames().Take(6))}; {Threads()}" : "")}");
}

int steps = 0;
if (what == "own")
{
    object mine = session.GetArguments().First(a => a.Name == "which").RawValue!;
    for (int line = LineOf("first"); line <= LineOf("last"); line++)
        if (session.SetBreakpointAtLine(source, line, session.Compile(new BreakpointPolicySpec(Condition: $"which == {mine}"))) > 0) never++;
    while (steps < 40 && !ended)
    {
        session.Resume();
        StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(20));
        if (stop?.Reason == StopReason.Breakpoint && (session.GetStackFrames().FirstOrDefault() ?? "").Contains("OnAThread", StringComparison.Ordinal)) { steps++; continue; }
        Examine(stop, $"after stop {steps}");
        break;
    }
}
if (second.Contains(what))
{
    object mine = session.GetArguments().First(a => a.Name == "which").RawValue!;
    BreakpointPolicy OfMine() => session.Compile(new BreakpointPolicySpec(Condition: $"which == {mine}"));
    bool into = what is "into" or "madeinto";
    string from = into ? "call" : "inside";
    if (session.SetBreakpointAtLine(source, LineOf(from), OfMine()) > 0) never++;
    while (steps < 40 && !ended)
    {
        session.Resume();
        StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(20));
        if (stop?.Reason != StopReason.Breakpoint) { Examine(stop, $"after step {steps}"); break; }
        if (into) session.StepInto(); else session.StepOut();
        stop = session.WaitForStop(TimeSpan.FromSeconds(20));
        if (stop?.Reason != StopReason.Step) { Examine(stop, $"at step {steps + 1}"); break; }
        string at = session.GetStackFrames().FirstOrDefault() ?? "";
        if (at.Contains(into ? "Rest" : "OnAThread", StringComparison.Ordinal)) { steps++; continue; }
        met.Add($"step {steps + 1} ended at {at}");
        break;
    }
}
if (what is "steps" or "unguarded")
    for (; steps < 40 && !ended; steps++)
    {
        session.StepOver();
        StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(20));
        if (stop?.Reason == StopReason.Step && (session.GetStackFrames().FirstOrDefault() ?? "").Contains("OnAThread", StringComparison.Ordinal)) continue;
        if (stop?.Reason == StopReason.Step) break; // it has left the method
        Examine(stop, $"at step {steps + 1}");
        if (stop is null) break;
    }
for (int stops = 0; !ended && stops < 10; stops++)
{
    session.Resume();
    Examine(session.WaitForStop(TimeSpan.FromSeconds(20)), "while the program runs");
}
string said = string.Concat(quiet.Output).Trim();
if (!said.Contains("30 done", StringComparison.Ordinal)) met.Add($"the program said \"{said}\"");
if (session.End is null) met.Add("its end was not seen");
if (!quiet.Anomalies.IsEmpty) met.Add($"anomalies: {string.Join("; ", quiet.Anomalies.Distinct())}");
bool right = met.Count == 0;
Console.WriteLine($"  .NET {version,-7} {(right ? "right" : "WRONG")}  {what,-11} {steps} steps, {never} breakpoints{(right ? "" : ": " + string.Join("; ", met))}");
Console.Out.Flush();
session.Dispose();
return right ? 0 : 1;

sealed class Quiet : IDebugEventSink
{
    public readonly System.Collections.Concurrent.ConcurrentQueue<string> Anomalies = new();
    public readonly System.Collections.Concurrent.ConcurrentQueue<string> Output = new();
    public void OnEvent(string name) { }
    public void OnConsoleOutput(ConsoleOutputRecord record) => Output.Enqueue(record.Text);
    public void OnAnomaly(EngineAnomaly anomaly) => Anomalies.Enqueue($"{anomaly.Kind} {anomaly.Operation} {anomaly.Observed}");
}

static class Dbghelp
{
    [DllImport("dbghelp.dll", SetLastError = true)]
    public static extern bool MiniDumpWriteDump(nint process, uint processId, Microsoft.Win32.SafeHandles.SafeFileHandle file, uint dumpType, nint exception, nint userStream, nint callback);
}
