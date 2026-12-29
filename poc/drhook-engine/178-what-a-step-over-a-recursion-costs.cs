#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false
#:property AssemblyName=DrHook.Engine.IntegrationTests

// Probe 178 — what does a step over a call that recurses into the stepped method cost, made of breakpoints?
//
// Why: a breakpoint has an address and no frame. A step over made of breakpoints (ADR-024) has one at every statement of the method, so
// each call below the stepped one, which runs the same method, hits them: the program stops, the hit is judged as a deeper frame's, and the
// program runs on. As first built that was every statement of every call below. Since 2026-12-29 the step keeps one breakpoint while its
// thread is below: at the address its own frame stands at, which each call below passes once as it returns (decision 5).
//
// What: the target is this program itself. Its main thread calls Countdown(depth), which calls itself down to 0. The probe stops in the
// outermost call, at the statement that recurses, and steps over it. It tells how long the step took and where it ended. Three kinds, one
// session each, at each depth of 10, 100 and 400:
//   plain      .NET's step, alone
//   guarded    .NET's step with DrHook's guards beside it, as on Windows arm64 until ADR-024 (the guards are given up after 10 hits)
//   made       the engine's step made of breakpoints (BreakpointStep), as on Windows arm64 since
//
// It measures, and has no hypothesis but this: every step ends in the outermost call, at the statement after the recursion. The exit code
// says whether each did.
//
// Run it twice: as it is, and with DOTNET_ROLL_FORWARD=Minor, which keeps the probe and its target on .NET 10.
//
// The assembly takes the name of the engine's integration tests to reach the engine's internals.

using System.Diagnostics;
using SkyOmega.DrHook.Engine;

if (args is ["target", _]) { Target.Run(int.Parse(args[1])); return 0; }

int wrongOfAll = 0;
foreach (int depth in (int[])[10, 100, 400])
    foreach (string kind in (string[])["plain", "guarded", "made"])
        wrongOfAll += Step(depth, kind);
Console.WriteLine($"RESULT {wrongOfAll} steps that did not end at the next statement of the outermost call, on {System.Runtime.InteropServices.RuntimeInformation.OSDescription} {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}, .NET {Environment.Version}");
return wrongOfAll == 0 ? 0 : 1;

static int Step(int depth, string kind)
{
    string dotnet = Path.Combine(Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } root ? root : Path.GetFullPath(Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..")), OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
    DebugSession session;
    try { session = DebugSession.Launch(dotnet, [Path.Combine(AppContext.BaseDirectory, "DrHook.Engine.IntegrationTests.dll"), "target", depth.ToString()], workingDirectory: null, sink: new Silent(), entryModule: "DrHook.Engine.IntegrationTests"); }
    catch (DebugEngineException e) { Console.WriteLine($"{depth} deep, {kind}: NO LAUNCH, {e.Message}"); return 1; }
    try
    {
        if (kind == "made") session.StepByBreakpoints(step => step);
        else if (kind == "guarded") session.GuardSteps(guard => guard);
        else session.GuardSteps(_ => new NoStepBreakpoints());
        if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.EntryModuleLoaded) throw new InvalidOperationException("no start");
        int recurses = LineOf("// RECURSES");
        int outermost = session.SetBreakpointAtLine(SourcePath(), recurses, session.Compile(new BreakpointPolicySpec(Condition: $"n == {depth}")));
        session.Resume();
        if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.Breakpoint) throw new InvalidOperationException("no stop in the outermost call");
        session.RemoveBreakpoint(outermost);
        int frames = session.GetStackFrames().Count;

        var clock = Stopwatch.StartNew();
        session.StepOver();
        StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(600));
        clock.Stop();

        bool right = stop?.Reason == StopReason.Step && session.GetStackFrames().Count == frames && session.GetStackFrameLocations()[0].Line == recurses + 1;
        Console.WriteLine($"{depth} deep, {kind}: {clock.Elapsed.TotalMilliseconds:F0} ms, {(right ? "ended at the next statement of the outermost call" : $"ENDED as {stop?.Reason.ToString() ?? "nothing in 600 s"}{(stop is null or { EndsSession: true } ? "" : $" at {session.GetStackFrames()[0]}, {session.GetStackFrames().Count} frames to {frames}")}")}{(stop is { StepEndedByGuard: true } ? ", by a guard" : "")}");
        return right ? 0 : 1;
    }
    catch (Exception e) when (e is DebugEngineException or InvalidOperationException) { Console.WriteLine($"{depth} deep, {kind}: {e.Message}"); return 1; }
    finally { session.Dispose(); }
}

static int LineOf(string marker) => Array.FindIndex(File.ReadAllLines(SourcePath()), l => l.TrimEnd().EndsWith(marker, StringComparison.Ordinal)) + 1;
static string SourcePath([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

internal sealed class Silent : IDebugEventSink
{
    public void OnEvent(string name) { }
    public void OnAnomaly(EngineAnomaly anomaly) => Console.WriteLine($"  anomaly {anomaly.Kind} at {anomaly.Operation}: {anomaly.Observed}");
}

internal static class Target
{
    public static void Run(int depth) => GC.KeepAlive(Countdown(depth));

    private static int Countdown(int n)
    {
        if (n == 0) return 0;
        int below = Countdown(n - 1); // RECURSES
        int here = below + 1;
        return here;
    }
}
