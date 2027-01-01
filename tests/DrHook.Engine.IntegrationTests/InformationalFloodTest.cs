// Layer 1 — INTEGRATION TEST for probe 42 (Dispose during _resumeHandler under informational flood).
//
// Promoted to integration tests under ADR-008 Increment 4 / Phase 8 mass promotion.
//
// Substrate-correctness hypothesis (per probe 42 redesigned, finding 65): when substrate's
// pump worker is inside _resumeHandler's controller.Continue(0) COM call processing
// Informational callbacks (CreateThread + ExitThread from Thread.Start/Join in target),
// Dispose must tear down cleanly. dispatch-settle (finding 65) prevents the race against
// concurrent mscordbi dispatch. Substrate must NOT emit WorkerException (would mean the
// _resumeHandler body threw across the pump boundary) and NOT emit WorkerSilentBreak (would
// mean stops fired against a no-stops target — substrate classification bug).
//
// At integration scale: target's RunBriefObservableWork generates the informational flood
// (10 × Thread.Start/Join). Substrate attaches, observes during the flood, Disposes mid-flight.
// Assert: zero WorkerException, zero WorkerSilentBreak; target exits naturally. Since ADR-016 6.6 (2026-11-24), also
// zero LateCallback: the detach leaves no callback of the flood un-continued.
//
// SYNC ON THE TARGET, NEVER THE CLOCK (finding 94's rule). Both tests used to sleep after attaching
// (200 ms, or 1 s + 500 ms) and assume the flood was then running. On omega-ubuntu (Linux arm64,
// 2026-10-26) the attach beat the VSTest hold, the [Fact] ran, and the testhost exited inside the
// 1 s wait: the test saw ProcessExited and never disposed during a flood at all. Now each test runs
// to a breakpoint on the work loop's TEST_RUNNING_HERE marker, resumes, and disposes on the first
// CreateThread callback after that: the flood has started and is still running.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Engine;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class InformationalFloodTest
{
    public TestContext TestContext { get; set; } = null!;

    private sealed class CollectingSink : IDebugEventSink
    {
        private readonly object _lock = new();
        private readonly List<EngineAnomaly> _anomalies = new();
        private int _eventCount;
        private int _floodArmed;

        public int EventCount => Volatile.Read(ref _eventCount);
        public IReadOnlyList<EngineAnomaly> Anomalies
        {
            get { lock (_lock) { return _anomalies.ToArray(); } }
        }

        /// <summary>Set by the first CreateThread callback after <see cref="ArmFlood"/>: the work loop's flood has begun.</summary>
        public ManualResetEventSlim FloodStarted { get; } = new();

        /// <summary>Count CreateThread callbacks from here on as the flood (call while stopped in the work loop).</summary>
        public void ArmFlood() => Volatile.Write(ref _floodArmed, 1);

        public void OnEvent(string name)
        {
            Interlocked.Increment(ref _eventCount);
            if (name == "CreateThread" && Volatile.Read(ref _floodArmed) == 1)
                FloodStarted.Set();
        }

        public void OnAnomaly(EngineAnomaly a) { lock (_lock) { _anomalies.Add(a); } }
    }

    [TestMethod, TestCategory("Proving")]
    public void AttachAndOwn_MtpTarget_DisposeDuringFlood_NoWorkerExceptionOrSilentBreak()
    {
        string targetExe = IntegrationTargetPaths.MtpTargetExe();
        Assert.IsTrue(File.Exists(targetExe), $"MTP target exe not found at {targetExe}.");

        using Process bootstrap = TargetSpawn.Mtp(targetExe, methodFilter: "RunBriefObservableWork");
        try
        {
            int pid = TargetSpawn.ExtractPid(bootstrap, TimeSpan.FromSeconds(30));
            var sink = new CollectingSink();

            string source = IntegrationTargetPaths.MtpTargetSource();
            int markerLine = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("TEST_RUNNING_HERE", StringComparison.Ordinal)) + 1;
            Assert.IsTrue(markerLine > 0, $"TEST_RUNNING_HERE marker not found in {source}.");

            using (DebugSession session = DebugSession.AttachAndOwn(pid, sink))
            {
                // Pause for a stop however early the attach landed, arm the work-loop breakpoint (pending until the
                // target assembly loads), and run to it, resuming any Pause or Break queued ahead of it.
                session.Pause();
                StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(5));
                Assert.IsNotNull(stop, "No stop within 5s of Pause.");
                int breakpointId = session.SetBreakpointAtLine("IdleTarget.cs", markerLine);
                Assert.AreNotEqual(0, breakpointId, $"Failed to set a breakpoint at IdleTarget.cs:{markerLine}.");
                do
                {
                    session.Resume();
                    stop = session.WaitForStop(TimeSpan.FromSeconds(30));
                    Assert.IsNotNull(stop, "The work-loop breakpoint was not hit within 30s.");
                }
                while (stop!.Reason is StopReason.Break or StopReason.Pause);
                Assert.AreEqual(StopReason.Breakpoint, stop.Reason);
                Assert.IsTrue(session.RemoveBreakpoint(breakpointId), "Could not remove the work-loop breakpoint.");

                // Resume into the flood. The pump now processes its Informational callbacks, calling _resumeHandler
                // per event; Dispose on the first one, mid-flood. 30 s bounds the wait as the other waits are bounded.
                sink.ArmFlood();
                session.Resume();
                Assert.IsTrue(sink.FloodStarted.Wait(TimeSpan.FromSeconds(30), TestContext.CancellationToken),
                    "No CreateThread callback within 30s of resuming into the work loop.");
            }

            // Substrate-correctness assertions:
            EngineAnomaly[] workerExceptions = sink.Anomalies.Where(a => a.Kind == AnomalyKind.WorkerException).ToArray();
            Assert.AreEqual(0, workerExceptions.Length,
                $"Expected 0 WorkerException; got {workerExceptions.Length}. _resumeHandler body threw through pump boundary — substrate bug.");

            EngineAnomaly[] workerSilentBreaks = sink.Anomalies.Where(a => a.Kind == AnomalyKind.WorkerSilentBreak).ToArray();
            Assert.AreEqual(0, workerSilentBreaks.Length,
                $"Expected 0 WorkerSilentBreak; got {workerSilentBreaks.Length}. Stop fired against no-stops target — substrate classification bug.");

            // ADR-016 6.6: the detach leaves no callback un-continued. Until 2026-11-24 the pump was disposed before the
            // session's Stop, and a callback of the flood in between was dropped without a Continue (LateCallback), in
            // almost every detach of a busy target (finding 102).
            EngineAnomaly[] lateCallbacks = sink.Anomalies.Where(a => a.Kind == AnomalyKind.LateCallback).ToArray();
            Assert.AreEqual(0, lateCallbacks.Length,
                $"Expected 0 LateCallback; got {lateCallbacks.Length}: {string.Join("; ", lateCallbacks.Select(a => a.Observed))}. A callback came after the pump had closed.");

            // Increment 3 discipline assertion.
            bool exitedNaturally = TargetSpawn.EndsByItself(bootstrap);
            Assert.IsTrue(exitedNaturally,
                "MTP target did not end by itself within a minute of the Dispose — Layer 1 discipline violation.");
        }
        finally
        {
            try { if (!bootstrap.HasExited) bootstrap.Kill(entireProcessTree: true); } catch { }
        }
    }

    // ADR-016 6.6: a borrowed detach in the middle of a sustained flood drops no callback. Before 2026-11-24 a borrowed
    // Dispose closed the pump, waited 50 ms (BorrowedDeathCheckSettleMs) and only then synchronized the target, and in that
    // window the flood's next callback was dropped without a Continue: 754 of 760 detach sessions of probe 102 reported
    // one (finding 102). An owned Dispose synchronizes right after closing the pump, which leaves too short a window to
    // show it reliably; so this test detaches a borrowed session.
    //
    // It asserts only what DrHook does. How the target ends is not asserted: on Windows a detach can leave a busy target
    // held, or end it, through a handle mscordbi closes in it twice (finding 118), so the test ends the target itself.
    [TestMethod, TestCategory("Proving")]
    public void Attach_MtpTarget_BorrowedDisposeDuringASustainedFlood_DropsNoCallback()
    {
        string targetExe = IntegrationTargetPaths.MtpTargetExe();
        Assert.IsTrue(File.Exists(targetExe), $"MTP target exe not found at {targetExe}.");

        using Process bootstrap = TargetSpawn.Mtp(targetExe, methodFilter: "RunThreadFlood");
        try
        {
            int pid = TargetSpawn.ExtractPid(bootstrap, TimeSpan.FromSeconds(30));
            var sink = new CollectingSink();

            string source = IntegrationTargetPaths.MtpTargetSource();
            int markerLine = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("TEST_FLOODING_HERE", StringComparison.Ordinal)) + 1;
            Assert.IsTrue(markerLine > 0, $"TEST_FLOODING_HERE marker not found in {source}.");

            using (DebugSession session = DebugSession.Attach(pid, sink))
            {
                // Pause for a stop however early the attach landed, arm the flood's breakpoint (pending until the target
                // assembly loads), and run to it, resuming any Pause or Break queued ahead of it.
                session.Pause();
                StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(5));
                Assert.IsNotNull(stop, "No stop within 5s of Pause.");
                int breakpointId = session.SetBreakpointAtLine("IdleTarget.cs", markerLine);
                Assert.AreNotEqual(0, breakpointId, $"Failed to set a breakpoint at IdleTarget.cs:{markerLine}.");
                do
                {
                    session.Resume();
                    stop = session.WaitForStop(TimeSpan.FromSeconds(30));
                    Assert.IsNotNull(stop, "The flood's breakpoint was not hit within 30s.");
                }
                while (stop!.Reason is StopReason.Break or StopReason.Pause);
                Assert.AreEqual(StopReason.Breakpoint, stop.Reason);
                Assert.IsTrue(session.RemoveBreakpoint(breakpointId), "Could not remove the flood's breakpoint.");

                // Resume into the flood and detach on its first thread: the next callbacks are already on their way.
                sink.ArmFlood();
                session.Resume();
                Assert.IsTrue(sink.FloodStarted.Wait(TimeSpan.FromSeconds(30), TestContext.CancellationToken),
                    "No CreateThread callback within 30s of resuming into the flood.");
            }

            EngineAnomaly[] lateCallbacks = sink.Anomalies.Where(a => a.Kind == AnomalyKind.LateCallback).ToArray();
            Assert.AreEqual(0, lateCallbacks.Length,
                $"Expected 0 LateCallback; got {lateCallbacks.Length}: {string.Join("; ", lateCallbacks.Select(a => a.Observed))}. A callback came after the pump had closed (ADR-016 6.6).");

            EngineAnomaly[] workerExceptions = sink.Anomalies.Where(a => a.Kind == AnomalyKind.WorkerException).ToArray();
            Assert.AreEqual(0, workerExceptions.Length, $"Expected 0 WorkerException; got {workerExceptions.Length}.");
        }
        finally
        {
            try { if (!bootstrap.HasExited) bootstrap.Kill(entireProcessTree: true); } catch { }
        }
    }

    [TestMethod, TestCategory("Proving")]
    public void AttachAndOwn_VstestTestHost_DisposeDuringFlood_NoWorkerExceptionOrSilentBreak()
    {
        string targetProject = IntegrationTargetPaths.VstestTargetProjectPath();
        Assert.IsTrue(File.Exists(targetProject), $"VSTest target csproj not found at {targetProject}.");

        // The timeline: one line per step, from the test's own thread, in UTC to line up with the CI log, printed
        // with the test's output when it fails or times out. On the GitHub macOS runners this test has hit the 120 s
        // limit with nothing to show where the time went (2026-10-30).
        using VstestRun run = TargetSpawn.Vstest(targetProject, methodFilter: "RunBriefObservableWork");
        Console.WriteLine($"{DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}  dotnet test started, process group {run.ProcessGroup}");
        try
        {
            int testHostPid = run.ExtractPid(TimeSpan.FromSeconds(60));
            Console.WriteLine($"{DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}  testhost pid {testHostPid}");
            var sink = new CollectingSink();

            string source = IntegrationTargetPaths.VstestTargetSource();
            int markerLine = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("TEST_RUNNING_HERE", StringComparison.Ordinal)) + 1;
            Assert.IsTrue(markerLine > 0, $"TEST_RUNNING_HERE marker not found in {source}.");

            using (DebugSession session = DebugSession.AttachAndOwn(testHostPid, sink))
            {
                Console.WriteLine($"{DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}  attached");
                // Pause for a stop however early the attach landed (finding 91: an attach that lands first skips the
                // VSTEST_HOST_DEBUG hold's Break, one that lands later gets it), arm the [Fact] breakpoint (pending
                // until the test assembly loads), and run to it, resuming the Pause and any Break queued ahead of it.
                session.Pause();
                StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(5));
                Console.WriteLine($"{DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}  first stop: {stop?.Reason.ToString() ?? "none"}");
                Assert.IsNotNull(stop, "No stop within 5s of Pause.");
                int breakpointId = session.SetBreakpointAtLine("IdleFact.cs", markerLine);
                Console.WriteLine($"{DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}  breakpoint {breakpointId} at IdleFact.cs:{markerLine}");
                Assert.AreNotEqual(0, breakpointId, $"Failed to set a breakpoint at IdleFact.cs:{markerLine}.");
                do
                {
                    session.Resume();
                    stop = session.WaitForStop(TimeSpan.FromSeconds(30));
                    Console.WriteLine($"{DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}  resumed; stop: {stop?.Reason.ToString() ?? "none"}");
                    Assert.IsNotNull(stop, "The [Fact] breakpoint was not hit within 30s.");
                }
                while (stop!.Reason is StopReason.Break or StopReason.Pause);
                Assert.AreEqual(StopReason.Breakpoint, stop.Reason);
                Assert.IsTrue(session.RemoveBreakpoint(breakpointId), "Could not remove the [Fact] breakpoint.");
                Console.WriteLine($"{DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}  breakpoint removed");

                // Resume into the flood with no stop pending — the no-stops target this test's hypothesis needs —
                // and Dispose on its first CreateThread callback, mid-flood. The work loop starts a thread within
                // milliseconds of the resume; 30 s is the bound the other waits use, so a flood that never starts
                // fails here instead of waiting out the test's 120 s limit.
                sink.ArmFlood();
                session.Resume();
                Assert.IsTrue(sink.FloodStarted.Wait(TimeSpan.FromSeconds(30), TestContext.CancellationToken),
                    "No CreateThread callback within 30s of resuming into the work loop.");
                Console.WriteLine($"{DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}  flood started; disposing");
            }
            Console.WriteLine($"{DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}  disposed; anomalies: [{string.Join(", ", sink.Anomalies.Select(a => a.Kind.ToString()))}]");

            EngineAnomaly[] workerExceptions = sink.Anomalies.Where(a => a.Kind == AnomalyKind.WorkerException).ToArray();
            Assert.AreEqual(0, workerExceptions.Length,
                $"Expected 0 WorkerException; got {workerExceptions.Length}.");

            EngineAnomaly[] workerSilentBreaks = sink.Anomalies.Where(a => a.Kind == AnomalyKind.WorkerSilentBreak).ToArray();
            Assert.AreEqual(0, workerSilentBreaks.Length,
                $"Expected 0 WorkerSilentBreak; got {workerSilentBreaks.Length}.");

            // ADR-016 6.6, as in the MTP variant: no callback of the flood is dropped at the detach.
            EngineAnomaly[] lateCallbacks = sink.Anomalies.Where(a => a.Kind == AnomalyKind.LateCallback).ToArray();
            Assert.AreEqual(0, lateCallbacks.Length,
                $"Expected 0 LateCallback; got {lateCallbacks.Length}: {string.Join("; ", lateCallbacks.Select(a => a.Observed))}. A callback came after the pump had closed.");

            bool exitedNaturally = run.EndsByItself();
            Console.WriteLine($"{DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}  dotnet test exited: {exitedNaturally}");
            Assert.IsTrue(exitedNaturally,
                "VSTest dotnet-test bootstrap did not exit naturally within a minute — Layer 1 discipline violation.");
        }
        finally
        {
            run.KillGroup(); // finding 90: the group kill also reaches a testhost orphaned while waiting for a debugger
            Console.WriteLine($"{DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}  process group killed");
        }
    }
}
