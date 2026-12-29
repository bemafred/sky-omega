#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false
#:property AllowUnsafeBlocks=true

// Probe 160 — does a step over a deep recursion get lost on Windows arm64, once its guards are taken away?
//
// Why: CI 51982809389, Windows arm64: AStepOverADeepRecursion_PassesTheDeeperHits_AndEndsInItsOwnFrame had no stop within 60 s. ADR-021 rule 8:
// after 1,000 hits that are not the step's own its guards go, "a step lost after that is not caught", and the number was never measured on a
// machine that loses steps. The log does not tell a lost step from a slow one.
//
// What: the outermost of 400 calls is stepped over, with the session's own guards, again and again. A step with no stop within 20 s is
// looked at from outside: the target writes the turn it is in to a file, and one that reached a later turn ran past the step's end. Then it is
// paused. The first version asked by a breakpoint after a pause, and on the runner (51996906750) the pause had no answer in 20 s either.
// Hypothesis: on GitHub's Windows arm64 runner some steps are lost so, and on omega and omega-windows none.
// Falsified by: no step without a stop in some hundreds on the runner; or one whose target is still in the turn it was stepped in (slow).
// It was falsified (run 52050546660): 1 step of 226 had no stop, in the turn it was stepped in, on a full core, and no pause was answered.
//
// Second question: where is that target's thread? .NET passes over a patched instruction by running a copy of it, 4 bytes in a buffer, with the
// single-step flag (DebuggerPatchSkip, controller.cpp, v11.0.1). Its exception hook ignores any exception that is not a single step.
// Hypothesis: the flag was lost there. The thread ran on past the copy into bytes that are no code, and takes the same exception for ever.
// Falsified by: no exception of one address outside every module on the stack of the thread that uses the core.
// So a target that answers no pause is looked at from outside (Windows arm64): each busy thread's program counter, the exception records on its
// stack, and the bytes there.
//
// Since 2026-12-29 the guards are out of the engine (ADR-024, decision 11): on Windows arm64 the step this probe makes is made of breakpoints,
// elsewhere it is .NET's alone, and no step ends at a guard. What is told above was measured with them.
//
// Arguments: [seconds] (default 45) [how many at the same time] (default 1). Run from poc/drhook-engine.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using SkyOmega.DrHook.Engine;

int seconds = args.Length > 0 ? int.Parse(args[0], CultureInfo.InvariantCulture) : 45;
string source = Path.GetFullPath("160-deep-recursion-target.cs");
if (!File.Exists(source)) { Console.WriteLine($"no target at {source}: run from poc/drhook-engine"); return 2; }
string[] lines = File.ReadAllLines(source);
int turnLine = Array.FindIndex(lines, l => l.EndsWith("// TURN", StringComparison.Ordinal)) + 1, callLine = Array.FindIndex(lines, l => l.EndsWith("// CALL", StringComparison.Ordinal)) + 1,
    returnLine = Array.FindIndex(lines, l => l.EndsWith("// RETURN", StringComparison.Ordinal)) + 1;
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(
    Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, .NET {Environment.Version}, {Environment.ProcessorCount} cores");
new Thread(() => { Thread.Sleep(TimeSpan.FromSeconds(seconds + 120)); Console.WriteLine("RESULT(3): not done in time"); Console.Out.Flush(); Environment.Exit(3); }) { IsBackground = true, Name = "watchdog" }.Start();

string? dll = args.Length > 2 ? args[2] : null;
if (dll is null)
using (Process b = Process.Start(new ProcessStartInfo("dotnet", ["build", source, "-c", "Debug", "-v:m"]) { RedirectStandardOutput = true, UseShellExecute = false })!)
{
    string output = b.StandardOutput.ReadToEnd();
    b.WaitForExit();
    foreach (string line in output.Split('\n'))
        if (line.IndexOf("-> ", StringComparison.Ordinal) is >= 0 and int arrow && line.TrimEnd().EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) dll = line[(arrow + 3)..].Trim();
    if (dll is null) { Console.WriteLine($"the target did not build:\n{output}"); return 2; }
}

// Several at the same time, each a debugger process of its own with its own target.
if (args.Length == 2 && int.Parse(args[1], CultureInfo.InvariantCulture) is > 1 and int many)
{
    Process[] each = [.. Enumerable.Range(1, many).Select(_ => Process.Start(new ProcessStartInfo(Environment.ProcessPath!, [args[0], "1", dll]) { UseShellExecute = false })!)];
    foreach (Process one in each) one.WaitForExit();
    Console.WriteLine($"exit codes: {string.Join(" ", each.Select(e => e.ExitCode))}");
    return each.Max(e => e.ExitCode);
}

int own = 0, elsewhere = 0, lost = 0, slow = 0, sessions = 0;
var took = new List<double>();
string told = Path.Combine(Path.GetTempPath(), $"probe-160-turn-{Environment.ProcessId}");
var ran = Stopwatch.StartNew();
while (ran.Elapsed.TotalSeconds < seconds)
{
    sessions++;
    var sink = new Counting();
    DebugSession session = DebugSession.Launch(dotnetHost, ["exec", dll, told], Path.GetDirectoryName(dll), sink, entryModule: "160-deep-recursion-target");
    int pid = session.ProcessId;
    try
    {
        if (session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason != StopReason.EntryModuleLoaded) { Console.WriteLine("no first stop"); continue; }
        while (ran.Elapsed.TotalSeconds < seconds)
        {
            int turn = session.SetBreakpointAtLine(source, turnLine);
            session.Resume();
            if (session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason != StopReason.Breakpoint) { Console.WriteLine("no turn"); break; }
            session.RemoveBreakpoint(turn);
            session.StepOver(); // past the line, so that `now` has this turn's number
            session.WaitForStop(TimeSpan.FromSeconds(20));
            long stepped = Convert.ToInt64(session.GetLocals().First(l => l.Name == "now").RawValue, CultureInfo.InvariantCulture);
            int call = session.SetBreakpointAtLine(source, callLine);
            session.Resume();
            if (session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason != StopReason.Breakpoint) { Console.WriteLine("no call"); break; }
            session.RemoveBreakpoint(call);
            int depth = session.GetStackFrames().Count;

            long at = Stopwatch.GetTimestamp();
            session.StepOver();
            StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(20));
            took.Add(Stopwatch.GetElapsedTime(at).TotalMilliseconds);
            if (stop is { Reason: StopReason.Step })
            {
                if (session.GetStackFrames().Count == depth && session.GetStackFrameLocations()[0].Line == returnLine) own++;
                else { elsewhere++; Console.WriteLine($"  a step ended at {session.GetStackFrames()[0]}, {session.GetStackFrames().Count - depth} frames deeper"); }
                continue;
            }
            // No stop. The target says itself which turn it is in: read twice, 2 s apart, with its processor time and the debugger's events.
            using Process target = Process.GetProcessById(pid);
            (long turnA, TimeSpan cpuA, int eventsA) = (TurnIn(told), target.TotalProcessorTime, sink.Events);
            Thread.Sleep(2_000);
            target.Refresh();
            (long turnB, TimeSpan cpuB, int eventsB) = (TurnIn(told), target.TotalProcessorTime, sink.Events);
            if (turnA > stepped) lost++; else slow++;
            Console.WriteLine($"  step {took.Count}, {ran.Elapsed.TotalSeconds:0} s: {stop?.Reason.ToString() ?? "no stop"} in 20 s. Stepped in turn {stepped}, then turn {turnA} and 2 s later {turnB}; processor {(cpuB - cpuA).TotalMilliseconds:0} ms of the 2 s; events that are no stop {eventsA}, then {eventsB}, last {sink.Last}");
            if (stop is { Reason: StopReason.Exception })
            {
                Console.WriteLine($"    the exception: {session.GetCurrentExceptionTypeName() ?? "no name"}, {stop}, at {string.Join(" < ", session.GetStackFrames().Take(3))}");
                break;
            }
            at = Stopwatch.GetTimestamp();
            session.Pause();
            StopInfo? pause = session.WaitForStop(TimeSpan.FromSeconds(30));
            Console.WriteLine($"    a pause: {pause?.Reason.ToString() ?? "no stop"} after {Stopwatch.GetElapsedTime(at).TotalMilliseconds:0} ms, turn {TurnIn(told)}, events {sink.Events}, last {sink.Last}{(pause is { EndsSession: false } ? ", at " + (session.GetStackFrameLocations().FirstOrDefault()?.Display ?? "no managed frame") + ", " + (session.GetStackFrames().Count - depth) + " frames deeper" : "")}");
            if (pause is null && OperatingSystem.IsWindows() && RuntimeInformation.OSArchitecture == Architecture.Arm64) Stuck.Tell(target);
            foreach (string a in sink.Anomalies) Console.WriteLine($"    anomaly: {a}");
            break;
        }
    }
    finally
    {
        try { using Process target = Process.GetProcessById(pid); if (!target.HasExited) { target.Kill(); target.WaitForExit(10_000); } }
        catch (ArgumentException) { /* gone */ }
        session.Dispose();
    }
}
took.Sort();
Console.WriteLine($"RESULT: {took.Count} steps in {sessions} sessions: {own} ended by themselves, {elsewhere} elsewhere, {lost} LOST (the target ran past), {slow} slow; median {(took.Count == 0 ? 0 : took[took.Count / 2]):0} ms, longest {(took.Count == 0 ? 0 : took[^1]):0} ms");
File.Delete(told);
return 0;

static long TurnIn(string file)
{
    var eight = new byte[8];
    using FileStream read = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
    read.ReadExactly(eight);
    return BitConverter.ToInt64(eight);
}

sealed class Counting : IDebugEventSink
{
    private int _events;
    public int Events => Volatile.Read(ref _events);
    public volatile string Last = "";
    public readonly System.Collections.Concurrent.ConcurrentQueue<string> Anomalies = new();
    public void OnEvent(string name) { Interlocked.Increment(ref _events); Last = name; }
    public void OnAnomaly(EngineAnomaly anomaly) => Anomalies.Enqueue($"{anomaly.Kind} {anomaly.Operation}: {anomaly.Observed}");
}

// Reads a target from outside, with the documented calls of kernel32 alone. Changes nothing in it.
static unsafe partial class Stuck
{
    public static void Tell(Process target)
    {
        target.Refresh();
        var before = target.Threads.Cast<ProcessThread>().ToDictionary(t => t.Id, t => t.TotalProcessorTime);
        Thread.Sleep(1_000);
        target.Refresh();
        (int Id, double Ms)[] busy = [.. target.Threads.Cast<ProcessThread>().Where(t => before.ContainsKey(t.Id))
            .Select(t => (t.Id, (t.TotalProcessorTime - before[t.Id]).TotalMilliseconds)).Where(t => t.Item2 > 100)];
        Console.WriteLine($"    busy threads: {(busy.Length == 0 ? "none" : string.Join(", ", busy.Select(b => $"{b.Id} {b.Ms:0} ms of 1 s")))}");
        nint process = OpenProcess(0x0410, 0, (uint)target.Id); // query, read
        if (process == 0) { Console.WriteLine($"    OpenProcess: error {Marshal.GetLastPInvokeError()}"); return; }
        foreach ((int id, _) in busy)
        {
            nint thread = OpenThread(0x000A, 0, (uint)id); // suspend, read the context
            if (thread == 0) { Console.WriteLine($"    OpenThread: error {Marshal.GetLastPInvokeError()}"); continue; }
            var places = new Dictionary<ulong, int>();
            var exceptions = new Dictionary<(uint Code, ulong Address), int>();
            byte* context = (byte*)NativeMemory.AlignedAlloc(912, 16);
            byte[] stack = new byte[128 * 1024];
            for (int sample = 0; sample < 200; sample++)
            {
                if (SuspendThread(thread) == uint.MaxValue) { Console.WriteLine($"    SuspendThread: error {Marshal.GetLastPInvokeError()}"); break; }
                new Span<byte>(context, 912).Clear();
                *(uint*)context = 0x400003; // CONTEXT_ARM64: control, integer
                bool got = GetThreadContext(thread, context) != 0;
                ulong sp = *(ulong*)(context + 0x100), pc = *(ulong*)(context + 0x108);
                int read = got ? Read(process, sp, stack) : 0;
                ResumeThread(thread);
                if (!got) { Console.WriteLine($"    GetThreadContext: error {Marshal.GetLastPInvokeError()}"); break; }
                places[pc] = places.GetValueOrDefault(pc) + 1;
                // EXCEPTION_RECORD: code, flags, the next record, the address.
                for (int at = 0; at + 32 <= read; at += 8)
                    if (BitConverter.ToUInt32(stack, at) is var code && code is (0xC000001D or 0xC0000005 or 0xC0000096 or 0x80000002 or 0x80000003 or 0x80000004) && BitConverter.ToUInt64(stack, at + 8) == 0
                        && BitConverter.ToUInt64(stack, at + 16) is > 0xFFFF and < 0x7FFF_FFFF_FFFF and ulong address)
                        exceptions[(code, address)] = exceptions.GetValueOrDefault((code, address)) + 1;
                Thread.Sleep(2);
            }
            NativeMemory.AlignedFree(context);
            CloseHandle(thread);
            foreach ((ulong pc, int times) in places.OrderByDescending(p => p.Value).Take(6)) Console.WriteLine($"    thread {id}, program counter {times,3} times {Place(target, process, pc)}");
            foreach (((uint code, ulong address), int times) in exceptions.OrderByDescending(p => p.Value).Take(8)) Console.WriteLine($"    thread {id}, exception 0x{code:X8} on its stack {times,3} times, at {Place(target, process, address)}");
            if (exceptions.Count == 0) Console.WriteLine($"    thread {id}: no exception record on its stack");
        }
        CloseHandle(process);
    }

    private static string Place(Process target, nint process, ulong address)
    {
        string where = "in no module";
        foreach (ProcessModule m in target.Modules)
            if (address >= (ulong)m.BaseAddress && address < (ulong)m.BaseAddress + (ulong)m.ModuleMemorySize) where = $"{m.ModuleName}+0x{address - (ulong)m.BaseAddress:X}";
        byte[] around = new byte[40];
        ulong from = (address & ~3UL) - 16;
        return Read(process, from, around) == around.Length
            ? $"0x{address:X} {where}; words from 0x{from:X}: {string.Join(" ", Enumerable.Range(0, 10).Select(i => BitConverter.ToUInt32(around, i * 4).ToString("X8", CultureInfo.InvariantCulture)))}"
            : $"0x{address:X} {where}; not readable";
    }

    // As much as can be read: a stack ends before the buffer does.
    private static int Read(nint process, ulong from, byte[] into)
    {
        for (int length = into.Length; length > 0; length /= 2)
            fixed (byte* to = into)
                if (ReadProcessMemory(process, (nint)from, to, length, out nint read) != 0) return (int)read;
        return 0;
    }

    [LibraryImport("kernel32", SetLastError = true)] private static partial nint OpenProcess(uint access, int inherit, uint id);
    [LibraryImport("kernel32", SetLastError = true)] private static partial nint OpenThread(uint access, int inherit, uint id);
    [LibraryImport("kernel32", SetLastError = true)] private static partial uint SuspendThread(nint thread);
    [LibraryImport("kernel32", SetLastError = true)] private static partial uint ResumeThread(nint thread);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int GetThreadContext(nint thread, byte* context);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int ReadProcessMemory(nint process, nint from, byte* to, nint size, out nint read);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int CloseHandle(nint handle);
}
