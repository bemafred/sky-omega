#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Worker/DrHook.Worker.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 125 — TeardownOrderTest's sequence, attempt after attempt: the Linux arm64 CI timeout of
// TeardownOrderTest.Stop_OfAnOwnedTargetAtABreakpoint_DetachesBeforeAskingTheTargetToExit (CI run 48956074871, eba1f21).
//
// Why: the test reached its 120 s limit once, on the Linux arm64 runner, with Mercury.Tests running beside it; it passed
// in every other CI run on every runner. It launches the snapshot target through `dotnet exec`, with a breakpoint on a
// line the target passes every 50 ms, then ends the session with StopAsync: detach, then SIGTERM (finding 110). Neither
// call takes a bound from the test, and the test prints nothing, so the run does not say which step held it. Steps that
// can outlast 120 s: the launch's wait for the breakpoint (2 minutes), and the native calls of the launch's breakpoint
// and of the stop's detach (ICorDebugController::Stop and Detach), which have no bound of their own.
//
// What: the test's own calls, EngineSteppingSession.LaunchAsync and StopAsync, against the same target, with a new
// session for each attempt, one attempt after another in this one process, as the test host runs session after session.
// Each attempt checks what the test checks: the launch stops at the breakpoint, and the target's exit-request handler
// writes "attached=False".
//
// Hypothesis: if the hang is in this sequence, some attempt's launch or stop does not return. Falsified, for a machine,
// by every step returning within 30 s. Evidence from inside this process only (ADR-016 Step 0): when a step outlives its
// 30 s bound, a watchdog thread prints the events since the step began, the target's state, and this process's managed
// stacks (EventPipe, through DrHook's StackInspector on its own pid), then ends this process with exit code 3.
//
// Arguments: <DrHookSnapshotTarget.dll> <the snapshot target's Program.cs> <attempts>

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Engine.Diagnostics;
using SkyOmega.DrHook.Worker;

string targetDll = Path.GetFullPath(args[0]);
string targetSource = Path.GetFullPath(args[1]);
int attempts = int.Parse(args[2], CultureInfo.InvariantCulture);
const long StepBoundMs = 30_000;

int markerLine = Array.FindIndex(File.ReadAllLines(targetSource), l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
if (markerLine == 0) { Console.WriteLine($"SNAPSHOT_HERE not found in {targetSource}"); return 2; }
// The dotnet host of this process's own runtime, as the test finds it.
string runtimeDir = Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory());
string dotnet = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(runtimeDir)))!,
    OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, .NET {Environment.Version}, {Environment.ProcessorCount} cores");
Console.WriteLine($"target: {dotnet} exec {targetDll} report-attached-on-exit-request <report>, breakpoint {Path.GetFileName(targetSource)}:{markerLine}");
Console.WriteLine($"{attempts} attempts, each a launch to the breakpoint and a stop");

var clock = Stopwatch.StartNew();
var log = new ConcurrentQueue<(long Ms, string What)>();
var sink = new TimedSink(log, clock);

// What the watchdog reads: the step under way, when it began, and the attempt's target.
string step = "start";
long stepAt = 0;
int attempt = 0, pid = 0;
void Step(string name) { Volatile.Write(ref stepAt, clock.ElapsedMilliseconds); Volatile.Write(ref step, name); }

var watchdog = new Thread(() =>
{
    while (true)
    {
        Thread.Sleep(100);
        string s = Volatile.Read(ref step);
        long began = Volatile.Read(ref stepAt);
        long ranMs = clock.ElapsedMilliseconds - began;
        if (ranMs < StepBoundMs) continue;
        Console.WriteLine($"HUNG: attempt {attempt}: '{s}' has not returned in {ranMs} ms");
        int target = Volatile.Read(ref pid);
        string state = target == 0 ? "not known yet"
            : kill(target, 0) != 0 ? "gone"
            : File.Exists($"/proc/{target}/status")
                ? "alive, " + File.ReadLines($"/proc/{target}/status").FirstOrDefault(l => l.StartsWith("State:", StringComparison.Ordinal))
                : "alive";
        Console.WriteLine($"  target {target}: {state}");
        Console.WriteLine("  events and anomalies since the step began:");
        foreach ((long ms, string what) in log) if (ms >= began) Console.WriteLine($"    +{ms - began} ms  {what}");
        Console.WriteLine("  this process's managed stacks, sampled for 1 s:");
        try
        {
            ObservationSnapshot snapshot = new StackInspector().CaptureAsync(Environment.ProcessId, 1000,
                "probe 125: where the step that did not return is", CancellationToken.None).GetAwaiter().GetResult();
            Console.WriteLine(snapshot.ToJson());
        }
        catch (Exception e) { Console.WriteLine($"  the capture failed: {e.GetType().Name}: {e.Message}"); }
        Console.WriteLine("RESULT(1): a step did not return (above)");
        Console.Out.Flush();
        Environment.Exit(3);
    }
}) { IsBackground = true, Name = "watchdog" };
watchdog.Start();

var launchMs = new List<long>();
var stopMs = new List<long>();
int asTheTest = 0, notAsTheTest = 0, targetsLeft = 0;
for (attempt = 1; attempt <= attempts; attempt++)
{
    log.Clear();
    Volatile.Write(ref pid, 0);
    string report = Path.Combine(Path.GetTempPath(), $"drhook-probe125-{Guid.NewGuid():N}.txt");
    using var session = new EngineSteppingSession(sink);

    Step("launch");
    long t0 = clock.ElapsedMilliseconds;
    string launch = await session.LaunchAsync(dotnet, ["exec", targetDll, "report-attached-on-exit-request", report],
        cwd: null, targetSource, markerLine, hypothesis: "stops in Worker.Compute", env: null, CancellationToken.None);
    long launched = clock.ElapsedMilliseconds - t0;
    string? stoppedReason;
    using (JsonDocument doc = JsonDocument.Parse(launch))
    {
        stoppedReason = doc.RootElement.TryGetProperty("stoppedReason", out JsonElement r) ? r.GetString() : null;
        if (doc.RootElement.TryGetProperty("pid", out JsonElement p)) Volatile.Write(ref pid, p.GetInt32());
    }
    if (stoppedReason != "breakpoint")
    {
        Console.WriteLine($"attempt {attempt}: launch {launched} ms did not stop at the breakpoint: {launch}");
        notAsTheTest++;
        Step("dispose after a failed launch");
        session.Dispose();
        continue;
    }

    Step("stop");
    long t1 = clock.ElapsedMilliseconds;
    string stopped = await session.StopAsync("the debugger detaches, then the running target is asked to exit", CancellationToken.None);
    long stoppedIn = clock.ElapsedMilliseconds - t1;
    Step("after the stop");
    launchMs.Add(launched);
    stopMs.Add(stoppedIn);

    string written = File.Exists(report) ? File.ReadAllText(report).Trim() : "no report";
    bool alive = kill(pid, 0) == 0;
    string anomalies = string.Join("; ", log.Where(e => e.What.StartsWith("anomaly", StringComparison.Ordinal)).Select(e => e.What));
    bool asTest = written == "attached=False";
    if (asTest) asTheTest++; else notAsTheTest++;
    if (alive) targetsLeft++;
    if (!asTest || alive || anomalies.Length > 0 || attempt <= 3 || attempt % 50 == 0)
        Console.WriteLine($"attempt {attempt}: launch {launched} ms, stop {stoppedIn} ms; {written}; the target {(alive ? "still running" : "ended")}" +
                          (anomalies.Length > 0 ? $"; {anomalies}" : "") + (asTest ? "" : $"; stop: {stopped}"));
    if (alive) { try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* gone */ } }
    try { File.Delete(report); } catch { /* best effort */ }
}
Step("done");

string Spread(List<long> ms)
{
    if (ms.Count == 0) return "none";
    var sorted = ms.Order().ToList();
    return $"{sorted[0]} / {sorted[sorted.Count / 2]} / {sorted[^1]} ms";
}
Console.WriteLine($"launch to the breakpoint, min / median / max: {Spread(launchMs)}");
Console.WriteLine($"stop, min / median / max: {Spread(stopMs)}");
Console.WriteLine($"{asTheTest} attempts as the test, {notAsTheTest} not; {targetsLeft} targets still running after their stop; {clock.Elapsed.TotalSeconds:0} s in all");
if (notAsTheTest > 0 || targetsLeft > 0) { Console.WriteLine("RESULT(1): an attempt did not end as the test expects (above)"); return 1; }
Console.WriteLine("RESULT(0): every launch and stop returned, as the test expects");
return 0;

[DllImport("libc", SetLastError = true)]
static extern int kill(int pid, int sig);

sealed class TimedSink(ConcurrentQueue<(long Ms, string What)> log, Stopwatch clock) : IDebugEventSink
{
    public void OnEvent(string name) => log.Enqueue((clock.ElapsedMilliseconds, name));
    public void OnAnomaly(EngineAnomaly anomaly) => log.Enqueue((clock.ElapsedMilliseconds, $"anomaly {anomaly.Kind}: {anomaly.Observed}"));
}
