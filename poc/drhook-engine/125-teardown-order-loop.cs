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
// by every step returning within 30 s. Evidence of this process from inside it only (ADR-016 Step 0): when a step outlives
// its 30 s bound, a watchdog thread prints the events since the step began and this process's managed stacks (EventPipe,
// through DrHook's StackInspector on its own pid), then ends this process with exit code 3. The target is read from
// outside before that: its threads, mapped libraries and debugger pipes on Linux (/proc), and a full dump its own runtime
// writes when asked (probe125-target-<pid>.dmp in the working directory).
//
// First run, omega-ubuntu, 400 attempts: attempt 360's launch saw no setup stop in 10 s, its cleanup's detach no
// CreateProcess callback in 5 s, and then blocked in Quiesce (ICorDebugController::Stop). The target, dumped after this
// process had ended, was held in runtime startup for its debugger: EEStartup -> PublishAppDomainAndInformDebugger ->
// Thread::WaitSuspendEventsHelper.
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
        Console.WriteLine($"  target {target}: {(target == 0 ? "not known yet" : kill(target, 0) != 0 ? "gone" : "alive")}");
        // How far the target's runtime got, read from outside it (Linux): its threads' states and what each waits in,
        // which runtime libraries it has mapped, and whether its debugger transport and diagnostics socket exist.
        if (target != 0 && Directory.Exists($"/proc/{target}/task"))
        {
            try
            {
                Console.WriteLine($"    {File.ReadLines($"/proc/{target}/status").First(l => l.StartsWith("State:", StringComparison.Ordinal))}");
                foreach (string task in Directory.GetDirectories($"/proc/{target}/task").Order())
                {
                    string[] stat = File.ReadAllText($"{task}/stat").Split(") ");
                    string comm = File.ReadAllText($"{task}/comm").Trim();
                    string wchan = File.Exists($"{task}/wchan") ? File.ReadAllText($"{task}/wchan").Trim() : "?";
                    Console.WriteLine($"    thread {Path.GetFileName(task)} {comm}: {stat[^1].Split(' ')[0]}, waits in {wchan}");
                }
                string[] maps = File.ReadAllLines($"/proc/{target}/maps");
                foreach (string lib in new[] { "libcoreclr.so", "libclrjit.so", "System.Private.CoreLib.dll", "DrHookSnapshotTarget.dll", "libmscordaccore.so" })
                    Console.WriteLine($"    {lib}: {(maps.Any(m => m.EndsWith(lib, StringComparison.Ordinal)) ? "mapped" : "not mapped")}");
                foreach (string f in Directory.GetFiles(Path.GetTempPath(), $"clr-debug-pipe-{target}-*")
                             .Concat(Directory.GetFiles(Path.GetTempPath(), $"dotnet-diagnostic-{target}-*")))
                    Console.WriteLine($"    {f}");
            }
            catch (Exception e) { Console.WriteLine($"    reading /proc failed: {e.GetType().Name}: {e.Message}"); }
        }
        // A full dump of the target, written by its own runtime when asked through its diagnostics socket (as probe
        // 118 did): its native stacks, read afterwards with libcoreclr's symbols. The target, never this process.
        if (target != 0 && kill(target, 0) == 0)
        {
            string dumpPath = Path.GetFullPath($"probe125-target-{target}.dmp");
            Task write = Task.Run(() => new Microsoft.Diagnostics.NETCore.Client.DiagnosticsClient(target)
                .WriteDump(Microsoft.Diagnostics.NETCore.Client.DumpType.Full, dumpPath));
            try
            {
                Console.WriteLine(write.Wait(60_000)
                    ? $"  the target's dump: {dumpPath}, {new FileInfo(dumpPath).Length} bytes"
                    : "  the target's runtime did not write a dump within 60 s");
            }
            catch (Exception e) { Console.WriteLine($"  the target's dump failed: {e.GetBaseException().GetType().Name}: {e.GetBaseException().Message}"); }
        }
        // The target's own managed stacks, through its diagnostics socket, if its runtime answers within 5 s.
        if (target != 0 && kill(target, 0) == 0)
        {
            Task<ObservationSnapshot> capture = new StackInspector().CaptureAsync(target, 1000,
                "probe 125: where the target is while the launch does not return", CancellationToken.None);
            try
            {
                if (capture.Wait(5000)) { Console.WriteLine("  the target's managed stacks, sampled for 1 s:"); Console.WriteLine(capture.Result.ToJson()); }
                else Console.WriteLine("  the target's runtime did not answer a stack capture within 5 s");
            }
            catch (Exception e) { Console.WriteLine($"  the target's capture failed: {e.GetBaseException().GetType().Name}: {e.GetBaseException().Message}"); }
        }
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
    // The target's pid as soon as the launch has spawned and attached to it, before the launch returns.
    session.TargetKnown += (p, _, _) => Volatile.Write(ref pid, p);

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
    // An ended target the session has not reaped yet still answers kill(pid, 0): give the reaper a second.
    bool alive = kill(pid, 0) == 0;
    for (int waited = 0; alive && waited < 1000; waited += 20) { Thread.Sleep(20); alive = kill(pid, 0) == 0; }
    string anomalies = string.Join("; ", log.Where(e => e.What.StartsWith("anomaly", StringComparison.Ordinal)).Select(e => e.What));
    bool asTest = written == "attached=False";
    if (asTest) asTheTest++; else notAsTheTest++;
    if (alive) targetsLeft++;
    if (!asTest || alive || anomalies.Length > 0 || attempt <= 3 || attempt % 50 == 0)
    {
        // This process's open file descriptors, and on Linux how many are a target's debugger pipes (clr-debug-pipe-*),
        // which every target it launches next inherits.
        string[] fds = Directory.GetFileSystemEntries(OperatingSystem.IsLinux() ? "/proc/self/fd" : "/dev/fd");
        string pipes = OperatingSystem.IsLinux()
            ? $", {fds.Count(f => new FileInfo(f).LinkTarget?.Contains("clr-debug-pipe-", StringComparison.Ordinal) == true)} of them debugger pipes"
            : "";
        Console.WriteLine($"attempt {attempt}: launch {launched} ms, stop {stoppedIn} ms; {written}; the target {(alive ? "still running" : "ended")}; " +
                          $"{fds.Length} open fds{pipes}" + (anomalies.Length > 0 ? $"; {anomalies}" : "") + (asTest ? "" : $"; stop: {stopped}"));
    }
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
