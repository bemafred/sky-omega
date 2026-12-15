#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 126 — does a breakpoint removed at a stop still stop the session?
//
// Why: DebugSession.RemoveBreakpoint deactivates a breakpoint with ICorDebugBreakpoint::Activate(FALSE), ignoring its
// HRESULT, then releases it and drops its entry. WaitForStop surfaces a Breakpoint stop whose breakpoint has no entry as
// a Breakpoint stop. So a removed breakpoint that still fires stops the session as if it were set. Two ways it could
// fire: the deactivation did not take, or another thread hit it before the removal and ICorDebug delivers that hit
// after the Continue that follows the removal (a callback ICorDebug holds while the process is stopped is dispatched at
// the next Continue). CI 49404565285: WorkerTest's discard journaled the target's last state as a Breakpoint stop at the
// line whose breakpoint drhook_break_clear had removed; whether that was such a hit, or the launch's own stop reported
// before the worker said "running", the log did not tell.
//
// What: a target with <threads> threads, each calling Visit in a loop with nothing between the calls, launched held at
// the load of System.Private.CoreLib, the first module. Round 0, at that hold: set the breakpoint at REMOVED_HERE, whose
// module has not loaded, so it is pending; remove it at once; run 1 s, then pause. Each later round: at a stop, set the
// breakpoint; resume; take its first hit; remove it; resume; wait 300 ms; pause, and take the Pause stop. Every stop
// between a removal and the Pause stop is a hit of the removed breakpoint, and Visit's argument `worker` says on which
// thread: the first hit's (the deactivation did not take, or that thread hit it again) or another's.
//
// Hypothesis: with one thread, no Breakpoint stop follows a removal (Activate(FALSE) takes). With several, hits that
// other threads made before the removal are delivered after it, and WaitForStop surfaces them as Breakpoint stops.
// Falsified by a Breakpoint stop after a removal with one thread, or by none in every round with several (ICorDebug
// then drops a deactivated breakpoint's pending hits, or none were pending). Round 0 asks whether RemoveBreakpoint sees
// a pending breakpoint; DebugSession keeps those apart from the set ones. Anomalies the engine raises are printed as
// they come. When a step outlives 60 s, a watchdog prints it with this process's managed stacks (EventPipe, through
// DrHook's StackInspector on its own pid) and ends this process with exit code 3. A round that takes over 1 s is
// printed. Linux, macOS and Windows.
//
// Arguments: <threads> <rounds>. Run from poc/drhook-engine: dotnet run --no-cache 126-removed-breakpoint-smoke.cs 8 200

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Engine.Diagnostics;

int threads = int.Parse(args[0], CultureInfo.InvariantCulture);
int rounds = int.Parse(args[1], CultureInfo.InvariantCulture);
string source = Path.GetFullPath("126-removed-breakpoint-target.cs");
if (!File.Exists(source)) { Console.WriteLine($"no target at {source}: run from poc/drhook-engine"); return 2; }
int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("REMOVED_HERE", StringComparison.Ordinal)) + 1;
// <root>/shared/Microsoft.NETCore.App/<version>/ -> <root>/dotnet, the host of this process's own runtime.
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(
    Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");

var build = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
foreach (string a in new[] { "build", source, "-c", "Debug", "-v:m" }) build.ArgumentList.Add(a);
string? dll = null;
using (Process b = Process.Start(build)!)
{
    string output = b.StandardOutput.ReadToEnd();
    b.StandardError.ReadToEnd();
    b.WaitForExit();
    foreach (string line in output.Split('\n'))
    {
        int arrow = line.IndexOf("-> ", StringComparison.Ordinal);
        if (arrow >= 0 && line.TrimEnd().EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) dll = line[(arrow + 3)..].Trim();
    }
    if (dll is null) { Console.WriteLine($"the target did not build:\n{output}"); return 2; }
}
int seconds = 60 + rounds;
Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, .NET {Environment.Version}, {Environment.ProcessorCount} cores");
Console.WriteLine($"target: {dll} with {threads} thread(s), ending by itself after {seconds} s; breakpoint at {Path.GetFileName(source)}:{marker}; {rounds} rounds");

var clock = Stopwatch.StartNew();
string step = "launch";
long stepAt = 0;
void Step(string name) { Volatile.Write(ref stepAt, clock.ElapsedMilliseconds); Volatile.Write(ref step, name); }
new Thread(() =>
{
    while (true)
    {
        Thread.Sleep(200);
        long ranMs = clock.ElapsedMilliseconds - Volatile.Read(ref stepAt);
        if (ranMs < 60_000) continue;
        Console.WriteLine($"'{Volatile.Read(ref step)}' has not returned in {ranMs} ms; this process's managed stacks, sampled for 1 s:");
        try
        {
            ObservationSnapshot snapshot = new StackInspector().CaptureAsync(Environment.ProcessId, 1000,
                "probe 126: where the step that did not return is", CancellationToken.None).GetAwaiter().GetResult();
            Console.WriteLine(snapshot.ToJson());
        }
        catch (Exception e) { Console.WriteLine($"the capture failed: {e.GetType().Name}: {e.Message}"); }
        Console.WriteLine($"RESULT(3): '{Volatile.Read(ref step)}' has not returned in {ranMs} ms");
        Console.Out.Flush();
        Environment.Exit(3);
    }
}) { IsBackground = true, Name = "watchdog" }.Start();

DebugSession session = DebugSession.Launch(dotnetHost, new[] { "exec", dll, threads.ToString(CultureInfo.InvariantCulture), seconds.ToString(CultureInfo.InvariantCulture) },
    Path.GetDirectoryName(dll), new PrintingSink(clock), entryModule: "System.Private.CoreLib");
int completed = 0, strays = 0, straysOnFirstThread = 0, roundsWithStrays = 0, otherStops = 0, earlyStops = 0;
string? failure = null;
try
{
    Step("setup stop");
    StopInfo? setup = session.WaitForStop(TimeSpan.FromSeconds(15));
    if (setup is null || setup.EndsSession) failure = $"no setup stop: {setup?.Reason.ToString() ?? "none within 15 s"}";

    // Round 0: at the setup stop, set the breakpoint and remove it at once. The launch holds the target at the load of
    // System.Private.CoreLib, the first module, so the target's own module has not loaded and the breakpoint is
    // pending, and bound when its module loads. Until the DrHook audit's item 9 (2026-12-15) a pending breakpoint was not
    // listed, and this probe told the two apart by the count; now the list gives each one's kind. One second of running follows, then a Pause; every stop on
    // the way is a hit of the removed breakpoint.
    if (failure is null)
    {
        Step("round 0");
        int early = session.SetBreakpointAtLine(source, marker);
        string state = session.ListBreakpoints() is [LineBreakpointInfo] ? "bound" : "pending";
        bool earlyRemoved = session.RemoveBreakpoint(early);
        long removedAt = clock.ElapsedMilliseconds;
        session.Resume();
        var firstStops = new List<string>();
        bool paused = false;
        while (true)
        {
            long left = removedAt + 1000 - clock.ElapsedMilliseconds;
            if (!paused && left <= 0) { session.Pause(); paused = true; }
            StopInfo? stop = session.WaitForStop(paused ? TimeSpan.FromSeconds(10) : TimeSpan.FromMilliseconds(left));
            if (stop is null)
            {
                if (paused) { failure = "round 0: no Pause stop within 10 s"; break; }
                continue;
            }
            if (stop.Reason == StopReason.Pause) break;
            if (stop.EndsSession) { failure = $"round 0: the session ended: {stop.Reason}"; break; }
            earlyStops++;
            if (firstStops.Count < 3) firstStops.Add($"{stop.Reason} at +{clock.ElapsedMilliseconds - removedAt} ms");
            session.Resume();
        }
        Console.WriteLine($"round 0: set at the setup stop, {state}; RemoveBreakpoint returned {earlyRemoved}; after the removal: "
            + (earlyStops == 0 ? "no stop" : $"{earlyStops} stops, the first {string.Join("; ", firstStops)}"));
        // A breakpoint the removal missed has bound by now. It is removed again, so that round 1 starts with none.
        foreach (BreakpointInfo still in session.ListBreakpoints())
            Console.WriteLine($"round 0: breakpoint {still.Id} is still set; removed again: {session.RemoveBreakpoint(still.Id)}");
    }

    for (int round = 1; failure is null && round <= rounds; round++)
    {
        long roundAt = clock.ElapsedMilliseconds;
        Step($"round {round}: set the breakpoint");
        int id = session.SetBreakpointAtLine(source, marker);
        if (id == 0) { failure = $"round {round}: the breakpoint did not bind"; break; }
        Step($"round {round}: resume to the breakpoint");
        session.Resume();
        Step($"round {round}: its first hit");
        StopInfo? first = session.WaitForStop(TimeSpan.FromSeconds(10));
        if (first is not { Reason: StopReason.Breakpoint }) { failure = $"round {round}: the first stop was {first?.Reason.ToString() ?? "none within 10 s"}"; break; }
        long firstAt = clock.ElapsedMilliseconds - roundAt;
        Step($"round {round}: read the stop's thread and remove the breakpoint");
        object? firstWorker = session.GetArguments().FirstOrDefault(a => a.Name == "worker").RawValue;
        if (!session.RemoveBreakpoint(id) || session.ListBreakpoints().Count != 0) { failure = $"round {round}: the removal failed"; break; }
        long removedAt = clock.ElapsedMilliseconds;
        Step($"round {round}: resume after the removal");
        session.Resume();

        // 300 ms with the breakpoint removed, then a Pause. Every Breakpoint stop on the way is a hit of the removed
        // breakpoint; each is recorded and resumed.
        Step($"round {round}: after the removal");
        var after = new List<string>();
        bool paused = false;
        while (true)
        {
            long left = removedAt + 300 - clock.ElapsedMilliseconds;
            if (!paused && left <= 0) { Step($"round {round}: the Pause stop"); session.Pause(); paused = true; }
            StopInfo? stop = session.WaitForStop(paused ? TimeSpan.FromSeconds(10) : TimeSpan.FromMilliseconds(left));
            if (stop is null)
            {
                if (paused) { failure = $"round {round}: no Pause stop within 10 s"; break; }
                continue;
            }
            if (stop.Reason == StopReason.Pause) break;
            if (stop.EndsSession) { failure = $"round {round}: the session ended: {stop.Reason}"; break; }
            if (stop.Reason == StopReason.Breakpoint)
            {
                object? worker = session.GetArguments().FirstOrDefault(a => a.Name == "worker").RawValue;
                strays++;
                if (Equals(worker, firstWorker)) straysOnFirstThread++;
                after.Add($"Breakpoint on worker {worker} at +{clock.ElapsedMilliseconds - removedAt} ms{(paused ? ", after the Pause" : "")}");
            }
            else
            {
                otherStops++;
                after.Add($"{stop.Reason} at +{clock.ElapsedMilliseconds - removedAt} ms");
            }
            session.Resume();
        }
        if (failure is not null) break;
        completed++;
        long roundMs = clock.ElapsedMilliseconds - roundAt;
        if (roundMs > 1000) Console.WriteLine($"round {round}: took {roundMs} ms, its first hit at +{firstAt} ms");
        if (after.Count > 0)
        {
            roundsWithStrays++;
            Console.WriteLine($"round {round}: first hit on worker {firstWorker}; after the removal: {string.Join("; ", after)}");
        }
    }
}
catch (Exception e)
{
    failure = $"{e.GetType().Name}: {e.Message}";
}
finally
{
    Step("dispose");
    session.Dispose();
}

Console.WriteLine($"round 0: {earlyStops} stops after the removal; rounds completed {completed} of {rounds}; stops after a removal: {strays} Breakpoint stops in {roundsWithStrays} rounds, {straysOnFirstThread} of them on the first hit's thread; {otherStops} other stops");
if (failure is not null)
{
    Console.WriteLine($"RESULT(2): {failure}");
    return 2;
}
Console.WriteLine(strays + earlyStops == 0
    ? "RESULT(0): no stop came after a removal"
    : $"RESULT(1): a removed breakpoint stopped the session: {earlyStops} times after round 0, {strays} times in {roundsWithStrays} of {completed} rounds");
return 0;

sealed class PrintingSink(Stopwatch clock) : IDebugEventSink
{
    public void OnEvent(string name) { }

    public void OnAnomaly(EngineAnomaly anomaly)
    {
        try { Console.WriteLine($"anomaly at {clock.ElapsedMilliseconds} ms: {anomaly.Kind} in {anomaly.Operation}: {anomaly.Observed} (expected {anomaly.Expected})"); }
        catch (Exception) { /* must not throw */ }
    }
}
