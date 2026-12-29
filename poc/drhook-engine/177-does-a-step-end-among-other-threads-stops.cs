#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false
#:property AssemblyName=DrHook.Engine.IntegrationTests

// Probe 177 — does a step made of breakpoints end at the next statement while other threads make stops that are not the step's?
//
// Why: ADR-024's decision 8 takes ADR-021's rule over: the step's breakpoints are taken away at every stop that is not the step's own, and set
// again when the program runs on. Probe 172 showed that a breakpoint removed and set again at a place threads are at is passed without a hit by 7 to
// 16 % of the passes. Beside .NET's step a guard lost so did no harm. A step made of breakpoints alone has nothing else: if the stepped thread
// is at one of them when another thread's stop takes them away, the step ends late, or in the caller, or never.
//
// What: the target is this program itself. Its main thread walks a method of 30 statements for ever; four other threads make noise:
//   quiet      they sleep
//   throws     each throws an exception and catches it, all the time: three stops of the program for each, none told to the caller
//   declines   each passes a line with a breakpoint whose condition is false, all the time
//   evaluates  the same with a condition that calls a getter, so that the program runs while it is evaluated
// The probe stops the main thread at the method's first statement and steps over, 30 times, and again from the first statement, ten times over.
// Each step must end at the next line, on the main thread. Two kinds, one session each:
//   plain      .NET's step, alone
//   made       the engine's step made of breakpoints (BreakpointStep), chosen for the session as on Windows arm64
//
// Hypothesis: every step of both kinds ends at the next line. Falsified by a step that ends elsewhere, or that does not end in 10 s.
//
// Run it twice: as it is, and with DOTNET_ROLL_FORWARD=Minor, which keeps the probe and its target on .NET 10.
//
// The assembly takes the name of the engine's integration tests to reach the engine's internals.

using System.Diagnostics;
using SkyOmega.DrHook.Engine;

if (args is ["target", _]) { Target.Run(args[1]); return 0; }

int laps = args is [var given] ? int.Parse(given) : 10;
int wrongOfAll = 0;
foreach (string noise in (string[])["quiet", "throws", "declines", "evaluates"])
    foreach (string kind in (string[])["plain", "made"])
        wrongOfAll += Walk(noise, kind, laps);
Console.WriteLine($"RESULT {wrongOfAll} steps that did not end at the next line, on {System.Runtime.InteropServices.RuntimeInformation.OSDescription} {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}, .NET {Environment.Version}");
return wrongOfAll == 0 ? 0 : 1;

static int Walk(string noise, string kind, int laps)
{
    string dotnet = Path.Combine(Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } root ? root : Path.GetFullPath(Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..")), OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
    DebugSession session;
    try { session = DebugSession.Launch(dotnet, [Path.Combine(AppContext.BaseDirectory, "DrHook.Engine.IntegrationTests.dll"), "target", noise], workingDirectory: null, sink: new Silent(), entryModule: "DrHook.Engine.IntegrationTests"); }
    catch (DebugEngineException e) { Console.WriteLine($"{noise}, {kind}: NO LAUNCH, {e.Message}"); return 1; }
    int steps = 0, wrong = 0;
    var told = new List<string>();
    var clock = new Stopwatch();
    try
    {
        if (kind == "made") session.StepByBreakpoints(step => step); else session.GuardSteps(_ => new NoStepBreakpoints());
        if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.EntryModuleLoaded) throw new InvalidOperationException("no start");
        int first = LineOf("// FIRST"), last = LineOf("// LAST");
        session.SetBreakpointAtLine(SourcePath(), first);
        if (noise == "declines") session.SetBreakpointAtLine(SourcePath(), LineOf("// PASSED"), session.Compile(new BreakpointPolicySpec(Condition: "i < 0")));
        if (noise == "evaluates") session.SetBreakpointAtLine(SourcePath(), LineOf("// PASSED"), session.Compile(new BreakpointPolicySpec(Condition: "text.Length > 5")));
        for (int lap = 0; lap < laps && told.Count < 8; lap++)
        {
            session.Resume();
            StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(30));
            if (stop?.Reason != StopReason.Breakpoint || session.GetStackFrameLocations()[0].Line != first) { wrong++; told.Add($"lap {lap}: no stop at the first statement but {stop?.Reason.ToString() ?? "nothing in 30 s"}"); break; }
            int thread = session.StoppedThreadId ?? 0;
            for (int line = first; line < last; line++)
            {
                clock.Start();
                session.StepOver();
                stop = session.WaitForStop(TimeSpan.FromSeconds(10));
                clock.Stop();
                steps++;
                if (stop is null)
                {
                    wrong++;
                    told.Add($"lap {lap}, from line {line}: no end in 10 s");
                    session.Pause();
                    session.WaitForStop(TimeSpan.FromSeconds(10));
                    break;
                }
                int? at = stop.Reason == StopReason.ProcessExited ? null : session.GetStackFrameLocations().FirstOrDefault()?.Line;
                if (stop.Reason == StopReason.Step && at == line + 1 && session.StoppedThreadId == thread) continue;
                wrong++;
                told.Add($"lap {lap}, from line {line}: {stop.Reason} at {(stop.Reason == StopReason.ProcessExited ? "the program's end" : session.GetStackFrames().FirstOrDefault())}{(stop.Reason != StopReason.ProcessExited && session.StoppedThreadId != thread ? " on another thread" : "")}");
                break; // the rest of the lap would start from the wrong place
            }
        }
    }
    catch (Exception e) { wrong++; told.Add($"{e.GetType().Name}: {e.Message}"); }
    finally { session.Abandon(); session.Dispose(); }
    Console.WriteLine($"{noise}, {kind}: {steps} steps, {wrong} did not end at the next line, {(steps == 0 ? 0 : clock.Elapsed.TotalMilliseconds / steps):F1} ms each{(told.Count == 0 ? "" : "\n    " + string.Join("\n    ", told))}");
    return wrong;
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
    public static void Run(string noise)
    {
        for (int t = 0; t < 4; t++)
            new Thread(() =>
            {
                for (long i = 0; ; i++)
                {
                    if (noise == "throws") Noise.Caught(i);
                    else if (noise is "declines" or "evaluates") Noise.Pass(i);
                    else Thread.Sleep(1);
                }
            }) { IsBackground = true, Name = "noise" }.Start();
        long sum = 0;
        while (true) sum += Straight.Walk();
    }
}

internal static class Noise
{
    public static void Caught(long i)
    {
        try { throw new InvalidOperationException("thrown on purpose"); }
        catch (InvalidOperationException) { }
    }

    public static long Pass(long i)
    {
        string text = "x";
        long twice = i * 2 + text.Length;   // PASSED
        return twice;
    }
}

internal static class Straight
{
    public static int Walk()
    {
        int a = 0;   // FIRST
        a += 1;
        a += 2;
        a += 3;
        a += 4;
        a += 5;
        a += 6;
        a += 7;
        a += 8;
        a += 9;
        a += 10;
        a += 11;
        a += 12;
        a += 13;
        a += 14;
        a += 15;
        a += 16;
        a += 17;
        a += 18;
        a += 19;
        a += 20;
        a += 21;
        a += 22;
        a += 23;
        a += 24;
        a += 25;
        a += 26;
        a += 27;
        a += 28;
        return a;   // LAST
    }
}
