#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 132 — does an attach to a target that starts threads as it collects succeed, with a session of GC events first?
//
// Why: ADR-019's question 2. On 2026-12-21 a drhook_attach to such a target failed: no synchronized stop came within 10 s,
// while one of its beats took 25.9 s, and after the detach every beat took about 1 ms (finding 129). A session of GC events
// keeps that stall away under a launch (finding 130). Opened before the debugger attaches, does it let the attach through?
//
// What: 132-monitor-at-attach-target.cs runs beats (a thread, a collection) for <seconds>, started so that it is not this
// process's child (finding 87). After 1 s of beats the probe attaches and does what drhook-worker's attach does: wait 5 s
// for a stop, ask for a pause if none came, wait 5 s more; then set a breakpoint on the beat and run to it. It clears the
// breakpoint, lets the target run 3 s, and detaches. Two cases, <runs> runs each: with no session, and with a session of GC
// events opened first and kept until after the detach. Per run: how long each part took, the longest beat before, during and
// after the attach, and whether the target ran on to its own end.
//
// Hypothesis: with no session some attaches get no synchronized stop, or a beat over 1 s comes while attached; with the
// session first every attach reaches its breakpoint and no beat takes over 1 s. In both the target runs to its own end.
// Falsified by an attach that fails, or a beat over 1 s, with the session first.
//
// Arguments: [runs] (default 5) [seconds] (default 12) [case] (one case by name, or "all", the default). Run from
// poc/drhook-engine.

using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Tracing;
using SkyOmega.DrHook.Engine;

int runs = args.Length > 0 ? int.Parse(args[0], CultureInfo.InvariantCulture) : 5;
int seconds = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 12;
string? only = args.Length > 2 && args[2] != "all" ? args[2] : null;
string source = Path.GetFullPath("132-monitor-at-attach-target.cs");
if (!File.Exists(source)) { Console.WriteLine($"no target at {source}: run from poc/drhook-engine"); return 2; }
int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("BEAT_HERE", StringComparison.Ordinal)) + 1;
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
Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, .NET {Environment.Version}, {Environment.ProcessorCount} cores");
Console.WriteLine($"target: {dll}, {seconds} s of beats; breakpoint at line {marker}; {runs} runs a case");

// A run that has not ended in 150 s ends the probe: the native calls are not bounded.
var clock = Stopwatch.StartNew();
string step = "build";
long stepAt = 0;
new Thread(() =>
{
    while (true)
    {
        Thread.Sleep(200);
        long ranMs = clock.ElapsedMilliseconds - Volatile.Read(ref stepAt);
        if (ranMs < 150_000) continue;
        Console.WriteLine($"RESULT(3): '{Volatile.Read(ref step)}' has not returned in {ranMs} ms");
        Console.Out.Flush();
        Environment.Exit(3);
    }
}) { IsBackground = true, Name = "watchdog" }.Start();

EventPipeProvider[] gcEvents = [new EventPipeProvider("Microsoft-Windows-DotNETRuntime", EventLevel.Informational, 0x1)];
var summary = new List<string>();
foreach (string c in new[] { "no session", "session first" })
{
    if (only is not null && c != only) continue;
    int reachedBreakpoint = 0, slowRuns = 0, ownEnd = 0;
    double worstAttached = 0, worstToStop = 0;
    for (int run = 1; run <= runs; run++)
    {
        Volatile.Write(ref stepAt, clock.ElapsedMilliseconds); step = $"{c}, run {run}";
        string report = Path.Combine(Path.GetTempPath(), $"probe132-{Guid.NewGuid():N}.txt");
        string[] targetArgs = ["exec", dll, seconds.ToString(CultureInfo.InvariantCulture), report];
        int pid;
        if (OperatingSystem.IsWindows())
        {
            var direct = new ProcessStartInfo(dotnetHost) { UseShellExecute = false };
            foreach (string a in targetArgs) direct.ArgumentList.Add(a);
            using Process p = Process.Start(direct)!;
            pid = p.Id;
        }
        else
        {
            // The shell starts it in the background, says its pid and ends, so the target's parent is not this process.
            var shell = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, RedirectStandardOutput = true };
            foreach (string a in new[] { "-c", "\"$0\" \"$@\" >/dev/null 2>&1 & echo $!", dotnetHost }.Concat(targetArgs)) shell.ArgumentList.Add(a);
            using Process p = Process.Start(shell)!;
            pid = int.Parse(p.StandardOutput.ReadLine()!, CultureInfo.InvariantCulture);
            p.WaitForExit();
        }
        var waited = Stopwatch.StartNew();
        while (waited.ElapsedMilliseconds < 15_000 && !(File.Exists(report) && new FileInfo(report).Length > 0)) Thread.Sleep(20);
        Thread.Sleep(1000);

        EventPipeSession? pipe = null;
        Thread? reader = null;
        int events = 0;
        double openMs = 0;
        if (c == "session first")
        {
            var opening = Stopwatch.StartNew();
            pipe = new DiagnosticsClient(pid).StartEventPipeSession(gcEvents, requestRundown: false, circularBufferMB: 16);
            openMs = opening.Elapsed.TotalMilliseconds;
            EventPipeSession opened = pipe;
            reader = new Thread(() =>
            {
                try
                {
                    using var stream = new EventPipeEventSource(opened.EventStream);
                    stream.AllEvents += _ => events++;
                    stream.Process();
                }
                catch (Exception) { /* the stream ends with the session or the target */ }
            }) { IsBackground = true, Name = "session reader" };
            reader.Start();
        }

        long attachedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var part = Stopwatch.StartNew();
        string outcome, setupStop = "none";
        double attachMs = 0, toStopMs = 0, toBreakpointMs = 0, detachMs;
        DebugSession session = DebugSession.Attach(pid, new AnomalySink(clock));
        try
        {
            attachMs = part.Elapsed.TotalMilliseconds;
            StopInfo? setup = session.WaitForStop(TimeSpan.FromSeconds(5));
            setupStop = setup is null ? "a pause, asked after 5 s" : $"{setup.Reason}";
            if (setup is null) { session.Pause(); setup = session.WaitForStop(TimeSpan.FromSeconds(5)); }
            toStopMs = part.Elapsed.TotalMilliseconds;
            if (setup is null) outcome = "no synchronized stop within 10 s";
            else
            {
                session.SetBreakpointAtLine(source, marker);
                session.Resume();
                StopInfo? hit = session.WaitForStop(TimeSpan.FromSeconds(30));
                toBreakpointMs = part.Elapsed.TotalMilliseconds;
                if (hit is { Reason: StopReason.Breakpoint })
                {
                    outcome = "reached its breakpoint";
                    reachedBreakpoint++;
                    session.ClearBreakpoints();
                    session.Resume();
                    session.WaitForStop(TimeSpan.FromSeconds(3));
                }
                else outcome = hit is null ? "no breakpoint within 30 s" : $"a {hit.Reason} stop instead of the breakpoint";
            }
        }
        finally
        {
            var detaching = Stopwatch.StartNew();
            session.Dispose();
            detachMs = detaching.Elapsed.TotalMilliseconds;
        }
        long detachedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        // The target runs on to its own end; it is killed only if that does not come.
        waited.Restart();
        bool ended = false;
        while (!ended && waited.ElapsedMilliseconds < 60_000)
        {
            Thread.Sleep(50);
            try { using Process target = Process.GetProcessById(pid); ended = target.HasExited; }
            catch (ArgumentException) { ended = true; }
        }
        if (!ended) { using Process target = Process.GetProcessById(pid); target.Kill(); }
        if (pipe is not null)
        {
            try { pipe.Stop(); }
            catch (Exception ex) when (ex is ServerNotAvailableException or ServerErrorException or IOException or TimeoutException) { /* the target has ended */ }
            reader?.Join(10_000);
            pipe.Dispose();
        }

        string[] reported = File.Exists(report) ? File.ReadAllLines(report) : [];
        try { File.Delete(report); } catch (IOException) { }
        var beats = reported.Where(l => l.StartsWith("beat ", StringComparison.Ordinal)).Select(l => l.Split(' '))
            .Select(p => (At: long.Parse(p[2], CultureInfo.InvariantCulture), Ms: double.Parse(p[3], CultureInfo.InvariantCulture))).ToArray();
        // A beat belongs to the attach when any of it overlaps the time between the attach and the detach.
        double before = beats.Where(b => b.At + b.Ms < attachedAt).Select(b => b.Ms).DefaultIfEmpty(0).Max();
        double during = beats.Where(b => b.At + b.Ms >= attachedAt && b.At <= detachedAt).Select(b => b.Ms).DefaultIfEmpty(0).Max();
        double after = beats.Where(b => b.At > detachedAt).Select(b => b.Ms).DefaultIfEmpty(0).Max();
        bool toItsEnd = reported.LastOrDefault() == "end";
        if (toItsEnd) ownEnd++;
        if (during > 1000) slowRuns++;
        worstAttached = Math.Max(worstAttached, during);
        worstToStop = Math.Max(worstToStop, toStopMs);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{c}, run {run}: {outcome}; attach {attachMs:F0} ms, first stop at {toStopMs:F0} ms ({setupStop}), breakpoint at {toBreakpointMs:F0} ms, detach {detachMs:F0} ms; {beats.Length} beats, the longest before {before:F1} ms, attached {during:F1} ms, after {after:F1} ms; {(toItsEnd ? "the target ran to its own end" : ended ? "the target ended early" : "the target did not end within 60 s; killed")}{(pipe is null ? "" : $"; session open in {openMs:F0} ms, {events} events")}"));
    }
    summary.Add(string.Create(CultureInfo.InvariantCulture,
        $"{c}: {reachedBreakpoint} of {runs} attaches reached the breakpoint; {slowRuns} of {runs} had a beat over 1 s while attached, the longest {worstAttached:F1} ms; the slowest first stop {worstToStop:F0} ms; {ownEnd} of {runs} targets ran to their own end"));
}
Console.WriteLine();
foreach (string line in summary) Console.WriteLine(line);
Console.WriteLine("RESULT(0): every run completed");
return 0;

sealed class AnomalySink(Stopwatch clock) : IDebugEventSink
{
    public void OnEvent(string name) { }
    public void OnAnomaly(EngineAnomaly anomaly) =>
        Console.WriteLine($"  anomaly at {clock.ElapsedMilliseconds} ms: {anomaly.Kind} {anomaly.Operation}: {anomaly.Observed}");
}
