#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 123 — a session's end in the middle of its target's exception flood: the Linux x64 CI hang of
// ConcurrentPauseStopTest.AttachAndOwn_MtpTarget_PauseDuringStoppingFlood_PauseStopSurfaces (CI runs 45120151564 and
// 46346200592).
//
// Why: the test hung in its session's Dispose in 2 of about 29 CI runs on the Linux x64 runner, with Mercury's tests
// running beside it. It never hung in 530 runs without them: elite, alone and under CPU load; the runners, alone (run
// 46399226617). Its Dispose begins the moment it resumes the target from a Pause in the middle of the target's
// throw/catch loop, which throws every ~10 ms. The test has an exception filter armed, so every throw is a stopping
// callback that holds the target until it is continued, and after that last Resume nothing waits for one. So Dispose's
// synchronize (Quiesce: ICorDebugController::Stop) is issued while the target runs to its next throw, at most ~10 ms
// away, and the Stop and that throw's Exception callback race. Load widens the window; a delay before Dispose places it
// anywhere in the window. On omega the target's next callback came within 1 ms of the Resume (the flood's Pause lands
// inside the target's exception dispatch), so the window is under a millisecond.
//
// What: the test's own sequence against the same target (the MTP integration target's RunThrowCatchLoop, spawned as the
// test spawns it: a bash background job in its own process group, with MTP's --debug hold), then a delay between the
// last Resume and Dispose that steps through 0..1000 µs in steps of 50 µs (a spin), one attempt after another in this one process (the test host
// had run other sessions before it hung). On Windows the target is started directly, as the test does there.
//
// Since 2026-12-23 a detach that is not answered is given up after 15 s (finding 146), so a hang shows as a lost debugger. On that day the test met one on the Windows x64
// runner (CI run 51395345885). The probe then prints the stacks, on Windows writes a dump of itself and of the target, and waits 5 minutes: whether the target ends late or
// never, and whether the abandoned detach is still inside its call.
//
// Hypothesis: if the hang is that race, some delay lands the Stop on the callback and Dispose does not return.
// Falsified, for a machine, by every attempt's Dispose returning within 30 s. Evidence from inside this process only
// (ADR-016 Step 0): when a step outlives its 30 s bound, a watchdog thread prints the callbacks since the last Resume,
// whether the target is alive, and this process's managed stacks (EventPipe, through DrHook's StackInspector on its
// own pid), then ends this process with exit code 3.
//
// Arguments: <MTP target executable> <the target's IdleTarget.cs> <attempts>

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Engine.Diagnostics;

string targetExe = Path.GetFullPath(args[0]);
string targetSource = Path.GetFullPath(args[1]);
int attempts = int.Parse(args[2], CultureInfo.InvariantCulture);
const int DelayStepUs = 50, DelaySteps = 21;
const long StepBoundMs = 30_000;

int markerLine = Array.FindIndex(File.ReadAllLines(targetSource), l => l.Contains("FLOOD_RUNNING_HERE", StringComparison.Ordinal)) + 1;
if (markerLine == 0) { Console.WriteLine($"FLOOD_RUNNING_HERE not found in {targetSource}"); return 2; }
Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, .NET {Environment.Version}, {Environment.ProcessorCount} cores");
Console.WriteLine($"target: {targetExe} --filter RunThrowCatchLoop, breakpoint {Path.GetFileName(targetSource)}:{markerLine}");
Console.WriteLine($"{attempts} attempts, the delay before Dispose stepping through 0..{(DelaySteps - 1) * DelayStepUs} µs");

var clock = Stopwatch.StartNew();
var log = new ConcurrentQueue<(long Ms, string What)>();
var sink = new TimedSink(log, clock);

// What the watchdog reads: the step under way, when it began, and the attempt's facts.
string step = "start";
long stepAt = 0;
long resumedAt = 0;
int attempt = 0, delay = 0, pid = 0;
void Step(string name) { Volatile.Write(ref stepAt, clock.ElapsedMilliseconds); Volatile.Write(ref step, name); }

var watchdog = new Thread(() =>
{
    while (true)
    {
        Thread.Sleep(100);
        string s = Volatile.Read(ref step);
        long ranMs = clock.ElapsedMilliseconds - Volatile.Read(ref stepAt);
        if (ranMs < StepBoundMs) continue;
        Console.WriteLine($"HUNG: attempt {attempt}, delay {delay} µs: '{s}' has not returned in {ranMs} ms");
        Console.WriteLine($"  target {pid}: {(Alive(pid) ? "alive" : "gone")}");
        Console.WriteLine("  callbacks and anomalies since the last Resume:");
        foreach ((long ms, string what) in log) if (ms >= resumedAt) Console.WriteLine($"    +{ms - resumedAt} ms  {what}");
        Console.WriteLine("  this process's managed stacks, sampled for 1 s:");
        try
        {
            ObservationSnapshot snapshot = new StackInspector().CaptureAsync(Environment.ProcessId, 1000,
                "probe 123: where the step that did not return is", CancellationToken.None).GetAwaiter().GetResult();
            Console.WriteLine(snapshot.ToJson());
        }
        catch (Exception e) { Console.WriteLine($"  the capture failed: {e.GetType().Name}: {e.Message}"); }
        Console.WriteLine("RESULT(1): a step did not return (above)");
        Console.Out.Flush();
        Environment.Exit(3);
    }
}) { IsBackground = true, Name = "watchdog" };
watchdog.Start();

var disposeMs = new Dictionary<int, List<long>>();
int asTheTest = 0, notAsTheTest = 0, targetsLeft = 0;
for (attempt = 1; attempt <= attempts; attempt++)
{
    delay = (attempt - 1) % DelaySteps * DelayStepUs;
    log.Clear();
    Step("spawn");
    ProcessStartInfo start = new(OperatingSystem.IsWindows() ? targetExe : "/bin/bash") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    if (!OperatingSystem.IsWindows())
    {
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("set -m; \"$0\" \"$@\" & echo \"DRHOOK_PGID $!\"; wait $!");
        start.ArgumentList.Add(targetExe);
    }
    start.ArgumentList.Add("--debug");
    start.ArgumentList.Add("--filter");
    start.ArgumentList.Add("FullyQualifiedName~RunThrowCatchLoop");
    using Process bootstrap = Process.Start(start)!;
    int targetPid = 0, group = 0;
    using var pidRead = new ManualResetEventSlim(false);
    StreamReader stdout = bootstrap.StandardOutput, stderr = bootstrap.StandardError;
    new Thread(() =>
    {
        try
        {
            string? line;
            while ((line = stdout.ReadLine()) is not null)
            {
                Match g = Regex.Match(line, @"DRHOOK_PGID (\d+)");
                if (g.Success) Volatile.Write(ref group, int.Parse(g.Groups[1].Value, CultureInfo.InvariantCulture));
                Match p = Regex.Match(line, @"Process Id:\s*(\d+)");
                if (p.Success) { Volatile.Write(ref targetPid, int.Parse(p.Groups[1].Value, CultureInfo.InvariantCulture)); pidRead.Set(); }
            }
        }
        catch (Exception e) when (e is ObjectDisposedException or IOException) { }
    }) { IsBackground = true }.Start();
    new Thread(() => { try { stderr.ReadToEnd(); } catch (Exception e) when (e is ObjectDisposedException or IOException) { } }) { IsBackground = true }.Start();

    string outcome;
    if (!pidRead.Wait(TimeSpan.FromSeconds(20)))
    {
        outcome = "the target printed no pid within 20 s";
        notAsTheTest++;
    }
    else
    {
        pid = Volatile.Read(ref targetPid);
        Step("attach");
        DebugSession session = DebugSession.AttachAndOwn(pid, sink);
        string? unexpected = null;
        long disposeStart = 0;
        try
        {
            // The test's sequence (ConcurrentPauseStopTest.AssertPauseStopSurfacesUnderStoppingFlood).
            Step("first pause");
            session.ArmExceptionFilter("NoSuchTypeWillMatch");
            session.Pause();
            StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(5));
            if (stop is null) unexpected = "no stop within 5 s of the first Pause";
            else
            {
                Step("to the loop's breakpoint");
                int breakpoint = session.SetBreakpointAtLine(Path.GetFileName(targetSource), markerLine);
                do
                {
                    session.Resume();
                    stop = session.WaitForStop(TimeSpan.FromSeconds(20));
                }
                while (stop is { Reason: StopReason.Break or StopReason.Pause });
                if (stop?.Reason != StopReason.Breakpoint) unexpected = $"not at the loop's breakpoint: {stop?.Reason.ToString() ?? "no stop within 20 s"}";
                else
                {
                    session.RemoveBreakpoint(breakpoint);
                    Step("the flood's pause");
                    session.Resume();
                    session.Pause();
                    stop = session.WaitForStop(TimeSpan.FromSeconds(5));
                    if (stop?.Reason != StopReason.Pause) unexpected = $"the flood's Pause: {stop?.Reason.ToString() ?? "no stop within 5 s"}";
                    else
                    {
                        Step("resume past the pause");
                        Volatile.Write(ref resumedAt, clock.ElapsedMilliseconds);
                        session.Resume();
                        long until = Stopwatch.GetTimestamp() + delay * Stopwatch.Frequency / 1_000_000;
                        while (Stopwatch.GetTimestamp() < until) Thread.SpinWait(10);
                    }
                }
            }
        }
        catch (Exception e)
        {
            unexpected = $"{e.GetType().Name}: {e.Message}";
        }
        finally
        {
            Step("dispose");
            disposeStart = clock.ElapsedMilliseconds;
            session.Dispose();
        }
        long disposed = clock.ElapsedMilliseconds;
        if (session.IsDebuggerLost)
        {
            Volatile.Write(ref stepAt, long.MaxValue / 2); // the watchdog has nothing more to watch
            Console.WriteLine($"LOST: attempt {attempt}, delay {delay} µs: Dispose returned after {disposed - disposeStart} ms with its debugger lost; target {pid} is {(Alive(pid) ? "alive" : "gone")}");
            foreach ((long ms, string what) in log) if (ms >= resumedAt) Console.WriteLine($"    +{ms - resumedAt} ms  {what}");
            if (OperatingSystem.IsWindows()) foreach ((int of, string name) in new[] { (pid, "target"), (Environment.ProcessId, "debugger") }) Console.WriteLine($"  dump of the {name}: {Dump(of, $"p123-{name}-{of}.dmp")}");
            await Stacks("just after");
            long lostAt = clock.ElapsedMilliseconds;
            while (Alive(pid) && clock.ElapsedMilliseconds - lostAt < 300_000) Thread.Sleep(200);
            Console.WriteLine($"  the target {(Alive(pid) ? "had not ended 5 minutes later" : $"ended {(clock.ElapsedMilliseconds - lostAt) / 1000.0:F1} s after the loss")}");
            await Stacks("at the end of the wait");
            Console.WriteLine($"RESULT(1): attempt {attempt} lost its debugger in Dispose (above); {asTheTest} attempts before it did not");
            try { bootstrap.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            return 3;
        }
        Step("the target's end");
        bool exited = bootstrap.WaitForExit(5000);
        long ended = clock.ElapsedMilliseconds;
        if (!exited)
        {
            targetsLeft++;
            int g = Volatile.Read(ref group);
            if (OperatingSystem.IsWindows()) bootstrap.Kill(entireProcessTree: true);
            else if (g > 0) kill(-g, 9);
        }
        string duringDispose = string.Join(", ", log.Where(e => e.Ms >= disposeStart && e.Ms <= disposed).GroupBy(e => e.What)
            .Select(x => x.Count() == 1 ? x.Key : $"{x.Key} x{x.Count()}"));
        int beforeDispose = log.Count(e => e.Ms >= resumedAt && e.Ms < disposeStart);
        if (unexpected is null)
        {
            asTheTest++;
            (disposeMs.TryGetValue(delay, out var list) ? list : disposeMs[delay] = []).Add(disposed - disposeStart);
            outcome = $"dispose {disposed - disposeStart} ms; {beforeDispose} callbacks between the Resume and Dispose; during it: {(duringDispose.Length > 0 ? duringDispose : "none")}; "
                + (exited ? $"the target ended {ended - disposed} ms after" : "the target had not ended 5 s after; its group killed");
        }
        else
        {
            notAsTheTest++;
            outcome = $"not as the test: {unexpected}; dispose {disposed - disposeStart} ms; " + (exited ? "the target ended" : "the target had not ended 5 s after; its group killed");
        }
    }
    Console.WriteLine($"attempt {attempt} delay {delay} µs: {outcome}");
}
Volatile.Write(ref step, "done");
Volatile.Write(ref stepAt, long.MaxValue / 2);

Console.WriteLine();
foreach ((int d, List<long> ms) in disposeMs.OrderBy(x => x.Key))
    Console.WriteLine($"delay {d,4} µs: {ms.Count} attempts, dispose {ms.Min()}..{ms.Max()} ms");
Console.WriteLine($"{asTheTest} attempts as the test, {notAsTheTest} not; {targetsLeft} targets had not ended 5 s after their session; {clock.Elapsed.TotalSeconds:F0} s in all");
bool confirmed = notAsTheTest == 0 && targetsLeft == 0;
Console.WriteLine(confirmed
    ? "RESULT(0): every Dispose returned, and every target ended — the race was not hit here"
    : "RESULT(1): an attempt was not as the test, or a target did not end (above)");
return confirmed ? 0 : 1;

static bool Alive(int pid)
{
    if (!OperatingSystem.IsWindows()) return kill(pid, 0) == 0;
    try { using Process p = Process.GetProcessById(pid); return !p.HasExited; } catch (ArgumentException) { return false; }
}

// Where this process's threads are that have anything to do with the debugger.
static async Task Stacks(string when)
{
    try
    {
        ObservationSnapshot snapshot = await new StackInspector().CaptureAsync(Environment.ProcessId, 500, "probe 123: where the abandoned detach is", CancellationToken.None);
        Console.WriteLine($"  this process's stacks {when}: {snapshot.ToJson()}");
    }
    catch (Exception e) { Console.WriteLine($"  the capture {when} failed: {e.GetType().Name}: {e.Message}"); }
}

static string Dump(int pid, string file)
{
    try
    {
        using Process p = Process.GetProcessById(pid);
        using FileStream to = File.Create(file);
        return MiniDumpWriteDump(p.Handle, (uint)pid, to.SafeFileHandle.DangerousGetHandle(), 2 /* with full memory */, 0, 0, 0) ? Path.GetFullPath(file) : $"error {Marshal.GetLastPInvokeError()}";
    }
    catch (Exception e) { return $"{e.GetType().Name}: {e.Message}"; }
}

[DllImport("libc", SetLastError = true)]
static extern int kill(int pid, int sig);

[DllImport("dbghelp.dll", SetLastError = true)]
static extern bool MiniDumpWriteDump(nint process, uint pid, nint file, int type, nint exception, nint user, nint callback);

// The session's callbacks and anomalies, each with this process's clock in ms.
sealed class TimedSink(ConcurrentQueue<(long Ms, string What)> log, Stopwatch clock) : IDebugEventSink
{
    public void OnEvent(string name) => log.Enqueue((clock.ElapsedMilliseconds, name));
    public void OnAnomaly(EngineAnomaly anomaly) => log.Enqueue((clock.ElapsedMilliseconds, $"anomaly {anomaly.Kind}: {anomaly.Observed}"));
}
