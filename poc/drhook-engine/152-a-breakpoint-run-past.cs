#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 152 — a breakpoint that is set, and run past.
//
// Why: in probe 150, 2 `work` sessions on Windows arm64 (omega-windows and the runner, 2026-12-24) ran the test method to
// its end and ended with 0, with a line breakpoint in it. On the runner the breakpoint was bound to its line.
//
// What: probe 150's `work` sequence as far as the breakpoint: the MTP target with --debug, AttachAndOwn, Pause, the
// breakpoint at the method's loop (hit once, when the loop begins), Resume. A second breakpoint is set with it, in the
// loop's body, which runs ten times. The target is ended at the first hit, so a session is short. When the body's hit comes
// first, the locals tell which round it is, and the timeline and the threads at the first stop tell where the target was
// when the breakpoints were set. The first session's timeline is always told, to compare with.
//
// Hypotheses, one per outcome:
//   the body is hit at i = 0      the breakpoint at the loop's start alone was not in the code, or its hit was lost
//   the body is hit at i > 0      the breakpoints were set while the method already ran: late, and not a fault of theirs
//   neither is hit                no breakpoint reached the method's code, or the method had run before they were set
//
// Arguments: <the Mtp target's executable> <its source> <sessions>

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using SkyOmega.DrHook.Engine;

string exe = Path.GetFullPath(args[0]), source = Path.GetFullPath(args[1]);
int sessions = int.Parse(args[2], CultureInfo.InvariantCulture);
string[] text = File.ReadAllLines(source);
int loop = Array.FindIndex(text, l => l.Contains("TEST_RUNNING_HERE", StringComparison.Ordinal) && l.Contains("for (", StringComparison.Ordinal)) + 1;
int body = Array.FindIndex(text, loop, l => l.Contains("Thread.Sleep(30)", StringComparison.Ordinal)) + 1;
if (loop == 0 || body == 0) { Console.WriteLine($"no loop with its body in {source}"); return 2; }

Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, the debugger on .NET {Environment.Version}, "
    + $"{Environment.ProcessorCount} cores; {sessions} sessions, breakpoints at lines {loop} and {body}");

int hit = 0, late = 0, missedOnce = 0, missedBoth = 0, notRun = 0;
for (int s = 1; s <= sessions; s++)
{
    var timeline = new Timeline(Stopwatch.StartNew());
    var start = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (string a in (string[])["--debug", "--filter", "FullyQualifiedName~RunBriefObservableWork"]) start.ArgumentList.Add(a);
    using Process target = Process.Start(start)!;
    var waiting = new ManualResetEventSlim();
    DataReceivedEventHandler line = (_, e) =>
    {
        if (e.Data is null) return;
        timeline.Add($"printed: {e.Data}");
        if (Regex.IsMatch(e.Data, @"Process Id:\s*\d+")) waiting.Set();
    };
    target.OutputDataReceived += line; target.ErrorDataReceived += line;
    target.BeginOutputReadLine(); target.BeginErrorReadLine();
    try
    {
        if (!waiting.Wait(TimeSpan.FromSeconds(60))) { notRun++; Console.WriteLine($"session {s}: NOT RUN, no 'Process Id' in 60 s"); continue; }
        DebugSession session = DebugSession.AttachAndOwn(target.Id, timeline);
        timeline.Add("attached");
        try
        {
            session.Pause();
            StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(30));
            timeline.Add($"first stop: {stop?.Reason.ToString() ?? "none"}");
            if (stop is null || stop.EndsSession) { notRun++; Console.WriteLine($"session {s}: NOT RUN, the first stop was {stop?.Reason.ToString() ?? "none"}"); continue; }
            ThreadsAtStop there = session.GetThreads();
            int atLoop = session.SetBreakpointAtLine(Path.GetFileName(source), loop), inBody = session.SetBreakpointAtLine(Path.GetFileName(source), body);
            timeline.Add($"set: {string.Join("; ", session.ListBreakpoints().Select(b => $"{b.GetType().Name} {b.Id}"))}");
            do
            {
                session.Resume();
                stop = session.WaitForStop(TimeSpan.FromSeconds(60));
                timeline.Add($"stop: {stop?.Reason.ToString() ?? "none"}");
            } while (stop?.Reason is StopReason.Break or StopReason.Pause);

            string outcome;
            if (stop?.Reason == StopReason.Breakpoint)
            {
                FrameLocation at = session.GetStackFrameLocations()[0];
                string locals = string.Join(", ", session.GetLocals());
                if (at.Line == loop) { hit++; outcome = "hit"; }
                else if (Regex.IsMatch(locals, @"Name = i, [^}]*?= 0\b")) { missedOnce++; outcome = "MISSED ONCE"; }
                else { late++; outcome = "LATE"; }
                if (at.Line == loop && s > 1) continue;
                outcome += $", at {at.Display}, locals {locals}";
            }
            else { missedBoth++; outcome = $"MISSED BOTH, the stop was {stop?.Reason.ToString() ?? "none"}"; }
            Console.WriteLine($"session {s}: {outcome}; breakpoints {atLoop} and {inBody}");
            foreach (string t in timeline.Lines()) Console.WriteLine($"    {t}");
            Console.WriteLine($"    threads at the first stop ({there.WithoutManagedCode} without managed code):");
            foreach (StoppedThread t in there.Threads) Console.WriteLine($"      {t.Id} {t.Name}: {string.Join(" < ", t.Frames.Take(12).Select(f => f.Display))}");
        }
        finally
        {
            // Ended here and not by the session: a detach that lets the target run on would add its end to every session.
            if (!target.HasExited) target.Kill();
            session.Dispose();
        }
    }
    catch (Exception e) { notRun++; Console.WriteLine($"session {s}: NOT RUN, {e.GetType().Name}: {e.Message}"); }
    finally { if (!target.HasExited) target.Kill(entireProcessTree: true); }
}
Console.WriteLine($"RESULT: {sessions} sessions, {hit} hit at the loop's start, {missedOnce} hit first in the body's first round, {late} later in the loop, {missedBoth} hit nowhere, {notRun} not run");
return hit == sessions ? 0 : 1;

sealed class Timeline(Stopwatch clock) : IDebugEventSink
{
    private readonly List<string> _lines = [];
    public void Add(string what) { lock (_lines) _lines.Add($"{clock.ElapsedMilliseconds,6} ms {what}"); }
    public string[] Lines() { lock (_lines) return [.. _lines]; }
    public void OnEvent(string name) { if (name is not ("LoadModule" or "LoadAssembly" or "LoadClass" or "NameChange")) Add($"event {name}"); }
    public void OnAnomaly(EngineAnomaly a) => Add($"anomaly {a.Kind} at {a.Operation}: {a.Observed}");
}
