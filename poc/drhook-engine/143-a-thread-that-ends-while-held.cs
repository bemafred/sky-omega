#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 143, second part — whose lifetime runs out while a debugger holds a .NET 11 target?
//
// Why: the first part (143-giving-up-on-a-held-runtime.cs) lost sessions when a trace connection was closed after a hold of 6 s or more, and
// none after 3 s. Martin, 2026-12-23: "It smells like GC collected something it shouldn't have? Do we manage lifecycle badly, somewhere?
// In our own assumptions even?" The first part had an assumption of its own: it ended every hold 0.5 s after the cut, so it could not tell
// the length of the hold from the time of the cut.
//
// What: the same target at the same breakpoint. The cases separate the collector of this process, the process that asks, the time of the cut and
// the length of the hold:
//   late cut            asked at once, cut at 12 s, held 12.5 s
//   early cut           asked at once, cut at 1 s, held 12.5 s
//   late request        asked at 11 s, cut at 12 s, held 12.5 s
//   another process     as "late cut", asked by a process of its own, which is killed at 12 s
//   collected, cut      cut at 1 s, three full collections with their finalizers in this process, held 2 s
//   collected, not cut  the same collections, not cut, held 12.5 s
//   short hold          asked at once, cut at 1 s, held 3 s
// The runtime's tiering worker, a thread that ends itself after 4 s with nothing to do, is varied from outside, with "early cut" and "short hold":
//   DOTNET_TieredCompilation=0                     there is no such thread
//   DOTNET_TC_BackgroundWorkerTimeoutMs=EA60       it stays for 60 s (the value is hexadecimal)
//   DOTNET_TC_BackgroundWorkerTimeoutMs=3E8        it ends after 1 s
//
// Hypothesis: a session is lost when that thread has ended during the hold, and a connection has been cut. Falsified by a loss without the thread
// or with one that stays, or by none in a short hold with one that ends after 1 s.
//
// Arguments: <tests directory with the built targets> <runs> <case>. Run from poc/drhook-engine after building the integration suite, with
// DOTNET_ROLL_FORWARD=LatestMajor for a target on .NET 11.

using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.NETCore.Client;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Engine.Diagnostics;

var providers = (IEnumerable<EventPipeProvider>)typeof(StackInspector).GetField("DefaultProviders", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
async Task<EventPipeSession> AskAndStop(int pid)
{
    EventPipeSession trace = await new DiagnosticsClient(pid).StartEventPipeSessionAsync(providers, requestRundown: true, circularBufferMB: 256, CancellationToken.None);
    _ = Task.Run(async () =>
    {
        try { Task read = trace.EventStream.CopyToAsync(Stream.Null); await Task.Delay(300); await trace.StopAsync(CancellationToken.None); await read; }
        catch (Exception) { /* cut, or the target ended */ }
    });
    return trace;
}
if (args[0] == "ask")
{
    EventPipeSession asked = await AskAndStop(int.Parse(args[1]));
    Console.WriteLine("asked");
    await Task.Delay(60000);
    GC.KeepAlive(asked);
    return;
}

string tests = Path.GetFullPath(args[0]), name = args[2];
int runs = int.Parse(args[1]);
(double askAt, double cutAt, double hold, bool collect, bool another) = name switch
{
    "late cut" => (0, 12, 12.5, false, false),
    "early cut" => (0, 1, 12.5, false, false),
    "late request" => (11, 12, 12.5, false, false),
    "another process" => (0, 12, 12.5, false, true),
    "collected, cut" => (0, 1, 2, true, false),
    "collected, not cut" => (0, double.PositiveInfinity, 12.5, true, false),
    "short hold" => (0, 1, 3.0, false, false),
    _ => throw new ArgumentException($"no case is named '{name}'"),
};
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
string dll = Path.Combine(tests, "DrHook.Engine.IntegrationTargets.Snapshot", "bin", "Debug", "net10.0", "DrHookSnapshotTarget.dll");
string source = Path.Combine(tests, "DrHook.Engine.IntegrationTargets.Snapshot", "Program.cs");
int line = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
string tiering = Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") == "0" ? "no tiering worker"
    : Environment.GetEnvironmentVariable("DOTNET_TC_BackgroundWorkerTimeoutMs") is { } ms ? $"tiering worker ends after {Convert.ToInt32(ms, 16)} ms" : "tiering worker as it is, 4000 ms";

var tally = new SortedDictionary<string, int>(StringComparer.Ordinal);
int collections = 0;
for (int run = 0; run < runs; run++)
{
    DebugSession session = DebugSession.Launch(dotnetHost, [dll], workingDirectory: null, new BoundedAnomalySink(64), entryModule: "DrHookSnapshotTarget");
    if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.EntryModuleLoaded)
    {
        Console.WriteLine($"{name}: launch of {session.ProcessId} gave no stop in 30 s (finding 125); the probe ends after {run} runs");
        Environment.Exit(3);
    }
    session.SetBreakpointAtLine(source, line);
    session.Resume();
    if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.Breakpoint) throw new InvalidOperationException("the breakpoint was not hit");
    session.ClearBreakpoints();
    using Process target = Process.GetProcessById(session.ProcessId);
    GC.Collect();
    int before = GC.CollectionCount(0);

    var clock = Stopwatch.StartNew();
    while (clock.Elapsed.TotalSeconds < askAt) await Task.Delay(20);
    EventPipeSession? trace = null;
    Process? asker = null;
    if (another)
    {
        asker = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["ask", session.ProcessId.ToString()]) { RedirectStandardOutput = true })!;
        if (await asker.StandardOutput.ReadLineAsync() != "asked") throw new InvalidOperationException("the other process did not ask");
    }
    else trace = await AskAndStop(session.ProcessId);
    while (clock.Elapsed.TotalSeconds < Math.Min(cutAt, hold)) await Task.Delay(20);
    if (cutAt < hold)
    {
        if (asker is not null) { asker.Kill(); asker.WaitForExit(); }
        else trace!.EventStream.Dispose();
    }
    if (collect) for (int i = 0; i < 3; i++) { GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true); GC.WaitForPendingFinalizers(); }
    while (clock.Elapsed.TotalSeconds < hold) await Task.Delay(20);
    collections += GC.CollectionCount(0) - before;

    session.Resume();
    StopInfo? after = session.WaitForStop(TimeSpan.FromSeconds(3));
    string outcome = after is null ? "goes on" : $"LOST, {after.Reason}, 0x{after.DebuggerError?.ErrorHResult:X8}, the target is {(target.HasExited ? "gone" : "alive")}";
    tally[outcome] = tally.GetValueOrDefault(outcome) + 1;
    session.Dispose();
}
Console.WriteLine($".NET {Environment.Version}, {name}, {tiering}; collections in this process during the holds: {collections}; {string.Join(" | ", tally.Select(t => $"{t.Value} of {runs}: {t.Key}"))}");
