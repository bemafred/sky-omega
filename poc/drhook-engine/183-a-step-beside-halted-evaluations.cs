#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false
#:property AssemblyName=DrHook.Engine.IntegrationTests

// Probe 183: a step beside evaluations that are each halted at once. Does it end, and if a call does not return, which one?
//
// DrHook's test of it (EvaluationRunsAloneTest, the rows "each evaluation halted at once") met its limit of 120 s on GitHub's Windows
// arm64 runner the first time it ran there (Build and test 52989088502, 2026-12-31), and said nothing more: Windows has no hang watcher
// in that workflow. The run before it had lost a step there with no end told in 60 s (52976365835). On omega-windows, the same
// processor kind with as many cores, the rows passed 30 of 30 alone, 8 of 8 bound to one core, and in the whole suite.
//
// The sequence is the test's. The flawed target runs 8 threads of 400 laps; a breakpoint in the lap has a condition that calls a
// getter and is never true; the main thread stops at its own breakpoint, steps over one statement, and then over the statement that
// waits for 16 passes of the others. Every evaluation of the condition is given no time alone (DebugSession.EvaluationsRunAloneFor),
// so the session halts the target at each one and lets the other threads run beside it (ADR-023), as a machine does of itself where
// an evaluation is given no 200 ms. Each round is a session of its own in this one process, as the tests of a suite are, with .NET's
// step and with the step made of breakpoints (ADR-024; on Windows arm64 both are that one). The targets of one run are on one .NET:
// a process that debugs is bound to the version of its first target (finding 86).
//
// Hypothesis: both steps end at their statements in every round. Falsified by a step that ends elsewhere, by a step with no end in
// 30 s (the probe then halts the target and prints where each thread stands, with what the session told and its anomalies), or by a
// call that does not return: when a step of the probe outlives 60 s, a watchdog prints its name with this process's managed stacks
// (EventPipe, through DrHook's StackInspector on its own pid) and ends this process with exit code 3. A hit told after its thread
// had run on (finding 179) leaves a round without a verdict.
//
// Where a round goes wrong on Windows, the probe writes dumps into the folder it is given, of the first two such rounds: the target with its
// whole memory, as it stands, and this process, the debugger's side, with its threads' stacks alone (finding 180: which thread of the target
// keeps it from halting, and where .NET's Stop waits). A round goes wrong when a step tells no end, when the target does not halt for an
// evaluation, and when a call does not return.
//
// Arguments: [rounds of each case, 50] [the targets' DOTNET_ROLL_FORWARD: Minor for .NET 10, LatestMajor for the newest installed; Minor]
// [ms an evaluation runs alone, 0] [folder for the dumps; none] [s a step's end is waited for, 30]. Run from poc/drhook-engine, once for each .NET:
//   dotnet run --no-cache 183-a-step-beside-halted-evaluations.cs 50 Minor
//   dotnet run 183-a-step-beside-halted-evaluations.cs 50 LatestMajor
// Linux, macOS and Windows.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Engine.Diagnostics;

int rounds = args.Length > 0 ? int.Parse(args[0], CultureInfo.InvariantCulture) : 50;
string rollForward = args.Length > 1 ? args[1] : "Minor";
int aloneMs = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 0;
string? dumpFolder = args.Length > 3 && args[3] != "none" ? Path.GetFullPath(args[3]) : null;
int stepEndS = args.Length > 4 ? int.Parse(args[4], CultureInfo.InvariantCulture) : 30;
if (dumpFolder is not null) Directory.CreateDirectory(dumpFolder);
string project = Path.GetFullPath(Path.Combine("..", "..", "tests", "DrHook.Engine.IntegrationTargets.Flawed"));
string source = Path.Combine(project, "Program.cs");
if (!File.Exists(source)) { Console.WriteLine($"no target at {source}: run from poc/drhook-engine"); return 2; }
string[] lines = File.ReadAllLines(source);
int here = Array.FindIndex(lines, l => l.Contains("// LAP_HERE", StringComparison.Ordinal)) + 1;
int begins = Array.FindIndex(lines, l => l.Contains("// MAIN_BEGINS_HERE", StringComparison.Ordinal)) + 1;
int waits = Array.FindIndex(lines, l => l.Contains("// MAIN_WAITS_HERE", StringComparison.Ordinal)) + 1;
int after = Array.FindIndex(lines, l => l.Contains("// MAIN_AFTER_THE_WAIT", StringComparison.Ordinal)) + 1;
// <root>/shared/Microsoft.NETCore.App/<version>/ -> <root>/dotnet, the host of this process's own runtime.
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(
    Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");

var build = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
foreach (string a in new[] { "build", project, "-c", "Debug", "-v:m" }) build.ArgumentList.Add(a);
string? dll = null;
using (Process b = Process.Start(build)!)
{
    string output = b.StandardOutput.ReadToEnd();
    b.StandardError.ReadToEnd();
    b.WaitForExit();
    foreach (string line in output.Split('\n'))
    {
        int arrow = line.IndexOf("-> ", StringComparison.Ordinal);
        if (arrow >= 0 && line.TrimEnd().EndsWith("DrHookFlawedTarget.dll", StringComparison.OrdinalIgnoreCase)) dll = line[(arrow + 3)..].Trim();
    }
    if (dll is null) { Console.WriteLine($"the target did not build:\n{output}"); return 2; }
}
Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, .NET {Environment.Version}, {Environment.ProcessorCount} cores");
Console.WriteLine($"target: {dll} laps 8 400 main-waits; the lap's breakpoint at line {here}, the main thread's at {begins}; an evaluation runs alone for {aloneMs} ms; {rounds} rounds of each case");

var clock = Stopwatch.StartNew();
string doing = "start";
long doingSince = 0;
int targetPid = 0;
// The target as it stands, with its whole memory, and this process with its threads' stacks. Windows only: MiniDumpWriteDump (createdump takes no process id there, probe 173).
string Dump(string why)
{
    if (dumpFolder is null) return "no dump: no folder was given";
    if (!OperatingSystem.IsWindows()) return "no dump: only on Windows";
    if (Directory.GetFiles(dumpFolder, "183-target-*.dmp").Length >= 2) return "no dump: two rounds are kept already";
    int pid = Volatile.Read(ref targetPid);
    var said = new List<string>();
    const uint WithFullMemory = 0x2, WithHandleData = 0x4, WithUnloadedModules = 0x20, WithThreadInfo = 0x1000;
    foreach ((string side, int of, uint type) in new[] { ("target", pid, WithFullMemory | WithHandleData | WithUnloadedModules | WithThreadInfo), ("debugger", Environment.ProcessId, WithHandleData | WithUnloadedModules | WithThreadInfo) })
    {
        string file = Path.Combine(dumpFolder, $"183-{side}-{why}-{rollForward}-{pid}.dmp");
        try
        {
            using Process p = Process.GetProcessById(of);
            using FileStream to = File.Create(file);
            said.Add(Dbghelp.MiniDumpWriteDump(p.Handle, (uint)of, to.SafeFileHandle, type, 0, 0, 0)
                ? $"{file} ({new FileInfo(file).Length / (1024 * 1024)} MB)" : $"no dump of the {side}: MiniDumpWriteDump error 0x{Marshal.GetLastWin32Error():X}");
        }
        catch (Exception e) { said.Add($"no dump of the {side}: {e.GetType().Name} {e.Message}"); }
    }
    return "dumps: " + string.Join("; ", said);
}
void Doing(string name) { Volatile.Write(ref doingSince, clock.ElapsedMilliseconds); Volatile.Write(ref doing, name); }
new Thread(() =>
{
    while (true)
    {
        Thread.Sleep(200);
        long ranMs = clock.ElapsedMilliseconds - Volatile.Read(ref doingSince);
        if (ranMs < 60_000) continue;
        Console.WriteLine($"'{Volatile.Read(ref doing)}' has not returned in {ranMs} ms; this process's managed stacks, sampled for 1 s:");
        try
        {
            ObservationSnapshot snapshot = new StackInspector().CaptureAsync(Environment.ProcessId, 1000,
                "probe 183: where the call that did not return is", CancellationToken.None).GetAwaiter().GetResult();
            Console.WriteLine(snapshot.ToJson());
        }
        catch (Exception e) { Console.WriteLine($"the capture failed: {e.GetType().Name}: {e.Message}"); }
        Console.WriteLine(Dump("no-return"));
        Console.WriteLine($"RESULT(3): '{Volatile.Read(ref doing)}' has not returned in {ranMs} ms");
        Console.Out.Flush();
        Environment.Exit(3);
    }
}) { IsBackground = true, Name = "watchdog" }.Start();

const string Ended = "both steps ended at their statements";
bool asExpected = true;
foreach (bool made in (bool[])[false, true])
{
    string name = $"targets with DOTNET_ROLL_FORWARD={rollForward}, {(made ? "the step made of breakpoints" : ".NET's step")}";
    var outcomes = new SortedDictionary<string, int>(StringComparer.Ordinal);
    long longestStepMs = 0, tellings = 0;
    for (int round = 1; round <= rounds; round++)
    {
        var anomalies = new BoundedAnomalySink(256);
        var env = new Dictionary<string, string> { ["DOTNET_ROLL_FORWARD"] = rollForward };
        // Finding 178: on Linux arm64 .NET 10.0.16 itself ends a debugged program now and then, unless tiered compilation is off.
        if (OperatingSystem.IsLinux() && RuntimeInformation.OSArchitecture == Architecture.Arm64 && rollForward == "Minor") env["DOTNET_TieredCompilation"] = "0";
        Doing($"{name}, round {round}: launch");
        long began = clock.ElapsedMilliseconds;
        DebugSession session = DebugSession.Launch(dotnetHost, new[] { dll, "laps", "8", "400", "main-waits" }, workingDirectory: null, sink: anomalies,
            entryModule: "DrHookFlawedTarget", env: env);
        Volatile.Write(ref targetPid, session.ProcessId);
        string? outcome = null;
        try
        {
            Doing($"{name}, round {round}: wait for the entry-module hold");
            StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(20));
            if (stop?.Reason != StopReason.EntryModuleLoaded) outcome = $"no entry-module hold: {stop?.Reason.ToString() ?? "no stop in 20 s"}";
            int breakpoint = 0;
            if (outcome is null)
            {
                Doing($"{name}, round {round}: set the breakpoints");
                if (made) session.StepByBreakpoints(step => step);
                session.EvaluationsRunAloneFor(TimeSpan.FromMilliseconds(aloneMs));
                breakpoint = session.SetBreakpointAtLine(source, here, session.Compile(new BreakpointPolicySpec(Condition: "work.Number < 0")));
                session.SetBreakpointAtLine(source, begins);
                Doing($"{name}, round {round}: resume");
                session.Resume();
                Doing($"{name}, round {round}: wait for the main thread's breakpoint");
                stop = session.WaitForStop(TimeSpan.FromSeconds(30));
                if (stop?.Reason != StopReason.Breakpoint) outcome = $"the main thread's breakpoint: {stop?.Reason.ToString() ?? "no stop in 30 s"} {stop?.Detail}";
                else if (stop.Detail is not null) outcome = "no verdict: the main thread's hit was told after it had run on (finding 179)";
            }
            if (outcome is null)
            {
                int hitsBefore = session.GetBreakpointHits(breakpoint);
                foreach ((string which, int line) in ((string, int)[])[("first", waits), ("second", after)])
                {
                    Doing($"{name}, round {round}: the {which} step over");
                    long stepBegan = clock.ElapsedMilliseconds;
                    session.StepOver();
                    Doing($"{name}, round {round}: wait for the {which} step's end");
                    stop = session.WaitForStop(TimeSpan.FromSeconds(stepEndS));
                    if (stop is null)
                    {
                        // The target is dumped as it stands, then halted, and says where each of its threads stands.
                        int hits = session.GetBreakpointHits(breakpoint) - hitsBefore;
                        string passedOver = string.Join(" | ", session.TakePassedOverStops()), othersRan = string.Join(" | ", session.TakeOthersRan());
                        Doing($"{name}, round {round}: dump, after the {which} step told no end");
                        Console.WriteLine($"  {name}, round {round}: {Dump("no-end")}");
                        // Finding 180: a thread that runs where there is no instruction keeps the target from halting, and a pause would wait for ever.
                        Doing($"{name}, round {round}: look for a thread at no instruction, after the {which} step told no end");
                        if (session.LookForAThreadAtNoInstruction() is { ThreadAtNoInstruction: { } thread })
                        {
                            Console.WriteLine($"  {name}, round {round}: the {which} step told no end in {stepEndS} s. Hits meanwhile: {hits}. Passed over: {passedOver}. Others ran: {othersRan}. {thread.Says}");
                            outcome = $"the {which} step told no end in {stepEndS} s, for a thread of the target runs where there is no instruction (finding 180)";
                            break;
                        }
                        Doing($"{name}, round {round}: pause, after the {which} step told no end");
                        session.Pause();
                        Doing($"{name}, round {round}: wait for the pause, after the {which} step told no end");
                        StopInfo? paused = session.WaitForStop(TimeSpan.FromSeconds(20));
                        Doing($"{name}, round {round}: read the threads, after the {which} step told no end");
                        string stands = paused is not { Reason: StopReason.Pause } ? $"it did not halt for a pause in 20 s: {paused?.Reason.ToString() ?? "no stop"} {paused?.Detail}"
                            : string.Join(" || ", session.GetThreads().Threads.Select(t => $"{t.Id} {t.Name}: {string.Join(" < ", t.Frames.Take(6).Select(f => f.Display))}"));
                        Console.WriteLine($"  {name}, round {round}: the {which} step told no end in {stepEndS} s. Hits meanwhile: {hits}. Passed over: {passedOver}. Others ran: {othersRan}. " +
                            $"Anomalies: {string.Join(" | ", anomalies.Peek().Anomalies.Select(a => $"{a.Kind} {a.Operation}: {a.Observed}"))}. The threads: {stands}");
                        outcome = $"the {which} step told no end in {stepEndS} s";
                        break;
                    }
                    longestStepMs = Math.Max(longestStepMs, clock.ElapsedMilliseconds - stepBegan);
                    if (stop is { Reason: StopReason.Breakpoint, Detail: not null }) { outcome = "no verdict: a lap's hit was told after its thread had run on (finding 179)"; break; }
                    if (stop is { Reason: StopReason.DebuggerLost, HaltNotAnswered: true })
                    {
                        // Finding 180: the target did not halt for an evaluation, and the session ended itself. The anomaly says whether the worker stood inside .NET's Stop.
                        Console.WriteLine($"  {name}, round {round}: the target did not halt for an evaluation during the {which} step. Hits meanwhile: {session.GetBreakpointHits(breakpoint) - hitsBefore}. {stop.Detail} " +
                            $"Anomalies: {string.Join(" | ", anomalies.Peek().Anomalies.Select(a => $"{a.Kind} {a.Operation}: {a.Observed}"))}");
                        Console.WriteLine($"  {name}, round {round}: {Dump("no-halt")}");
                        outcome = $"the target did not halt for an evaluation during the {which} step, and the session ended (finding 180)";
                        break;
                    }
                    if (stop.Reason != StopReason.Step) { outcome = $"the {which} step: a stop for {stop.Reason} {stop.Detail}"; break; }
                    string top = session.GetStackFrames()[0];
                    if (!top.Contains($"Program.cs:{line}", StringComparison.Ordinal)) { outcome = $"the {which} step ended at {top}, not at line {line}"; break; }
                }
                tellings += session.TakeOthersRan().Count;
                outcome ??= session.TakePassedOverStops() is { Count: > 0 } passed ? $"both steps ended, and stops were passed over: {string.Join(" | ", passed)}" : Ended;
            }
        }
        finally
        {
            Doing($"{name}, round {round}: dispose");
            session.Dispose();
        }
        outcomes[outcome!] = outcomes.GetValueOrDefault(outcome!) + 1;
        if (outcome != Ended) Console.WriteLine($"  {name}, round {round}, {clock.ElapsedMilliseconds - began} ms: {outcome}");
        if (outcome != Ended && !outcome!.StartsWith("no verdict", StringComparison.Ordinal)) asExpected = false;
    }
    Console.WriteLine($"{name}: {string.Join("; ", outcomes.Select(o => $"{o.Value} of {rounds} rounds: {o.Key}"))}. The longest step took {longestStepMs} ms; {tellings} tellings that the other threads ran.");
}
Doing("end");
Console.WriteLine(asExpected ? "RESULT(0): both steps ended at their statements in every round with a verdict" : "RESULT(1): see above");
return asExpected ? 0 : 1;

static class Dbghelp
{
    [DllImport("dbghelp.dll", SetLastError = true)]
    public static extern bool MiniDumpWriteDump(nint process, uint processId, Microsoft.Win32.SafeHandles.SafeFileHandle file, uint dumpType, nint exception, nint userStream, nint callback);
}
