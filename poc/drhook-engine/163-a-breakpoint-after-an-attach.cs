#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false
#:property AllowUnsafeBlocks=true

// Probe 163 — attach, pause, set a breakpoint in a loop that runs, resume: why does the hit not come?
//
// Why: CI 52099410564, Windows arm64, UnfinishedStepTest: after just that sequence no stop came in 20 s, though the loop passes the line every 50 ms.
//
// What: a new target for each session. After the attach a round is: pause, set the breakpoint, resume, wait for the hit, remove it, resume. The first round is the test's; nine
// more follow. When a hit does not come in 5 s the probe tells whether the breakpoint is bound, whether the target passes the line (it counts its rounds in a file), and what a
// pause, a resume with the same breakpoint, and the breakpoint set once more do.
// Hypotheses, one per outcome:
//   the target counts on, and the hit comes once the breakpoint is set again   the breakpoint was not in the code
//   the target counts on, and a resume with the same breakpoint gives the hit   a stop was lost, in mscordbi or in DrHook
//   the target does not count, and a pause is answered                          the resume after the first pause did not let it go
//   the target does not count, and a pause has no answer                        a thread is stuck, as in finding 169
//
// Arguments: [seconds] (default 45) [how many at the same time] (default 3). Run from poc/drhook-engine.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using SkyOmega.DrHook.Engine;

int seconds = args.Length > 0 ? int.Parse(args[0], CultureInfo.InvariantCulture) : 45;
int many = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 3;
string source = Path.GetFullPath("163-attached-loop-target.cs");
if (!File.Exists(source)) { Console.WriteLine($"no target at {source}: run from poc/drhook-engine"); return 2; }
int beatLine = Array.FindIndex(File.ReadAllLines(source), l => l.EndsWith("// BEAT", StringComparison.Ordinal)) + 1;
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(
    Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
string? dll = args.Length > 2 ? args[2] : null;
if (dll is null)
{
    Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, .NET {Environment.Version}, {Environment.ProcessorCount} cores");
    using (Process b = Process.Start(new ProcessStartInfo("dotnet", ["build", source, "-c", "Debug", "-v:m"]) { RedirectStandardOutput = true, UseShellExecute = false })!)
    {
        string output = b.StandardOutput.ReadToEnd();
        b.WaitForExit();
        foreach (string line in output.Split('\n'))
            if (line.IndexOf("-> ", StringComparison.Ordinal) is >= 0 and int arrow && line.TrimEnd().EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) dll = line[(arrow + 3)..].Trim();
        if (dll is null) { Console.WriteLine($"the target did not build:\n{output}"); return 2; }
    }
    // Each a debugger process of its own, every other one with its targets on the newest .NET; and two busy threads, as a test run beside would be.
    Process[] each = [.. Enumerable.Range(1, many).Select(i => Process.Start(new ProcessStartInfo(Environment.ProcessPath!, [seconds.ToString(CultureInfo.InvariantCulture), "1", dll, i % 2 == 1 ? "Minor" : "LatestMajor"]) { UseShellExecute = false })!)];
    for (int i = 0; i < 2; i++) new Thread(() => { while (true) Thread.SpinWait(1_000_000); }) { IsBackground = true }.Start();
    foreach (Process one in each) one.WaitForExit();
    Console.WriteLine($"exit codes: {string.Join(" ", each.Select(e => e.ExitCode))}");
    return each.Max(e => e.ExitCode);
}
new Thread(() => { Thread.Sleep(TimeSpan.FromSeconds(seconds + 180)); Console.WriteLine("RESULT(3): not done in time"); Console.Out.Flush(); Environment.Exit(3); }) { IsBackground = true, Name = "watchdog" }.Start();

int sessions = 0, firstRounds = 0, laterRounds = 0, firstMissed = 0, laterMissed = 0, notRun = 0;
var took = new List<double>();
var ran = Stopwatch.StartNew();
while (ran.Elapsed.TotalSeconds < seconds)
{
    sessions++;
    string told = Path.Combine(Path.GetTempPath(), $"probe-163-{Environment.ProcessId}-{sessions}");
    var start = new ProcessStartInfo(dotnetHost, ["exec", dll, told]) { UseShellExecute = false };
    start.Environment["DOTNET_ROLL_FORWARD"] = args[3];
    using Process target = Process.Start(start)!;
    var sink = new Told();
    try
    {
        var up = Stopwatch.StartNew();
        while (BeatIn(told) == 0 && up.Elapsed.TotalSeconds < 30) Thread.Sleep(20);
        Thread.Sleep(Random.Shared.Next(0, 200));
        DebugSession session = DebugSession.Attach(target.Id, sink);
        try
        {
            for (int round = 0; round < 10 && ran.Elapsed.TotalSeconds < seconds; round++)
            {
                session.Pause();
                if (session.WaitForStop(TimeSpan.FromSeconds(20)) is not { Reason: StopReason.Pause } paused) { notRun++; Console.WriteLine($"  session {sessions}, round {round}: no pause; last events {sink.Lately()}"); break; }
                int breakpoint = session.SetBreakpointAtLine(source, beatLine);
                long before = BeatIn(told), at = Stopwatch.GetTimestamp();
                session.Resume();
                StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(5));
                took.Add(Stopwatch.GetElapsedTime(at).TotalMilliseconds);
                if (round == 0) firstRounds++; else laterRounds++;
                if (stop?.Reason == StopReason.Breakpoint)
                {
                    session.RemoveBreakpoint(breakpoint);
                    session.Resume();
                    continue;
                }
                if (round == 0) firstMissed++; else laterMissed++;
                (long beatA, TimeSpan cpuA) = (BeatIn(told), target.TotalProcessorTime);
                Thread.Sleep(2_000);
                target.Refresh();
                Console.WriteLine($"  session {sessions}, round {round}, {ran.Elapsed.TotalSeconds:0} s: {stop?.ToString() ?? "no stop in 5 s"}. Breakpoints: {string.Join(", ", session.ListBreakpoints())}. The target: round {before} at the resume, {beatA} then, {BeatIn(told)} 2 s later; ended {target.HasExited}; processor {(target.HasExited ? 0 : (target.TotalProcessorTime - cpuA).TotalMilliseconds):0} ms of the 2 s");
                Console.WriteLine($"    last events: {sink.Lately()}");
                if (stop is not null || target.HasExited) break;
                Console.WriteLine($"    10 s more: {session.WaitForStop(TimeSpan.FromSeconds(10))?.Reason.ToString() ?? "no stop"}, round {BeatIn(told)}");
                session.Pause();
                StopInfo? pause = session.WaitForStop(TimeSpan.FromSeconds(20));
                Console.WriteLine($"    a pause: {pause?.ToString() ?? "no answer in 20 s"}, round {BeatIn(told)}");
                if (pause is null)
                {
                    if (OperatingSystem.IsWindows() && RuntimeInformation.OSArchitecture == Architecture.Arm64) Stuck.Tell(target);
                    break;
                }
                if (pause.EndsSession) break;
                foreach (StoppedThread t in session.GetThreads().Threads) Console.WriteLine($"      thread {t.Id} {t.Name}: {string.Join(" < ", t.Frames.Take(6).Select(f => f.Display))}");
                session.Resume();
                Console.WriteLine($"    resumed with the same breakpoint: {session.WaitForStop(TimeSpan.FromSeconds(5))?.Reason.ToString() ?? "no stop in 5 s"}, round {BeatIn(told)}");
                session.Pause();
                Console.WriteLine($"    a pause: {session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason.ToString() ?? "no answer"}");
                session.RemoveBreakpoint(breakpoint);
                session.SetBreakpointAtLine(source, beatLine);
                session.Resume();
                Console.WriteLine($"    set once more: {session.WaitForStop(TimeSpan.FromSeconds(5))?.Reason.ToString() ?? "no stop in 5 s"}, round {BeatIn(told)}");
                break;
            }
        }
        finally
        {
            if (!target.HasExited) target.Kill(); // the probe's own target; a detach that lets it run on would add its end to every session
            session.Dispose();
        }
    }
    catch (Exception e) { notRun++; Console.WriteLine($"  session {sessions}: NOT RUN, {e.GetType().Name}: {e.Message}"); }
    finally { if (!target.HasExited) target.Kill(); target.WaitForExit(10_000); File.Delete(told); }
}
took.Sort();
Console.WriteLine($"RESULT, targets {args[3]}: {sessions} sessions; first rounds {firstRounds}, {firstMissed} MISSED; later rounds {laterRounds}, {laterMissed} MISSED; {notRun} not run; to the hit median {(took.Count == 0 ? 0 : took[took.Count / 2]):0} ms, longest {(took.Count == 0 ? 0 : took[^1]):0} ms");
return 0;

static long BeatIn(string file)
{
    try
    {
        var eight = new byte[8];
        using FileStream read = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return read.ReadAtLeast(eight, 8, throwOnEndOfStream: false) == 8 ? BitConverter.ToInt64(eight) : 0;
    }
    catch (IOException) { return 0; }
}

sealed class Told : IDebugEventSink
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Queue<string> _last = new();
    private void Add(string what) { lock (_last) { _last.Enqueue($"{_clock.ElapsedMilliseconds} ms {what}"); if (_last.Count > 14) _last.Dequeue(); } }
    public string Lately() { lock (_last) return string.Join("; ", _last); }
    public void OnEvent(string name) => Add(name);
    public void OnAnomaly(EngineAnomaly a) => Add($"ANOMALY {a.Kind} {a.Operation}: {a.Observed}");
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
