#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 143 — what does it cost a target at a stop that a trace session is asked of its runtime, and what that the asker gives up?
//
// Why: finding 143 said that the request itself hung the diagnostics of a .NET 11 runtime and lost the debugger its session at the
// continue. Martin's question on 2026-12-23, whether sampling at a stop has any meaning, led to separate measurements, and they did not
// agree with that: a request that was waited out did no harm. DrHook's snapshot had always given up after 10 s, by closing its connection.
//
// What: the integration suite's snapshot target stands at a breakpoint, held by this process's own DebugSession. An EventPipe session with
// the snapshot's providers is asked of its runtime, and 0.3 s later its stop. Then one of:
//   no request     nothing is asked: the control
//   not cut        the connection stays open; the hold ends after 12.5 s
//   cut after T    the connection is closed T seconds after the request, or the request cancelled when it has not been answered; the
//                  hold ends 0.5 s later
//   DrHook's own   StackInspector.CaptureAsync as it is built, which gives its answer after 10 s; the hold ends 0.5 s later
// The target is continued. Told of each run: whether the runtime opened the session while it was held, whether the debug session goes on for
// 2 s, and whether the runtime answers a snapshot afterwards.
//
// Hypothesis: on .NET 11 only a cut after a long hold does harm; no request, a request that is not cut, and DrHook's own do none. Falsified
// by a loss in one of those three, or by none after a cut.
//
// About one launch in 1,200 never gives its first stop on omega-ubuntu, before anything is asked, and the cleanup of its session then waits for
// ever (findings 125, 134). The probe says so and ends: a later launch in the same process would hang too.
//
// Arguments: <tests directory with the built targets> [runs] [the start of a case's name]. Run from poc/drhook-engine after building the integration suite.
// DOTNET_ROLL_FORWARD=LatestMajor moves the target to .NET 11, Minor keeps it on .NET 10.

using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.NETCore.Client;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Engine.Diagnostics;

string tests = Path.GetFullPath(args[0]);
int runs = args.Length > 1 ? int.Parse(args[1]) : 8;
string only = args.Length > 2 ? args[2] : "";
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
string dll = Path.Combine(tests, "DrHook.Engine.IntegrationTargets.Snapshot", "bin", "Debug", "net10.0", "DrHookSnapshotTarget.dll");
string source = Path.Combine(tests, "DrHook.Engine.IntegrationTargets.Snapshot", "Program.cs");
int line = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
var providers = (IEnumerable<EventPipeProvider>)typeof(StackInspector).GetField("DefaultProviders", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;

Console.WriteLine($"{RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, this process on .NET {Environment.Version}, DOTNET_ROLL_FORWARD={Environment.GetEnvironmentVariable("DOTNET_ROLL_FORWARD") ?? "unset"}, {runs} runs of each");
int harmlessLost = 0, cutLost = 0;
foreach ((string name, double? cutAfter, double hold) in new (string, double?, double)[]
{
    ("no request", null, 12.5), ("not cut", null, 12.5), ("DrHook's own", null, 0),
    ("cut after 1 s", 1, 1.5), ("cut after 3 s", 3, 3.5), ("cut after 6 s", 6, 6.5), ("cut after 9 s", 9, 9.5), ("cut after 12 s", 12, 12.5),
})
{
    if (!name.StartsWith(only, StringComparison.Ordinal)) continue;
    var tally = new SortedDictionary<string, int>(StringComparer.Ordinal);
    for (int run = 0; run < runs; run++)
    {
        DebugSession session = DebugSession.Launch(dotnetHost, [dll], workingDirectory: null, new BoundedAnomalySink(64), entryModule: "DrHookSnapshotTarget");
        try
        {
            if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.EntryModuleLoaded)
            {
                Console.WriteLine($"{name,-15} after {run} runs ({string.Join(" | ", tally.Select(t => $"{t.Value}: {t.Key}"))}) launch of {session.ProcessId} gave no stop in 30 s (finding 125); the probe ends");
                Environment.Exit(3);
            }
            session.SetBreakpointAtLine(source, line);
            session.Resume();
            if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.Breakpoint) { tally["not stopped"] = tally.GetValueOrDefault("not stopped") + 1; continue; }
            session.ClearBreakpoints();

            var clock = Stopwatch.StartNew();
            string opened = "";
            if (name == "DrHook's own")
            {
                try { await new StackInspector().CaptureAsync(session.ProcessId, 300, "held", CancellationToken.None); opened = "answered while held, "; }
                catch (RuntimeNotAnsweringException) { opened = "gave up, "; }
                await Task.Delay(500);
            }
            else if (name != "no request")
            {
                using var cancel = new CancellationTokenSource();
                Task<EventPipeSession> opening = new DiagnosticsClient(session.ProcessId).StartEventPipeSessionAsync(providers, requestRundown: true, circularBufferMB: 256, cancel.Token);
                await Task.WhenAny(opening, Task.Delay(300));
                bool open = opening.IsCompletedSuccessfully;
                opened = open ? "opened while held, " : "not opened while held, ";
                _ = Task.Run(async () =>
                {
                    try
                    {
                        EventPipeSession trace = await opening;
                        Task read = trace.EventStream.CopyToAsync(Stream.Null);
                        await trace.StopAsync(CancellationToken.None);
                        await read;
                        trace.Dispose();
                    }
                    catch (Exception) { /* cut, below, or the target ended */ }
                });
                if (cutAfter is { } at)
                {
                    await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, at - clock.Elapsed.TotalSeconds)));
                    if (open) (await opening).EventStream.Dispose(); else cancel.Cancel();
                }
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, hold - clock.Elapsed.TotalSeconds)));
            }
            else await Task.Delay(TimeSpan.FromSeconds(hold));

            session.Resume();
            StopInfo? after = session.WaitForStop(TimeSpan.FromSeconds(2));
            string then;
            if (after is not null) then = $"the session is over: {after.Reason}";
            else
                try { await new StackInspector().CaptureAsync(session.ProcessId, 300, "runs", CancellationToken.None); then = "goes on, and answers"; }
                catch (RuntimeNotAnsweringException) { then = "goes on, and its diagnostics are DEAD"; }
            if (then != "goes on, and answers") { if (cutAfter is null) harmlessLost++; else cutLost++; }
            tally[opened + then] = tally.GetValueOrDefault(opened + then) + 1;
        }
        catch (Exception ex) { tally[$"THREW {ex.GetType().Name}: {ex.Message}"] = tally.GetValueOrDefault($"THREW {ex.GetType().Name}: {ex.Message}") + 1; }
        finally { session.Dispose(); }
    }
    Console.WriteLine($"{name,-15} {string.Join(" | ", tally.Select(t => $"{t.Value} of {runs}: {t.Key}"))}");
}
Console.WriteLine($"RESULT harm with nothing cut: {harmlessLost}; harm after a cut: {cutLost}");
