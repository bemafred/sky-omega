#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 156 — why does a session of GC events sometimes miss collections?
//
// Why: two failures in CI. GcMonitorTest on Windows x64 (run 51544460796): 13 of a target's 20 collections counted, with
// 20,127 restarted suspensions in a pause of 32 ms altogether. NettraceReaderTests on macOS x64 (run 51724081541): 24
// events of 5 collections in the test's own process, none of them a collection's start.
//
// What: three parts. Every trace is copied raw and read afterwards with TraceEvent, not with the engine's own reader.
// - "flood": 133-monitor-latency-target.cs under DebugSession, a new thread at each collection, so that suspensions
//   are begun again thousands of times (finding 129). Three sessions on the same target, with 1, 4 and 64 MB.
//   Hypothesis: the small buffer fills, the runtime drops events, and the trace says so (EventsLost). Falsified by a
//   session that misses a collection and reports no event lost, or by a small session that never loses in runs with as
//   many restarts as CI's.
// - "full": this process, no debugger. It collects generation 0 in a tight loop for 2 s with three sessions open, of 1, 4
//   and 64 MB, and compares each trace's collections with GC.CollectionCount. Hypothesis: a session that misses some
//   reports events lost, and one that reports none has them all. Falsified by either.
// - "beside a snapshot": this process, no debugger. One thread opens and closes sessions as drhook_snapshot does, one after
//   the other, open for 0 to 60 ms: the sample profiler, the runtime's exceptions, collections and contention, and a
//   rundown at the close. Beside it another opens a GC session, collects 5 times, and reads, again and again. The control
//   has no snapshots. It also times the runtime's answers: on omega-windows a close waited 3 s for one, and the first version
//   ended there. It counts the sessions that have fewer than five starts, and prints which events those had.
//   A first version supposed that a close's settings could overwrite a later open's, since both apply them after the
//   lock is released. They cannot: the runtime's one server thread serves both (ds-server.c, server_thread).
//
// Finding 156 has the results.
//
// Arguments: [flood runs, 0 for neither flood nor full] (default 10) [seconds of the third part] (default 50) [seconds to stay when the
// runtime is stuck, for a look from outside] (default 0). Run from poc/drhook-engine.

using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Tracing;
using SkyOmega.DrHook.Engine;

const string RuntimeProvider = "Microsoft-Windows-DotNETRuntime";
int runs = args.Length > 0 ? int.Parse(args[0], CultureInfo.InvariantCulture) : 10;
int seconds = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 50;
int stay = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 0;
string source = Path.GetFullPath("133-monitor-latency-target.cs");
if (!File.Exists(source)) { Console.WriteLine($"no target at {source}: run from poc/drhook-engine"); return 2; }
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(
    Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, .NET {Environment.Version}, {Environment.ProcessorCount} cores");

new Thread(() => { Thread.Sleep(600_000); Console.WriteLine("RESULT(3): not done in 600 s"); Console.Out.Flush(); Environment.Exit(3); })
{ IsBackground = true, Name = "watchdog" }.Start();

if (runs > 0)
{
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

    // The restarted suspensions are .NET 10's (finding 129): without this the target rolls forward to 11 and has none.
    Environment.SetEnvironmentVariable("DOTNET_ROLL_FORWARD", "Minor");
    int silent = 0;
    for (int run = 1; run <= runs; run++)
    {
        int[] sizes = [1, 4, 64];
        var traces = new MemoryStream[] { new(), new(), new() };
        var copies = new Thread[3];
        DebugSession session = DebugSession.Launch(dotnetHost, ["exec", dll, "20", "yes"], Path.GetDirectoryName(dll), new AnomalySink(),
            entryModule: "133-monitor-latency-target", whileRuntimeHeld: held =>
            {
                for (int s = 0; s < 3; s++)
                {
                    EventPipeSession events = new DiagnosticsClient(held).StartEventPipeSession(
                        [new EventPipeProvider(RuntimeProvider, EventLevel.Informational, 0x1)], requestRundown: false, circularBufferMB: sizes[s]);
                    MemoryStream trace = traces[s];
                    copies[s] = new Thread(() => { try { events.EventStream.CopyTo(trace); } catch (IOException) { /* the target ended */ } }) { IsBackground = true };
                    copies[s].Start();
                }
            });
        int pid = session.ProcessId;
        try
        {
            session.WaitForStop(TimeSpan.FromSeconds(20));
            session.Resume();
            StopInfo? end = session.WaitForStop(TimeSpan.FromSeconds(90));
            foreach (Thread copy in copies) copy.Join(5_000);
            var line = new List<string>();
            for (int s = 0; s < 3; s++)
            {
                Trace t = Read(traces[s].ToArray());
                if (t.Starts < 20 && t.Lost == 0) silent++;
                line.Add($"{sizes[s]} MB: {t.Starts} starts, {t.Restarts} restarts, {t.Lost} lost, {traces[s].Length / 1024} KB read");
            }
            Console.WriteLine($"flood {run}: {(end is { Reason: StopReason.ProcessExited } ? "ended" : "NOT ENDED")}; {string.Join("; ", line)}");
        }
        finally
        {
            try { using Process target = Process.GetProcessById(pid); if (!target.HasExited) { target.Kill(); target.WaitForExit(10_000); } }
            catch (ArgumentException) { /* gone */ }
            session.Dispose();
        }
    }
    Console.WriteLine($"RESULT flood: {silent} sessions of {3 * runs} missed a collection with no event reported lost");
}

if (runs > 0)
{
    int[] sizes = [1, 4, 64];
    var self = new DiagnosticsClient(Environment.ProcessId);
    var traces = new MemoryStream[] { new(), new(), new() };
    var own = new EventPipeSession[3];
    var copies = new Thread[3];
    for (int s = 0; s < 3; s++)
    {
        own[s] = self.StartEventPipeSession([new EventPipeProvider(RuntimeProvider, EventLevel.Informational, 0x1)], requestRundown: false, circularBufferMB: sizes[s]);
        (EventPipeSession events, MemoryStream trace) = (own[s], traces[s]);
        copies[s] = new Thread(() => events.EventStream.CopyTo(trace)) { IsBackground = true };
        copies[s].Start();
    }
    int before = GC.CollectionCount(0);
    var ran = Stopwatch.StartNew();
    while (ran.Elapsed.TotalSeconds < 2) GC.Collect(0);
    int collected = GC.CollectionCount(0) - before;
    for (int s = 0; s < 3; s++)
    {
        own[s].Stop();
        copies[s].Join();
        own[s].Dispose();
        Trace t = Read(traces[s].ToArray());
        Console.WriteLine($"RESULT full, {sizes[s]} MB: {t.Starts} starts of {collected} collections, {t.Lost} events lost; {t.Kinds}");
    }
}

double slowest = 0;
int late = 0;
var answers = new Lock();
var waiting = new List<string>();
const int bound = 30;
foreach (bool beside in seconds > 0 ? new[] { true, false } : [])
{
    int none = 0, some = 0, lost = 0, rounds = 0, snapshots = 0;
    var kinds = new SortedDictionary<string, int>();
    var self = new DiagnosticsClient(Environment.ProcessId);
    bool over = false;
    var random = new Random();
    var snapshotting = new Thread(() =>
    {
        while (!Volatile.Read(ref over))
        {
            using EventPipeSession other = Asked("open", limit => self.StartEventPipeSessionAsync(
                [new EventPipeProvider("Microsoft-DotNETCore-SampleProfiler", EventLevel.Informational, 0),
                 new EventPipeProvider(RuntimeProvider, EventLevel.Informational, 0xC001)], requestRundown: true, circularBufferMB: 256, limit));
            var drained = new Thread(() => { try { other.EventStream.CopyTo(Stream.Null); } catch (IOException) { } }) { IsBackground = true };
            drained.Start();
            Thread.Sleep(random.Next(60));
            Asked("close a snapshot", async limit => { await other.StopAsync(limit); return 0; });
            drained.Join();
            snapshots++;
        }
    });
    if (beside) snapshotting.Start();
    var ran = Stopwatch.StartNew();
    for (; ran.Elapsed.TotalSeconds < seconds / 2.0; rounds++)
    {
        using var trace = new MemoryStream();
        using (EventPipeSession own = Asked("open", limit => self.StartEventPipeSessionAsync([new EventPipeProvider(RuntimeProvider, EventLevel.Informational, 0x1)], requestRundown: false, circularBufferMB: 4, limit)))
        {
            var copy = new Thread(() => own.EventStream.CopyTo(trace)) { IsBackground = true };
            copy.Start();
            for (int n = 0; n < 5; n++) GC.Collect(n % 3);
            Asked("close", async limit => { await own.StopAsync(limit); return 0; });
            copy.Join();
        }
        Trace t = Read(trace.ToArray());
        if (t.Lost > 0) lost++;
        if (t.Starts >= 5) continue;
        if (t.Starts == 0) none++; else some++;
        string kind = $"{t.Starts} starts, {t.Lost} lost: {t.Kinds}";
        kinds[kind] = kinds.GetValueOrDefault(kind) + 1;
    }
    Volatile.Write(ref over, true);
    if (beside) snapshotting.Join();
    foreach ((string kind, int count) in kinds.OrderByDescending(k => k.Value).Take(6)) Console.WriteLine($"  {count} x {kind}");
    Console.WriteLine($"RESULT {(beside ? $"beside {snapshots} snapshots" : "alone (control)")}: of {rounds} sessions with 5 collections, {none} had no start, {some} had some, {lost} lost events; the slowest answer took {slowest:F0} ms, {late} took over 3 s");
    slowest = 0; late = 0;
}
return 0;

// Ask the runtime, and note how long it took to answer. One that has not in 30 s is taken to be stuck, and the probe ends there.
T Asked<T>(string what, Func<CancellationToken, Task<T>> ask)
{
    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(bound));
    lock (answers) waiting.Add(what);
    var asked = Stopwatch.StartNew();
    try { return ask(limit.Token).GetAwaiter().GetResult(); }
    catch (OperationCanceledException)
    {
        lock (answers) Console.WriteLine($"RESULT(4): process {Environment.ProcessId} had no answer in {bound} s to: {what}; waiting now: {string.Join(", ", waiting)}");
        Console.Out.Flush();
        Thread.Sleep(TimeSpan.FromSeconds(stay));
        Environment.Exit(4);
        throw;
    }
    finally
    {
        double took = asked.Elapsed.TotalMilliseconds;
        lock (answers)
        {
            waiting.Remove(what);
            slowest = Math.Max(slowest, took);
            if (took > 3000) { late++; Console.WriteLine($"  {what}: answered after {took:F0} ms"); }
        }
    }
}

static Trace Read(byte[] bytes)
{
    int starts = 0, restarts = 0;
    var kinds = new SortedDictionary<int, int>();
    using var source = new EventPipeEventSource(new MemoryStream(bytes));
    source.AllEvents += e =>
    {
        if (e.ProviderGuid != new Guid("e13c0d23-ccbc-4e12-931b-d9cc2eee27e4")) return;
        kinds[(int)e.ID] = kinds.GetValueOrDefault((int)e.ID) + 1;
        if ((int)e.ID == 1) starts++;
        if ((int)e.ID == 7) restarts++;
    };
    try { source.Process(); } catch (Exception ex) when (ex is EndOfStreamException or FormatException) { /* cut off by the target's end */ }
    return new Trace(starts, restarts, source.EventsLost, string.Join(" ", kinds.Select(k => $"{k.Value}x{k.Key}")));
}

record struct Trace(int Starts, int Restarts, int Lost, string Kinds);

sealed class AnomalySink : IDebugEventSink
{
    public void OnEvent(string name) { }
    public void OnAnomaly(EngineAnomaly anomaly) => Console.WriteLine($"  anomaly: {anomaly.Kind} {anomaly.Operation}: {anomaly.Observed}");
}
