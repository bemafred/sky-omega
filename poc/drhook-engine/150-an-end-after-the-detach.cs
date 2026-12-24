#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 150 — a target that has not ended 5 s after the detach: AnomalyInjectionTest.AttachAndOwn_MtpTarget_
// GetLocalsExcessiveDepth on the Windows x64 runner, 2026-12-24 (CI run 51480805635). Windows only.
//
// Why: the test ends the target if it lives 5 s after Dispose, and says nothing about it. So its log cannot tell a target
// that ends late from one that never ends.
//
// What: the test's own sequence, many times: the MTP target with --debug, AttachAndOwn, a stop, GetLocals(999), Resume,
// Dispose. Then up to 60 s for the target's own end. `break` lets go at the runner's Debugger.Break, as the test does;
// `work` lets go inside the test method, as its siblings do since def7c998. A target that lives after 60 s is dumped, with
// the lines it printed, and ended. One that ends with another code than 0 is told with its lines.
//
// Hypothesis: a failure is the held target of findings 118 and 119. mscordbi's detach closes a handle value in the target
// twice, and the target has reused it. It then never ends, or it crashes. Refuted if the ends over 5 s all come by
// themselves within 60 s with code 0: then the target is late, and the test's bound is wrong.
//
// Arguments: <DrHook.Engine.IntegrationTargets.Mtp.exe> <its source> <break|work> <sessions> <directory for dumps>

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Diagnostics.NETCore.Client;
using SkyOmega.DrHook.Engine;

if (!OperatingSystem.IsWindows()) { Console.WriteLine("Windows only: elsewhere the detach is followed by SIGTERM"); return 2; }
string exe = Path.GetFullPath(args[0]), source = Path.GetFullPath(args[1]), where = args[2], dumps = Path.GetFullPath(args[4]);
int sessions = int.Parse(args[3], CultureInfo.InvariantCulture);
if (where is not ("break" or "work")) { Console.WriteLine("break or work"); return 2; }
int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("TEST_RUNNING_HERE", StringComparison.Ordinal) && l.Contains("for (", StringComparison.Ordinal)) + 1;
if (marker == 0) { Console.WriteLine($"no TEST_RUNNING_HERE in {source}"); return 2; }
Directory.CreateDirectory(dumps);

Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, the debugger on .NET {Environment.Version}, "
    + $"DOTNET_ROLL_FORWARD '{Environment.GetEnvironmentVariable("DOTNET_ROLL_FORWARD")}', {Environment.ProcessorCount} cores; {sessions} sessions, letting go at the {where}");

int held = 0, failed = 0, late = 0, notRun = 0;
var ends = new List<double>();
for (int s = 1; s <= sessions; s++)
{
    var start = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (string a in (string[])["--debug", "--filter", "FullyQualifiedName~RunBriefObservableWork"]) start.ArgumentList.Add(a);
    using Process target = Process.Start(start)!;
    var printed = new List<string>();
    var waiting = new ManualResetEventSlim();
    DataReceivedEventHandler line = (_, e) =>
    {
        if (e.Data is null) return;
        lock (printed) printed.Add($"{DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)} {e.Data}");
        if (Regex.IsMatch(e.Data, @"Process Id:\s*\d+")) waiting.Set();
    };
    target.OutputDataReceived += line; target.ErrorDataReceived += line;
    target.BeginOutputReadLine(); target.BeginErrorReadLine();
    try
    {
        if (!waiting.Wait(TimeSpan.FromSeconds(60))) { notRun++; Console.WriteLine($"session {s}: NOT RUN, no 'Process Id' in 60 s"); continue; }
        var anomalies = new BoundedAnomalySink(BoundedAnomalySink.SessionCapacity);
        DebugSession session = DebugSession.AttachAndOwn(target.Id, anomalies);
        StopReason? stop;
        try
        {
            if (where == "work")
            {
                session.Pause();
                stop = session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason;
                session.SetBreakpointAtLine(Path.GetFileName(source), marker);
                do { session.Resume(); stop = session.WaitForStop(TimeSpan.FromSeconds(60))?.Reason; } while (stop is StopReason.Break or StopReason.Pause);
                if (stop == StopReason.Breakpoint) session.ClearBreakpoints();
            }
            else stop = session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason;
            if (stop != (where == "work" ? StopReason.Breakpoint : StopReason.Break)) 
            {
                notRun++;
                Console.WriteLine($"session {s}: NOT RUN, the stop was {stop?.ToString() ?? "none"}; {(target.WaitForExit(5000) ? $"it ended with 0x{target.ExitCode:X8}" : "it lives")}");
                Console.WriteLine($"    breakpoints: {string.Join(", ", session.ListBreakpoints())}");
                lock (printed) foreach (string p in printed) Console.WriteLine($"    | {p}");
                foreach (EngineAnomaly a in anomalies.Drain().Anomalies) Console.WriteLine($"    anomaly {a.Kind} at {a.Operation}: {a.Observed}");
                continue;
            }
            _ = session.GetLocals(depth: 999);
            session.Resume();
        }
        finally { session.Dispose(); }

        string letGo = DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
        long since = Stopwatch.GetTimestamp();
        bool ended = target.WaitForExit(60_000);
        double ms = Stopwatch.GetElapsedTime(since).TotalMilliseconds;
        if (ended) ends.Add(ms);
        if (ended && target.ExitCode == 0 && ms <= 5000) continue;

        if (!ended) held++; else if (target.ExitCode != 0) failed++; else late++;
        Console.WriteLine($"session {s}: {(ended ? $"ended after {ms:0} ms with 0x{target.ExitCode:X8}" : "HELD, alive after 60 s")}; let go at {letGo}");
        lock (printed) foreach (string p in printed) Console.WriteLine($"    | {p}");
        foreach (EngineAnomaly a in anomalies.Drain().Anomalies.Where(a => a.Kind != AnomalyKind.DepthClamped)) Console.WriteLine($"    anomaly {a.Kind} at {a.Operation}: {a.Observed}");
        if (!ended && held <= 3)
        {
            string dump = Path.Combine(dumps, $"p150-{where}-{target.Id}.dmp");
            try { new DiagnosticsClient(target.Id).WriteDumpAsync(DumpType.WithHeap, dump, false, new CancellationTokenSource(TimeSpan.FromSeconds(60)).Token).Wait(); Console.WriteLine($"    dump: {dump}"); }
            catch (Exception e) { Console.WriteLine($"    no dump: {e.GetBaseException().Message}"); }
        }
    }
    catch (Exception e) { notRun++; Console.WriteLine($"session {s}: NOT RUN, {e.GetType().Name}: {e.Message}"); }
    finally { if (!target.HasExited) target.Kill(entireProcessTree: true); }
    if (s % 50 == 0) Console.WriteLine($"{s} sessions: {held} held, {failed} failed, {late} late, {notRun} not run");
}
ends.Sort();
string At(double q) => ends.Count == 0 ? "-" : ends[(int)Math.Min(ends.Count - 1, q * ends.Count)].ToString("0", CultureInfo.InvariantCulture);
Console.WriteLine($"RESULT {where}: {sessions} sessions, {held} held, {failed} ended with another code than 0, {late} ended by themselves after more than 5 s, {notRun} not run; "
    + $"ends after the detach: median {At(0.5)} ms, 95th percentile {At(0.95)} ms, longest {At(1)} ms");
return held + failed + late + notRun == 0 ? 0 : 1;
