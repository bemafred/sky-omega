#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false
#:property AllowUnsafeBlocks=true

// Probe 164 — a pause asked before the target has answered the attach: does it overwrite the attach message, and is that why a breakpoint is never hit (finding 172)?
//
// Why: on Windows mscordbi writes every request to one buffer in the target and sets one event. It waits until the target has read a request, except for the attach
// (DB_IPCE_ATTACHING, sent async). A pause sent before the target's debugger thread has read the attach would overwrite it. The thread, already woken for the attach, then reads the
// pause, and reads it again for the second set of the event, and says "read" twice. The next request, the first breakpoint, would then find its answer waiting, and read back
// itself: no error, breakpoint 0.
//
// What: sessions, each with a target of its own, begun in one of these ways:
//   at-once    Attach, Pause at once, breakpoint, resume    what UnfinishedStepTest and probe 163 do
//   answered   Attach, wait for CreateProcess, then as above
//   held       AttachHeld, breakpoint at its first stop, resume    what drhook_attach does
//   by-hand    as answered, and at the pause the probe itself sets the event "a request is there" once more: the second reading, made on purpose. Is it enough for all that finding 172 tells?
// With "late" the target's debugger thread often waits for a processor while the session begins: it is bound to one, and a thread of higher priority spins there, 3 ms on and
// about 1 ms off. It has to run between the two: an attach freezes and thaws the target for each thread and library, and after each the thread must run to wait again. Held off all
// the time, it is not waiting when the two messages come, and finds one event set, not two.
//
// Told of each session, before the breakpoint is set, with the target halted and no request under way:
//   waiting    how many of the events that the debugger and the target share are set. None should be.
//   threads    where the target's own threads began, within coreclr.dll. Only the attach message starts HelperCanary's.
// Hypothesis: a breakpoint is missed when, and only when, an event is waiting before it is set; that comes only at-once; and with "late" it comes nearly every time.
// Refuted by a miss with nothing waiting, a hit with an event waiting, or either in "answered" or "held".
// Hypothesis since GitHub's runs of 2026-12-27, where 13 of 120 by-hand sessions hit with an event waiting: the debugger signals its request, and only then waits for "read or answered".
// If the target answers before that wait, its signal and the one left over are one signal, and the answer read back is the right one. So by-hand also tells how many events are waiting
// once the breakpoint is set. Refuted by a miss that leaves none waiting. Found the same day on omega-windows, 120 sessions: 100 missed, each with one left, and 20 hit, each with none.
// Found 2026-12-27 on omega-windows: every miss had an event waiting, and no hit did. The overwriting is common with "late" (193 of 420 sessions, 20 for each debugger), and the second
// reading, which the miss needs, is rare (2 of them). By hand, 6 of 6 missed. Since DrHook sends no pause before the answer, "at-once" loses nothing: 0 of 780.
//
// A debugger process has one session (the default) or many, one after another. In the first, DrHook's code is compiled as it runs, and the pause comes later than in the next.
//
// Arguments: [seconds for each way] (default 60) [late | as-is] (default late) [how many at the same time] (default 3) [ways, by comma] (default all) [sessions for each debugger]
// (default 1). Windows only. Run from poc/drhook-engine.

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using SkyOmega.DrHook.Engine;

if (!OperatingSystem.IsWindows()) { Console.WriteLine("Windows only: elsewhere requests are sent one after another over a pipe"); return 2; }
string source = Path.GetFullPath("163-attached-loop-target.cs");
if (!File.Exists(source)) { Console.WriteLine($"no target at {source}: run from poc/drhook-engine"); return 2; }
int beatLine = Array.FindIndex(File.ReadAllLines(source), l => l.EndsWith("// BEAT", StringComparison.Ordinal)) + 1;

if (args is not ["one", ..])
{
    int seconds = args.Length > 0 ? int.Parse(args[0], CultureInfo.InvariantCulture) : 60;
    string pace = args.Length > 1 ? args[1] : "late";
    int many = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 3;
    string[] ways = args.Length > 3 ? args[3].Split(',') : ["at-once", "answered", "held", "by-hand"];
    Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, .NET {Environment.Version}, {Environment.ProcessorCount} cores; {pace}, {many} at once, {seconds} s for each way");
    string sessionsEach = args.Length > 4 ? args[4] : "1";
    string? built = null;
    using (Process b = Process.Start(new ProcessStartInfo("dotnet", ["build", source, "-c", "Debug", "-v:m"]) { RedirectStandardOutput = true, UseShellExecute = false })!)
    {
        string output = b.StandardOutput.ReadToEnd();
        b.WaitForExit();
        foreach (string line in output.Split('\n'))
            if (line.IndexOf("-> ", StringComparison.Ordinal) is >= 0 and int arrow && line.TrimEnd().EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) built = line[(arrow + 3)..].Trim();
        if (built is null) { Console.WriteLine($"the target did not build:\n{output}"); return 2; }
    }
    for (int i = 0; i < 2; i++) new Thread(() => { while (true) Thread.SpinWait(1_000_000); }) { IsBackground = true }.Start(); // as probe 163: a test run beside
    foreach (string way in ways)
    {
        var told = new ConcurrentBag<string>();
        var ran = Stopwatch.StartNew();
        int number = 0;
        Thread[] each = [.. Enumerable.Range(0, many).Select(lane => new Thread(() =>
        {
            while (ran.Elapsed.TotalSeconds < seconds)
            {
                int session = Interlocked.Increment(ref number);
                var one = new ProcessStartInfo(Environment.ProcessPath!, ["one", way, pace, built, session % 2 == 1 ? "Minor" : "LatestMajor", (lane % Environment.ProcessorCount).ToString(CultureInfo.InvariantCulture), sessionsEach])
                    { UseShellExecute = false, RedirectStandardOutput = true };
                using Process debugger = Process.Start(one)!;
                string said = debugger.StandardOutput.ReadToEnd().Trim();
                debugger.WaitForExit();
                if (said.Length == 0) told.Add($"NOT RUN: exit code {debugger.ExitCode}");
                else foreach (string line in said.Split('\n')) told.Add(line.Trim());
            }
        }))];
        foreach (Thread t in each) t.Start();
        foreach (Thread t in each) t.Join();
        Console.WriteLine($"RESULT {way}, {pace}: {told.Count} sessions, {sessionsEach} for each debugger process");
        foreach (IGrouping<string, string> same in told.GroupBy(t => t.Split(" # ")[0]).OrderByDescending(g => g.Count())) Console.WriteLine($"  {same.Count(),5}  {same.Key}");
        // Which of the runtime's own threads each kind of session has. A thread that some lack is named by its place, once, with the runtime's symbols.
        foreach (var kind in told.Where(t => t.Contains(", threads begun at ", StringComparison.Ordinal))
            .Select(t => (Kind: $"{t[..6]} waiting {t[(t.IndexOf("waiting ", StringComparison.Ordinal) + 8)]}, {t[(t.IndexOf(" # ", StringComparison.Ordinal) + 3)..].Split(',')[0]}", Threads: t.Split(", threads begun at ")[1].Split(',')[0].Split(' ')))
            .GroupBy(t => t.Kind).OrderBy(g => g.Key, StringComparer.Ordinal))
            Console.WriteLine($"         {kind.Key}, {kind.Count()} sessions, their threads: {string.Join(", ", kind.SelectMany(k => k.Threads.Distinct()).GroupBy(t => t).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} in {g.Count()}"))}");
        foreach (string odd in told.Where(t => t.Contains("MISSED", StringComparison.Ordinal) || t.Contains("NOT RUN", StringComparison.Ordinal)).Take(3)) Console.WriteLine($"         one of them: {odd}");
    }
    return 0;
}

(string how, string speed, string dll, string rollForward, int processor, int sessions) = (args[1], args[2], args[3], args[4], int.Parse(args[5], CultureInfo.InvariantCulture), int.Parse(args[6], CultureInfo.InvariantCulture));
new Thread(() => { Thread.Sleep(60_000 + sessions * 10_000); Console.WriteLine("NOT RUN: not done in time"); Console.Out.Flush(); Environment.Exit(3); }) { IsBackground = true, Name = "watchdog" }.Start();
int exitCode = 0;
for (int number = 1; number <= sessions; number++) exitCode |= OneSession(number);
return exitCode;

int OneSession(int number)
{
string beats = Path.Combine(Path.GetTempPath(), $"probe-164-{Environment.ProcessId}-{number}");
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, "dotnet.exe");
var start = new ProcessStartInfo(dotnetHost, ["exec", dll, beats]) { UseShellExecute = false };
start.Environment["DOTNET_ROLL_FORWARD"] = rollForward;
using Process target = Process.Start(start)!;
try
{
    var up = Stopwatch.StartNew();
    while (BeatIn(beats) == 0 && up.Elapsed.TotalSeconds < 30) Thread.Sleep(20);
    Thread.Sleep(Random.Shared.Next(0, 200));
    int release = 0;
    if (speed.StartsWith("late", StringComparison.Ordinal))
    {
        // "late", or "late:3000:1000": how many microseconds on, and off.
        string[] beat = speed.Split(':');
        int pulse = beat.Length > 1 ? int.Parse(beat[1], CultureInfo.InvariantCulture) : 3000, rest = beat.Length > 2 ? int.Parse(beat[2], CultureInfo.InvariantCulture) : 1000;
        if (!Native.Bind(target, ".NET Debugger", processor)) { Console.WriteLine("NOT RUN: the target's debugger thread was not found"); return 1; }
        var spins = new ManualResetEventSlim();
        new Thread(() =>
        {
            Native.BindThisThread(processor);
            spins.Set();
            while (Volatile.Read(ref release) == 0)
            {
                long on = Stopwatch.GetTimestamp();
                while (Stopwatch.GetElapsedTime(on).TotalMicroseconds < pulse) Thread.SpinWait(20);
                Native.Rest(rest);
            }
        }) { IsBackground = true }.Start();
        spins.Wait();
    }
    var sink = new Told();
    DebugSession session = how == "held" ? DebugSession.AttachHeld(target.Id, sink) : DebugSession.Attach(target.Id, sink);
    try
    {
        if (how is "answered" or "by-hand" && !sink.Answered.Wait(TimeSpan.FromSeconds(20))) { Console.WriteLine("NOT RUN: the attach was not answered in 20 s"); return 1; }
        if (how == "by-hand") Thread.Sleep(200); // the attach's events are told and the target runs: only then is a pause a request to it
        if (how != "held") session.Pause();
        StopInfo? first = session.WaitForStop(TimeSpan.FromSeconds(20));
        if (first?.Reason != (how == "held" ? StopReason.Attached : StopReason.Pause)) { Console.WriteLine($"NOT RUN: the first stop is {first?.ToString() ?? "none in 20 s"}"); return 1; }
        Volatile.Write(ref release, 1);
        Thread.Sleep(50); // whatever the target still had to read, it has read
        if (how == "by-hand") Native.SayRequestIsThere(target.Id);
        List<int> waiting = Native.SharedEvents(target.Id);
        session.SetBreakpointAtLine(source, beatLine);
        string left = "";
        if (how == "by-hand") // elsewhere the resume comes at once, as in the test
        {
            Thread.Sleep(50); // the target has answered by now, whether or not the debugger waited for it
            left = $", {Native.SharedEvents(target.Id).Sum()} once the breakpoint is set";
        }
        long before = BeatIn(beats);
        session.Resume();
        StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(4));
        string threads = Native.ThreadsOfTheRuntime(target);
        string after = "";
        if (stop is null)
        {
            session.Pause();
            StopInfo? paused = session.WaitForStop(TimeSpan.FromSeconds(20));
            after = $", a pause {paused?.Reason.ToString() ?? "has no answer"}, then waiting {Native.SharedEvents(target.Id).Sum()}";
            if (paused is not null)
            {
                int listed = session.ListBreakpoints().Count(b => b is LineBreakpointInfo { BoundLine: > 0 });
                session.RemoveBreakpoint(1);
                after += $", breakpoints bound {listed}, and once it is removed the target {(target.WaitForExit(3_000) ? $"ends with 0x{target.ExitCode:X8}" : "is there")}";
            }
            else after += $", and the target {(target.HasExited ? $"has ended with 0x{target.ExitCode:X8}" : "is there")}";
        }
        Console.WriteLine($"{(stop?.Reason == StopReason.Breakpoint ? "hit   " : "MISSED")}, waiting {waiting.Sum()} of {waiting.Count} shared events{left}{after}"
            + $", {(number == 1 ? "the first session of its debugger" : "a later one")} # .NET {(rollForward == "Minor" ? "10" : "11")}, {stop?.ToString() ?? "no stop"}, target's rounds {before} to {BeatIn(beats)}, threads begun at {threads}, {sink.Anomalies}");
    }
    finally
    {
        Volatile.Write(ref release, 1);
        if (!target.HasExited) target.Kill(); // the probe's own target
        session.Dispose();
    }
}
catch (Exception e) { Console.WriteLine($"NOT RUN: {e.GetType().Name}: {e.Message.ReplaceLineEndings(" ")}"); return 1; }
finally { if (!target.HasExited) target.Kill(); target.WaitForExit(10_000); File.Delete(beats); }
return 0;
}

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
    public readonly ManualResetEventSlim Answered = new();
    private readonly ConcurrentQueue<string> _anomalies = new();
    public string Anomalies => _anomalies.IsEmpty ? "no anomaly" : string.Join("; ", _anomalies);
    public void OnEvent(string name) { if (name == "CreateProcess") Answered.Set(); }
    public void OnAnomaly(EngineAnomaly a) { if (a.Kind != AnomalyKind.TargetIsHostChild) _anomalies.Enqueue($"ANOMALY {a.Kind} {a.Operation}"); }
}

// Reads handles, events and threads. Sets nothing but which processor two threads run on: one of this process and one of its own target.
static unsafe partial class Native
{
    /// <summary>The state, 0 or 1, of each auto-reset event that this process and the target both have a handle to: the two that the target's runtime made for the debugger's requests.</summary>
    public static List<int> SharedEvents(int targetId) => [.. EventsSharedWith(targetId).Select(handle => NtQueryEvent(handle, 0, out EventNow e, 8, 0) == 0 ? e.Set : -1)];

    private static List<nint> EventsSharedWith(int targetId)
    {
        var own = new List<nint>();
        for (nint handle = 4; handle < 0x8000; handle += 4) if (NtQueryEvent(handle, 0, out EventNow e, 8, 0) == 0 && e.AutoReset == 1) own.Add(handle);
        var shared = new HashSet<nint>();
        nint process = OpenProcess(0x0040, 0, (uint)targetId); // duplicate handles
        for (nint there = 4; there < 0x8000; there += 4)
        {
            if (DuplicateHandle(process, there, -1, out nint copy, 0, 0, 2) == 0) continue; // the same access
            if (NtQueryEvent(copy, 0, out EventNow e, 8, 0) == 0 && e.AutoReset == 1)
                foreach (nint handle in own) if (CompareObjectHandles(handle, copy) != 0) shared.Add(handle);
            CloseHandle(copy);
        }
        CloseHandle(process);
        return [.. shared];
    }

    /// <summary>Sets the event that says "a request is there" once more. Of the two shared events it is the one that the target takes at once; the other is left as it was.</summary>
    public static void SayRequestIsThere(int targetId)
    {
        foreach (nint handle in EventsSharedWith(targetId))
        {
            SetEvent(handle);
            Thread.Sleep(50);
            if (NtQueryEvent(handle, 0, out EventNow e, 8, 0) == 0 && e.Set == 0) return;
            ResetEvent(handle);
        }
    }

    public static string ThreadsOfTheRuntime(Process target)
    {
        target.Refresh();
        ProcessModule runtime = target.Modules.Cast<ProcessModule>().First(m => m.ModuleName.Equals("coreclr.dll", StringComparison.OrdinalIgnoreCase));
        var begun = new List<string>();
        foreach (ProcessThread one in target.Threads)
        {
            nint thread = OpenThread(0x0040, 0, (uint)one.Id); // query
            if (thread == 0) continue;
            if (NtQueryInformationThread(thread, 9, out ulong address, 8, 0) == 0 && address >= (ulong)runtime.BaseAddress && address < (ulong)runtime.BaseAddress + (ulong)runtime.ModuleMemorySize)
                begun.Add($"+0x{address - (ulong)runtime.BaseAddress:X}");
            CloseHandle(thread);
        }
        begun.Sort(StringComparer.Ordinal);
        return string.Join(" ", begun);
    }

    public static bool Bind(Process target, string name, int processor)
    {
        target.Refresh();
        foreach (ProcessThread one in target.Threads)
        {
            nint thread = OpenThread(0x0060, 0, (uint)one.Id); // query, set information
            if (thread == 0) continue;
            bool isIt = GetThreadDescription(thread, out char* description) >= 0 && new string(description) == name;
            if (isIt && SetThreadAffinityMask(thread, 1 << processor) == 0) isIt = false;
            CloseHandle(thread);
            if (isIt) return true;
        }
        return false;
    }

    public static void BindThisThread(int processor)
    {
        SetThreadAffinityMask(-2, 1 << processor);
        SetThreadPriority(-2, 15); // time critical
        _timer = CreateWaitableTimerExW(0, 0, 2, 0x1F0003); // high resolution
    }

    /// <summary>Away from the processor for a while; half a millisecond is the shortest Windows keeps to.</summary>
    public static void Rest(int microseconds)
    {
        long due = -10L * microseconds;
        SetWaitableTimer(_timer, &due, 0, 0, 0, 0);
        WaitForSingleObject(_timer, 100);
    }

    private static nint _timer;

    private struct EventNow { public int AutoReset, Set; }

    [LibraryImport("ntdll")] private static partial int NtQueryEvent(nint handle, int kind, out EventNow now, int size, nint returned);
    [LibraryImport("ntdll")] private static partial int NtQueryInformationThread(nint thread, int kind, out ulong address, int size, nint returned);
    [LibraryImport("kernelbase")] private static partial int CompareObjectHandles(nint one, nint other);
    [LibraryImport("kernel32")] private static partial int DuplicateHandle(nint fromProcess, nint handle, nint toProcess, out nint copy, uint access, int inherit, uint options);
    [LibraryImport("kernel32")] private static partial int SetEvent(nint handle);
    [LibraryImport("kernel32")] private static partial int ResetEvent(nint handle);
    [LibraryImport("kernel32")] private static partial nint OpenProcess(uint access, int inherit, uint id);
    [LibraryImport("kernel32")] private static partial nint OpenThread(uint access, int inherit, uint id);
    [LibraryImport("kernel32")] private static partial int GetThreadDescription(nint thread, out char* description);
    [LibraryImport("kernel32")] private static partial nint SetThreadAffinityMask(nint thread, nint mask);
    [LibraryImport("kernel32")] private static partial int SetThreadPriority(nint thread, int priority);
    [LibraryImport("kernel32")] private static partial nint CreateWaitableTimerExW(nint security, nint name, uint flags, uint access);
    [LibraryImport("kernel32")] private static partial int SetWaitableTimer(nint timer, long* due, int period, nint done, nint state, int resume);
    [LibraryImport("kernel32")] private static partial uint WaitForSingleObject(nint handle, uint milliseconds);
    [LibraryImport("kernel32")] private static partial int CloseHandle(nint handle);
}
