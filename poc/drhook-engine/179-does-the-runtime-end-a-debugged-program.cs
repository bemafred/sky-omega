#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false
#:property AssemblyName=DrHook.Engine.IntegrationTests

// Probe 179 — does .NET's runtime end a program with a segmentation fault because a debugger is attached to it? (finding 178)
//
// Why: on omega-ubuntu (Linux arm64, .NET 10.0.16) a test's program ended before its first breakpoint, killed by SIGSEGV, in 2 to 5 of 100 launches
// under DrHook and in none of 400 without a debugger. The dump shows the finalizer thread's first call into managed code: the runtime traces that
// call to tell the debugger of the thread, and reads 8 bytes before the call's target without a guard (PrecodeStubManager::DoTraceStub).
//
// What it does: the program is this file's own `target` mode. Four tasks go through the thread pool, 100 objects with a finalizer are made and
// collected, and the program waits for their finalizers: so its finalizer thread calls managed code while the thread pool starts. Then it writes
// "done" and ends with exit code 0.
//   debugged: launched under DebugSession and held at its entry module, as every launch of DrHook's is; no breakpoint is set; run on to its end.
//   alone:    started with no debugger.
// Each way is run `rounds` times, and how the program ended is counted.
//
// Usage:  dotnet run 179-does-the-runtime-end-a-debugged-program.cs -- <rounds> debugged|alone
//         The probe and the program run on the newest .NET installed; with DOTNET_ROLL_FORWARD=Minor before it, on .NET 10.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SkyOmega.DrHook.Engine;

if (args is ["target"])
{
    Task<int>[] sums = [.. Enumerable.Range(0, 4).Select(n => Task.Run(async () => { await Task.Yield(); return n; }))];
    Finalized.Make(100);
    GC.Collect();
    GC.WaitForPendingFinalizers();
    Console.WriteLine($"done {Task.WhenAll(sums).GetAwaiter().GetResult().Sum()} {Finalized.Count}");
    return 0;
}

(int rounds, string way) = (int.Parse(args[0]), args[1]);
string self = Path.Combine(AppContext.BaseDirectory, "DrHook.Engine.IntegrationTests.dll");
string dotnet = Path.Combine(Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } root ? root : Path.GetFullPath(Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..")), OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
Console.WriteLine($"{way}, {rounds} rounds, probe and program on .NET {Environment.Version}, {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}");
var ends = new SortedDictionary<string, int>(StringComparer.Ordinal);
for (int round = 1; round <= rounds; round++)
{
    string end;
    if (way == "alone")
    {
        using Process alone = Process.Start(new ProcessStartInfo(dotnet, [self, "target"]) { RedirectStandardOutput = true })!;
        string said = alone.StandardOutput.ReadToEnd().Trim();
        alone.WaitForExit();
        end = $"exit code {alone.ExitCode}{(said.StartsWith("done", StringComparison.Ordinal) ? ", said done" : ", did not say done")}";
    }
    else
    {
        var anomalies = new BoundedAnomalySink(256);
        DebugSession session = DebugSession.Launch(dotnet, [self, "target"], workingDirectory: null, sink: anomalies, entryModule: "DrHook.Engine.IntegrationTests");
        try
        {
            StopInfo? hold = session.WaitForStop(TimeSpan.FromSeconds(30));
            if (hold?.Reason != StopReason.EntryModuleLoaded) end = $"no hold at the entry module: {hold?.Reason.ToString() ?? "no stop in 30 s"}";
            else
            {
                session.Resume();
                StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(60));
                end = stop?.Reason == StopReason.ProcessExited
                    ? session.TargetExitWithin(TimeSpan.FromSeconds(5))?.Description ?? "ended, and how was not read in 5 s"
                    : $"a stop that is not its end: {stop?.Reason.ToString() ?? "none in 60 s"} {stop?.Detail}";
            }
            foreach (EngineAnomaly anomaly in anomalies.Peek().Anomalies) Console.WriteLine($"round {round}: anomaly {anomaly.Kind} {anomaly.Operation}: {anomaly.Observed}");
        }
        finally { session.Dispose(); }
    }
    ends[end] = ends.GetValueOrDefault(end) + 1;
    if (!end.StartsWith("exit code 0, said done", StringComparison.Ordinal) && end != "exited with code 0") Console.WriteLine($"round {round}: {end}");
}
foreach ((string end, int count) in ends) Console.WriteLine($"RESULT {way}: {count} of {rounds} {end}");
return 0;

internal sealed class Finalized
{
    public static int Count;
    ~Finalized() => Interlocked.Increment(ref Count);
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Make(int many) { for (int i = 0; i < many; i++) GC.KeepAlive(new Finalized()); }
}
