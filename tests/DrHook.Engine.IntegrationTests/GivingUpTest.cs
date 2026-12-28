// Layer 1 — INTEGRATION TEST: what DrHook does and says when one of its own limits runs out.
//
// A limit says only that no answer came in its time, and nothing of why, nor of whether one will. Until 2026-12-28 a launch whose breakpoint was not hit in
// 2 minutes asked the program to end and answered only that the time was out: a program that goes on after its exit request ran on, no reply told of it, and
// drhook_kill did not know it. An attach, a continue and a step let the program run on at the same limit, watched, and say so; a launch does the same now.

using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Worker;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class GivingUpTest
{
    [TestMethod]
    public async Task ALaunchWhoseBreakpointIsNotHitInTime_LetsTheProgramRunOn_Watched_AndSaysSo()
    {
        string source = IntegrationTargetPaths.FlawedTargetSource();
        string[] lines = File.ReadAllLines(source);
        int neverRun = Array.FindIndex(lines, l => l.Contains("// SLEEPS_HERE", StringComparison.Ordinal)) + 1;
        int beat = Array.FindIndex(lines, l => l.Contains("// USE_HERE", StringComparison.Ordinal)) + 1;
        // The program never runs the breakpoint's line, so the limit runs out however short or long it is.
        using var session = new EngineSteppingSession(new CompositeEventSink()) { StopWait = TimeSpan.FromSeconds(1) };

        string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), ["exec", IntegrationTargetPaths.FlawedTargetDll()], cwd: null, source, neverRun,
            hypothesis: "is never hit", env: null, CancellationToken.None);

        int pid = session.TargetPid;
        Assert.IsTrue(session.IsActive && session.Watching, $"The session goes on, and the program is watched: {launch}");
        string said = JsonDocument.Parse(launch).RootElement.GetProperty("message").GetString()!;
        StringAssert.Contains(said, $"The breakpoint at {source}:{neverRun} was not hit within");
        StringAssert.Contains(said, $"process {pid}, runs on, watched");
        StringAssert.Contains(said, "drhook_stop ends it");

        // It does run on: it is halted, and goes from there to a line that it runs again and again.
        string paused = await session.PauseAsync("halts where it is", CancellationToken.None);
        Assert.AreEqual("pause", JsonDocument.Parse(paused).RootElement.GetProperty("stoppedReason").GetString(), $"pause: {paused}");
        await session.SetBreakpointAsync(source, beat, null, null, null, null, CancellationToken.None);
        string reached = await session.ContinueAsync("runs to its beat", waitForBreakpoint: true, CancellationToken.None);
        Assert.AreEqual("breakpoint", JsonDocument.Parse(reached).RootElement.GetProperty("stoppedReason").GetString(), $"continue: {reached}");

        string stopped = await session.StopAsync("ends it", CancellationToken.None);
        Assert.AreEqual("stopped", JsonDocument.Parse(stopped).RootElement.GetProperty("status").GetString(), $"stop: {stopped}");
    }

    [TestMethod]
    public async Task ALaunchWhoseBreakpointCannotBeSet_SaysWhatBecameOfTheProgram()
    {
        string source = IntegrationTargetPaths.FlawedTargetSource();
        using var session = new EngineSteppingSession(new CompositeEventSink());

        string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), ["exec", IntegrationTargetPaths.FlawedTargetDll()], cwd: null, source, line: 100_000,
            hypothesis: "there is no such line", env: null, CancellationToken.None);

        Assert.IsFalse(session.IsActive, $"The session is over: {launch}");
        string said = JsonDocument.Parse(launch).RootElement.GetProperty("message").GetString()!;
        StringAssert.Contains(said, "no statement starts at or after that line");
        StringAssert.Matches(said, new(@"Process \d+ was ended with the session: it (was killed by signal 15|exited with code)"));
    }

    /// <summary>Holds the word of the target's end until the debugger is called lost for want of it.</summary>
    private sealed class KeepsTheExitBack : IDebugEventSink
    {
        public readonly ConcurrentQueue<AnomalyKind> Anomalies = new();
        private readonly ManualResetEventSlim _lost = new(false);
        public void OnAnomaly(EngineAnomaly anomaly)
        {
            Anomalies.Enqueue(anomaly.Kind);
            if (anomaly.Kind == AnomalyKind.ExitNotDelivered) _lost.Set();
        }
        public void OnEvent(string name) { if (name == "ExitProcess") _lost.Wait(TimeSpan.FromSeconds(60)); } // a limit for a fault: the test then finds no loss
    }

    [TestMethod]
    public async Task AnExitThatIsNotDelivered_IsToldWithHowTheProgramEnded()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int exit = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// EXIT_HERE", StringComparison.Ordinal)) + 1;
        var records = new KeepsTheExitBack();
        using var session = new EngineSteppingSession(records);
        string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), ["exec", IntegrationTargetPaths.SnapshotTargetDll(), "exit-with", "7"], cwd: null, source, exit,
            hypothesis: "stops before its exit", env: null, CancellationToken.None);
        Assert.AreEqual("breakpoint", JsonDocument.Parse(launch).RootElement.GetProperty("stoppedReason").GetString(), $"launch: {launch}");

        string ended = await session.ContinueAsync("ends", waitForBreakpoint: true, CancellationToken.None);

        JsonElement reply = JsonDocument.Parse(ended).RootElement;
        Assert.AreEqual("debuggerLost", reply.GetProperty("stoppedReason").GetString(), $"continue: {ended}");
        Assert.AreEqual(2000, reply.GetProperty("exitNotDelivered").GetProperty("boundMs").GetInt32(), $"continue: {ended}");
        Assert.AreEqual(7, reply.GetProperty("targetExit").GetProperty("code").GetInt32(), $"The operating system knows how it ended: {ended}");
        StringAssert.Contains(reply.GetProperty("prompt").GetString(), "exited with code 7");
        CollectionAssert.Contains(records.Anomalies.ToArray(), AnomalyKind.ExitNotDelivered);
    }

    [TestMethod]
    public void ALaunchThatTakesLongerThanTheRuntimeIsHeld_SaysThatTheProgramMayHaveRun()
    {
        if (!OperatingSystem.IsWindows()) Assert.Inconclusive("On Linux and macOS the runtime itself waits for the attach (finding 111).");
        string report = Path.Combine(Path.GetTempPath(), $"drhook-hold-{Guid.NewGuid():N}.txt");
        var anomalies = new BoundedAnomalySink(64);
        bool ranBefore = false;
        try
        {
            using DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), ["exec", IntegrationTargetPaths.FlawedTargetDll(), "say-running", report], workingDirectory: null,
                sink: anomalies, entryModule: "DrHookFlawedTarget", whileRuntimeHeld: _ =>
                {
                    var waited = Stopwatch.StartNew();
                    while (!(ranBefore = File.Exists(report)) && waited.Elapsed < TimeSpan.FromSeconds(60)) Thread.Sleep(50); // time: asks again
                });

            Assert.IsTrue(ranBefore, "The program ran before the debugger attached.");
            Assert.IsTrue(session.StartupHoldRanOut, "The session says so.");
            Assert.AreEqual("StartupHoldRanOut", string.Join("; ", anomalies.Drain().Anomalies.Select(a => $"{a.Kind}")), "It is told, and nothing else went wrong.");
        }
        finally { try { File.Delete(report); } catch (IOException) { /* best effort */ } }
    }
}
