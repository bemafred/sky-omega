#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false
#:property AllowUnsafeBlocks=true

// Probe 184: a thread that runs where no instruction is. Can a debugger see it from outside, in a program that does not halt?
//
// On GitHub's Windows arm64 runner a program now and then does not halt when DrHook asks it to (finding 180). A dump of one showed why:
// one thread runs for ever in .NET's side buffer for passing a breakpoint, at a word that is no instruction, and .NET answers each
// "illegal instruction" it raises with "go on". The runtime waits for that thread without a limit, and so does ICorDebugController::Stop.
// When this probe was written DrHook ended such a session and said that the program did not halt; it did not say why, and a program
// that went silent this way with no evaluation under way was told only as "no stop within the wait". What the probe found is what
// DrHook now reads for itself (ThreadAtNoInstruction; ADR-023, decision 9), so the session's telling below names the thread.
//
// The flawed target's getter Work.RunsWhereNoInstructionIs brings that state about on any Windows arm64 machine: its thread runs at the
// first word of a zeroed page, a handler of its own answers each illegal instruction with "go on", and the call is made with no
// transition, so that the runtime takes the thread to be in managed code. A breakpoint's condition calls it.
//
// Hypothesis: (1) the session ends as it does on the runner: the debugger is lost, for the program did not halt for an evaluation.
// (2) While the program stands so, this process can read, with nothing asked of .NET: each thread's processor time, and for a thread
// that uses it, its program counter, the word there and the kind of memory it is in. (3) Exactly one thread uses processor time, and
// where it is read, its program counter is at a zero word in memory of no module. Falsified by another end of the session, by a read
// that fails, by no thread or several that run, or by a program counter that is never at such a word. (4) A healthy program whose threads
// pass a breakpoint, looked at without a pause by DrHook's own reading (ThreadAtNoInstruction.In), runs as it should, and no thread of it
// is taken for one at no instruction. Falsified by a round that ends otherwise, or by one look that takes a thread.
//
// Arguments: [the target's DOTNET_ROLL_FORWARD: Minor for .NET 10, LatestMajor for the newest installed; Minor] [reads of the program counter, 40]
// [rounds of the healthy program, 5].
// Run from poc/drhook-engine:
//   dotnet run --no-cache 184-a-thread-that-runs-where-no-instruction-is.cs
// Windows arm64.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using SkyOmega.DrHook.Engine;

string rollForward = args.Length > 0 ? args[0] : "Minor";
int reads = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 40;
int healthyRounds = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 5;
if (!OperatingSystem.IsWindows() || RuntimeInformation.OSArchitecture != Architecture.Arm64) { Console.WriteLine("RESULT(2): this probe is for Windows arm64"); return 2; }
string project = Path.GetFullPath(Path.Combine("..", "..", "tests", "DrHook.Engine.IntegrationTargets.Flawed"));
string source = Path.Combine(project, "Program.cs");
if (!File.Exists(source)) { Console.WriteLine($"no target at {source}: run from poc/drhook-engine"); return 2; }
int here = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// LAP_HERE", StringComparison.Ordinal)) + 1;
// <root>/shared/Microsoft.NETCore.App/<version>/ -> <root>/dotnet, the host of this process's own runtime.
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(
    Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, "dotnet.exe");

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
Console.WriteLine($"target: {dll} laps 2 400, DOTNET_ROLL_FORWARD={rollForward}; the condition at line {here} calls work.RunsWhereNoInstructionIs");

var anomalies = new BoundedAnomalySink(64);
var clock = Stopwatch.StartNew();
DebugSession session = DebugSession.Launch(dotnetHost, new[] { dll, "laps", "2", "400" }, workingDirectory: null, sink: anomalies,
    entryModule: "DrHookFlawedTarget", env: new Dictionary<string, string> { ["DOTNET_ROLL_FORWARD"] = rollForward });
bool asExpected = true;
try
{
    StopInfo? entry = session.WaitForStop(TimeSpan.FromSeconds(20));
    if (entry?.Reason != StopReason.EntryModuleLoaded) { Console.WriteLine($"RESULT(1): the first stop was {entry?.Reason.ToString() ?? "none in 20 s"}"); return 1; }
    session.SetBreakpointAtLine(source, here, session.Compile(new BreakpointPolicySpec(Condition: "work.RunsWhereNoInstructionIs == 1")));
    long resumed = clock.ElapsedMilliseconds;
    session.Resume();
    StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(90));
    Console.WriteLine($"the session, {clock.ElapsedMilliseconds - resumed} ms after the program was let run: " + (stop is null ? "no stop in 90 s"
        : $"{stop.Reason}{(stop.HaltNotAnswered ? ", the halt was not answered" : "")}. {stop.Detail}"));
    foreach (EngineAnomaly a in anomalies.Peek().Anomalies) Console.WriteLine($"  anomaly: {a.Kind} {a.Operation}: {a.Observed}");
    if (stop is not { Reason: StopReason.DebuggerLost, HaltNotAnswered: true }) asExpected = false;

    using Process target = Process.GetProcessById(session.ProcessId);
    if (target.HasExited) { Console.WriteLine("RESULT(1): the program has ended; there is nothing to read"); return 1; }

    // (2) Processor time of each thread, twice, a second apart: what a thread used between the two readings.
    var before = new Dictionary<int, (TimeSpan Kernel, TimeSpan User)>();
    foreach (ProcessThread t in target.Threads) before[t.Id] = (t.PrivilegedProcessorTime, t.UserProcessorTime);
    long from = clock.ElapsedMilliseconds;
    Thread.Sleep(1000); // time: the length of the measurement
    target.Refresh();
    long spanMs = clock.ElapsedMilliseconds - from;
    var running = new List<int>();
    foreach (ProcessThread t in target.Threads)
    {
        if (!before.TryGetValue(t.Id, out var was)) continue;
        double kernelMs = (t.PrivilegedProcessorTime - was.Kernel).TotalMilliseconds, userMs = (t.UserProcessorTime - was.User).TotalMilliseconds;
        if (kernelMs + userMs > 0) Console.WriteLine($"  thread {t.Id}: {kernelMs:F0} ms in the kernel and {userMs:F0} ms in user mode, of {spanMs} ms");
        if (kernelMs + userMs > spanMs / 2.0) running.Add(t.Id);
    }
    Console.WriteLine($"threads that used more than half of the {spanMs} ms: {running.Count} of {target.Threads.Count}");
    if (running.Count != 1) asExpected = false;

    // (3) Where such a thread is: its program counter, read while it is held for the reading alone, the word there, and the memory's kind.
    foreach (int id in running)
    {
        var seen = new SortedDictionary<string, int>(StringComparer.Ordinal);
        int atNoInstruction = 0, failed = 0;
        unsafe
        {
            byte* context = (byte*)NativeMemory.AlignedAlloc(0x390, 16);
            byte* under = (byte*)NativeMemory.Alloc(0x800);
            nint thread = Windows.OpenThread(0x0002 | 0x0008 | 0x0040, 0, (uint)id); // suspend and resume, get context, query
            if (thread == 0) { Console.WriteLine($"  thread {id}: OpenThread failed, error {Marshal.GetLastPInvokeError()}"); asExpected = false; continue; }
            for (int read = 0; read < reads; read++)
            {
                NativeMemory.Clear(context, 0x390);
                *(uint*)context = 0x00400003; // CONTEXT_ARM64 | CONTEXT_CONTROL | CONTEXT_INTEGER
                if (Windows.SuspendThread(thread) == uint.MaxValue) { failed++; continue; }
                int got = Windows.GetThreadContext(thread, context);
                int error = Marshal.GetLastPInvokeError();
                Windows.ResumeThread(thread);
                if (got == 0) { failed++; Console.WriteLine($"  thread {id}: GetThreadContext failed, error {error}"); continue; }
                ulong pc = *(ulong*)(context + 0x108);
                uint word = 0xFFFFFFFF;
                bool readWord = Windows.ReadProcessMemory(target.Handle, (nint)pc, &word, 4, out nuint count) != 0 && count == 4;
                Windows.MemoryBasicInformation region = default;
                bool asked = Windows.VirtualQueryEx(target.Handle, (nint)pc, &region, (nuint)sizeof(Windows.MemoryBasicInformation)) != 0;
                string kind = !asked ? "memory not told of" : region.Type switch { 0x1000000 => "a module", 0x20000 => "memory of no module", 0x40000 => "a mapped file", _ => $"type 0x{region.Type:X}" };
                // Under the stack pointer Windows leaves the record of the last exception it handed to the thread: its code and its address.
                ulong sp = *(ulong*)(context + 0x100);
                string record = "no record of an illegal instruction at that address under its stack pointer";
                if (Windows.ReadProcessMemory(target.Handle, (nint)(sp - 0x800), under, 0x800, out nuint got2) != 0 && got2 == 0x800)
                    for (int at = 0x800 - 0x18; at >= 0; at -= 8)
                        if (*(uint*)(under + at) == 0xC000001D && *(ulong*)(under + at + 0x10) == pc) { record = $"the record of an illegal instruction at that address 0x{0x800 - at:X} under its stack pointer"; break; }
                string where = $"0x{pc:X} in {kind}, the word there {(readWord ? $"0x{word:X8}" : "not readable")}, {record}";
                seen[where] = seen.GetValueOrDefault(where) + 1;
                if (readWord && word == 0 && asked && region.Type == 0x20000) atNoInstruction++;
                Thread.Sleep(25); // time: between two readings, so that they are not all of one moment
            }
            Windows.CloseHandle(thread);
            NativeMemory.AlignedFree(context);
            NativeMemory.Free(under);
        }
        Console.WriteLine($"  thread {id}, {reads} readings of its program counter: {atNoInstruction} at a zero word in memory of no module, {failed} failed");
        foreach ((string where, int times) in seen) Console.WriteLine($"    {times} times: {where}");
        if (atNoInstruction == 0 || failed > 0) asExpected = false;
    }
}
finally
{
    long disposing = clock.ElapsedMilliseconds;
    int pid = session.ProcessId;
    session.Dispose();
    bool gone;
    try { using Process p = Process.GetProcessById(pid); gone = p.WaitForExit(5000); } catch (ArgumentException) { gone = true; }
    Console.WriteLine($"the session's end took {clock.ElapsedMilliseconds - disposing} ms; the program {(gone ? "has ended" : "is still there after 5 s")}");
    if (!gone) asExpected = false;
}

// (4) A healthy program, looked at all the while. 8 threads pass one breakpoint 25 times each; its condition calls a getter and is true once for
// each thread (EvaluationRunsAloneTest's sequence), so every hit is judged and every thread passes the breakpoint through .NET's side buffer.
// Beside it a thread of this process looks for a thread at no instruction without a pause: each look holds each thread of the program for a reading.
for (int round = 1; round <= healthyRounds; round++)
{
    var quiet = new BoundedAnomalySink(64);
    DebugSession healthy = DebugSession.Launch(dotnetHost, new[] { dll, "laps", "8", "25" }, workingDirectory: null, sink: quiet,
        entryModule: "DrHookFlawedTarget", env: new Dictionary<string, string> { ["DOTNET_ROLL_FORWARD"] = rollForward });
    try
    {
        StopInfo? entry = healthy.WaitForStop(TimeSpan.FromSeconds(20));
        if (entry?.Reason != StopReason.EntryModuleLoaded) { Console.WriteLine($"RESULT(1): healthy round {round}: the first stop was {entry?.Reason.ToString() ?? "none in 20 s"}"); return 1; }
        int breakpoint = healthy.SetBreakpointAtLine(source, here, healthy.Compile(new BreakpointPolicySpec(Condition: "work.Number >= 0 && lap == 7")));
        int looks = 0, taken = 0, over = 0, pid = healthy.ProcessId;
        // How long a look took: under 30 microseconds, under 100, under 300, under 1000, more. A look at a program that has ended returns at once, and
        // the program's end is told some time after it: the looks of 300 microseconds and more are the ones that read the threads of a living program.
        int[] lookUs = new int[5];
        var looker = new Thread(() =>
        {
            while (Volatile.Read(ref over) == 0)
            {
                long t = Stopwatch.GetTimestamp();
                if (ThreadAtNoInstruction.In(pid) is not null) Interlocked.Increment(ref taken);
                double us = Stopwatch.GetElapsedTime(t).TotalMicroseconds;
                lookUs[us < 30 ? 0 : us < 100 ? 1 : us < 300 ? 2 : us < 1000 ? 3 : 4]++;
                Interlocked.Increment(ref looks);
            }
        }) { IsBackground = true, Name = "looks" };
        looker.Start();
        int stops = 0, toldLate = 0;
        StopInfo? stop;
        long began = clock.ElapsedMilliseconds;
        while (true)
        {
            healthy.Resume();
            stop = healthy.WaitForStop(TimeSpan.FromSeconds(60));
            if (stop is null || stop.EndsSession) break;
            if (stop.Detail is not null) toldLate++; else stops++;
        }
        Volatile.Write(ref over, 1);
        looker.Join();
        int hits = stop is null ? -1 : healthy.GetBreakpointHits(breakpoint);
        bool right = stop is { Reason: StopReason.ProcessExited } && hits == 200 && stops + toldLate == 8 && taken == 0 && lookUs[3] + lookUs[4] > 0;
        Console.WriteLine($"healthy round {round}: {clock.ElapsedMilliseconds - began} ms, {lookUs[3] + lookUs[4]} looks that read the threads (of {looks}; by length under 30 microseconds, 100, 300, 1000, more: " +
            $"{string.Join(", ", lookUs)}), {taken} took a thread for one at no instruction; " +
            $"{stops} stops and {toldLate} told late of 8, {hits} hits of 200, the end: {stop?.Reason.ToString() ?? "no stop in 60 s"} {stop?.Detail}" +
            (right ? "" : $". Anomalies: {string.Join(" | ", quiet.Peek().Anomalies.Select(a => $"{a.Kind} {a.Operation}: {a.Observed}"))}"));
        if (!right) asExpected = false;
    }
    finally { healthy.Dispose(); }
}
Console.WriteLine(asExpected
    ? "RESULT(0): the program did not halt, one thread ran, and it was read at a zero word in memory of no module; a healthy program looked at all the while ran as it should, and no thread of it was taken for one"
    : "RESULT(1): see above");
return asExpected ? 0 : 1;

static unsafe class Windows
{
    [StructLayout(LayoutKind.Sequential)]
    public struct MemoryBasicInformation
    {
        public nint BaseAddress, AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public nuint RegionSize;
        public uint State, Protect, Type;
    }

    [DllImport("kernel32.dll", SetLastError = true)] public static extern nint OpenThread(uint access, int inherit, uint threadId);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern uint SuspendThread(nint thread);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern uint ResumeThread(nint thread);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern int GetThreadContext(nint thread, void* context);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern int ReadProcessMemory(nint process, nint address, void* buffer, nuint size, out nuint read);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern nuint VirtualQueryEx(nint process, nint address, MemoryBasicInformation* information, nuint length);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern int CloseHandle(nint handle);
}
