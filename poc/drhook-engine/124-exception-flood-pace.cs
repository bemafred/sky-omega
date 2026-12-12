#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 124 — how long a target's caught exceptions take to pass a session that does not stop at them: the macOS x64
// CI failures of ExceptionStopDefaultTest (CI runs 46399213846 and 47659575859).
//
// Why: since the exception default of 2fbadde, a session with no exception breakpoint resumes every phase of a caught
// exception inside WaitForStop (finding 121). ExceptionStopDefaultTest's two tests resume the MTP integration target's
// RunThrowCatchLoop (50 throws, each caught, about 10 ms apart) past MTP's Break and wait 30 s for its end. On the macOS
// x64 runner, in both CI runs since, neither a stop nor the end came within those 30 s; on the five other runners, and
// on omega, the end came. The target's first throw came 4.2 s after the Break's resume there.
//
// What: the first test's sequence against the same target, spawned as the test spawns it (a bash background job in its
// own process group, with MTP's --debug hold): attach and own, no exception breakpoint, Pause, resume past the Pause
// and the Break, then wait up to 300 s for the next stop, and time it. Each throw's phases (ICorDebugManagedCallback2's
// Exception) are stops resumed inside WaitForStop, which do not reach the event sink; its first callback
// (ICorDebugManagedCallback's Exception, one per throw) is informational and does, and is timed, with the other
// informational callbacks. Linux and macOS only: the target is spawned through bash.
//
// Started through its apphost (as the test starts it), or as `dotnet <its dll>` through the probe's own dotnet host:
// finding 124 left open where a throw's time goes on macOS, and on the macOS runners mscordbi reads an apphost-started
// target over the debugger transport, one round trip to the target's runtime per read, and a dotnet-hosted one directly
// (finding 101: task_for_pid fails for the apphost and succeeds for the dotnet host there). On omega both are read over
// the transport; on Linux both directly, the target being a descendant. If the read path is the cost, the dotnet-hosted
// target's throws are much cheaper on the macOS runners and alike on omega and on Linux.
//
// Hypothesis: on the macOS x64 runner the exceptions' callbacks, each a stop that the wait resumes, come slowly enough
// that the 50 throws take longer than 30 s, and the target ends later than the test waits, not never. Confirmed, for a
// machine, by the target's end arriving after 30 s and within 300 s. Falsified by no end within 300 s (the target held),
// or by an end within 30 s in every attempt. Evidence from inside this process only
// (ADR-016 Step 0): when a step outlives its bound, a watchdog thread prints the callbacks since the Break's resume,
// whether the target is alive, and this process's managed stacks (EventPipe, through DrHook's StackInspector on its own
// pid), then ends this process with exit code 3.
//
// Arguments: <MTP target executable> <attempts> <apphost|dotnet>

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Engine.Diagnostics;

string targetExe = Path.GetFullPath(args[0]);
int attempts = int.Parse(args[1], CultureInfo.InvariantCulture);
string startedAs = args[2];
if (startedAs is not ("apphost" or "dotnet")) { Console.WriteLine($"started as '{startedAs}': apphost or dotnet"); return 2; }
// <root>/shared/Microsoft.NETCore.App/<version>/ -> <root>/dotnet, the host of this process's own runtime.
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(
    Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, "dotnet");
const long EndBoundMs = 300_000;
const long StepBoundMs = 330_000;

Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, .NET {Environment.Version}, {Environment.ProcessorCount} cores");
Console.WriteLine(startedAs == "apphost"
    ? $"target: {targetExe} --filter RunThrowCatchLoop, through its apphost; {attempts} attempts, the end awaited {EndBoundMs / 1000} s"
    : $"target: {dotnetHost} {targetExe}.dll --filter RunThrowCatchLoop, dotnet-hosted; {attempts} attempts, the end awaited {EndBoundMs / 1000} s");

var clock = Stopwatch.StartNew();
var log = new ConcurrentQueue<(long Ms, string What)>();
var sink = new TimedSink(log, clock);

// What the watchdog reads: the step under way, when it began, and the attempt's facts.
string step = "start";
long stepAt = 0;
long resumedAt = 0;
int attempt = 0, pid = 0;
void Step(string name) { Volatile.Write(ref stepAt, clock.ElapsedMilliseconds); Volatile.Write(ref step, name); }

var watchdog = new Thread(() =>
{
    while (true)
    {
        Thread.Sleep(100);
        string s = Volatile.Read(ref step);
        long ranMs = clock.ElapsedMilliseconds - Volatile.Read(ref stepAt);
        if (ranMs < StepBoundMs) continue;
        Console.WriteLine($"HUNG: attempt {attempt}: '{s}' has not returned in {ranMs} ms");
        Console.WriteLine($"  target {pid}: {(kill(pid, 0) == 0 ? "alive" : "gone")}");
        Console.WriteLine("  informational callbacks and anomalies since the Break's resume:");
        foreach ((long ms, string what) in log) if (ms >= resumedAt) Console.WriteLine($"    +{ms - resumedAt} ms  {what}");
        Console.WriteLine("  this process's managed stacks, sampled for 1 s:");
        try
        {
            ObservationSnapshot snapshot = new StackInspector().CaptureAsync(Environment.ProcessId, 1000,
                "probe 124: where the step that did not return is", CancellationToken.None).GetAwaiter().GetResult();
            Console.WriteLine(snapshot.ToJson());
        }
        catch (Exception e) { Console.WriteLine($"  the capture failed: {e.GetType().Name}: {e.Message}"); }
        Console.WriteLine("RESULT(1): a step did not return (above)");
        Console.Out.Flush();
        Environment.Exit(3);
    }
}) { IsBackground = true, Name = "watchdog" };
watchdog.Start();

var endMs = new List<long>();
int ended = 0, notEnded = 0, notAsTheTest = 0, targetsLeft = 0;
for (attempt = 1; attempt <= attempts; attempt++)
{
    log.Clear();
    Step("spawn");
    ProcessStartInfo start = new("/bin/bash") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    start.ArgumentList.Add("-c");
    start.ArgumentList.Add("set -m; \"$0\" \"$@\" & echo \"DRHOOK_PGID $!\"; wait $!");
    if (startedAs == "apphost") start.ArgumentList.Add(targetExe);
    else { start.ArgumentList.Add(dotnetHost); start.ArgumentList.Add(targetExe + ".dll"); }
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
        StopInfo? stop = null;
        long stoppedAt = 0;
        try
        {
            // The test's sequence (ExceptionStopDefaultTest's first test), with the end awaited 300 s.
            Step("first pause");
            session.Pause();
            stop = session.WaitForStop(TimeSpan.FromSeconds(5));
            if (stop is null) unexpected = "no stop within 5 s of the first Pause";
            else
            {
                Step("to the end");
                do
                {
                    Volatile.Write(ref resumedAt, clock.ElapsedMilliseconds);
                    session.Resume();
                    stop = session.WaitForStop(TimeSpan.FromMilliseconds(EndBoundMs));
                }
                while (stop is { Reason: StopReason.Break or StopReason.Pause });
                stoppedAt = clock.ElapsedMilliseconds;
            }
        }
        catch (Exception e)
        {
            unexpected = $"{e.GetType().Name}: {e.Message}";
        }
        finally
        {
            Step("dispose");
            session.Dispose();
        }
        Step("the target's end");
        bool exited = bootstrap.WaitForExit(5000);
        if (!exited)
        {
            targetsLeft++;
            int g = Volatile.Read(ref group);
            if (g > 0) kill(-g, 9);
        }

        // The informational callbacks since the Break's resume: how many of each, when the throws came, the longest
        // quiet between two callbacks, and when the last came.
        long from = Volatile.Read(ref resumedAt);
        var since = log.Where(e => e.Ms >= from && (stoppedAt == 0 || e.Ms <= stoppedAt)).ToList();
        var throws = since.Where(e => e.What == "Exception").Select(e => e.Ms - from).ToList();
        long quietMs = 0, quietAt = 0, previous = from;
        foreach ((long ms, _) in since) { if (ms - previous > quietMs) { quietMs = ms - previous; quietAt = previous - from; } previous = ms; }
        string callbacks = since.Count == 0 ? "no informational callback"
            : $"{string.Join(", ", since.GroupBy(e => e.What).Select(x => $"{x.Key} {x.Count()}"))}; "
              + (throws.Count == 0 ? "no throw" : $"throws from +{throws[0]} to +{throws[^1]} ms") + "; "
              + $"the longest quiet {quietMs} ms, from +{quietAt} ms; the last callback at +{since[^1].Ms - from} ms";

        if (unexpected is not null)
        {
            notAsTheTest++;
            outcome = $"not as the test: {unexpected}";
        }
        else if (stop?.Reason == StopReason.ProcessExited)
        {
            ended++;
            endMs.Add(stoppedAt - from);
            outcome = $"ended {stoppedAt - from} ms after the Break's resume; {callbacks}";
        }
        else
        {
            notEnded++;
            outcome = $"no end: {(stop is null ? $"no stop within {EndBoundMs / 1000} s" : $"stop {stop.Reason} {stop.ExceptionKind}")}, {stoppedAt - from} ms after the Break's resume; {callbacks}";
        }
        outcome += exited ? "" : "; the target had not exited 5 s after its session, its group killed";
    }
    Console.WriteLine($"attempt {attempt}: {outcome}");
}
Volatile.Write(ref step, "done");
Volatile.Write(ref stepAt, long.MaxValue / 2);

Console.WriteLine();
if (endMs.Count > 0)
    Console.WriteLine($"the end after the Break's resume: {endMs.Min()} / {endMs.OrderBy(x => x).ElementAt(endMs.Count / 2)} / {endMs.Max()} ms (min / median / max); over 30 s in {endMs.Count(x => x > 30_000)} of {endMs.Count}");
Console.WriteLine($"{ended} ended, {notEnded} did not, {notAsTheTest} not as the test; {targetsLeft} targets had not exited 5 s after their session; {clock.Elapsed.TotalSeconds:F0} s in all");
bool allEnded = notEnded == 0 && notAsTheTest == 0 && targetsLeft == 0;
Console.WriteLine(allEnded
    ? "RESULT(0): every target ended by itself within 300 s (the times above say whether within the test's 30 s)"
    : "RESULT(1): a target did not end, or an attempt was not as the test (above)");
return allEnded ? 0 : 1;

[DllImport("libc", SetLastError = true)]
static extern int kill(int pid, int sig);

// The session's callbacks and anomalies, each with this process's clock in ms.
sealed class TimedSink(ConcurrentQueue<(long Ms, string What)> log, Stopwatch clock) : IDebugEventSink
{
    public void OnEvent(string name) => log.Enqueue((clock.ElapsedMilliseconds, name));
    public void OnAnomaly(EngineAnomaly anomaly) => log.Enqueue((clock.ElapsedMilliseconds, $"anomaly {anomaly.Kind}: {anomaly.Observed}"));
}
