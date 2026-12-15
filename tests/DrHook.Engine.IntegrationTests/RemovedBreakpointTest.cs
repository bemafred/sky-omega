// Layer 1 — INTEGRATION TEST promoting probe 126: a removed breakpoint stops the session no more.
//
// Probe 126 found two ways a removed breakpoint still stopped it, on omega. Hits that other threads made before the
// removal were delivered by ICorDebug at the Continue after it, and WaitForStop surfaced a hit whose breakpoint has no
// entry as a Breakpoint stop: with 8 threads, 268 such stops in 46 of 50 removals, none on the thread of the stop the
// breakpoint was removed at. And RemoveBreakpoint did not look at pending breakpoints: one set and removed before its
// module loaded returned false, bound when the module loaded, and stopped the session 6,654 times in the next second.
// Now WaitForStop resumes a hit of a breakpoint that is not set, and RemoveBreakpoint forgets a pending one.

using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Engine;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class RemovedBreakpointTest
{
    [TestMethod]
    public void ABreakpointRemovedAtAStop_StopsTheSessionNoMore_ThoughOtherThreadsHitItBeforeTheRemoval()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        Assert.IsTrue(File.Exists(targetDll), $"Snapshot target DLL not found at {targetDll} — build dependency missing?");
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int line = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("VISIT_HERE", StringComparison.Ordinal)) + 1;
        Assert.IsTrue(line > 0, $"'VISIT_HERE' marker not found in {source}.");

        // Eight threads call Visit in a loop, so while the breakpoint is set every thread reaches it at once.
        var anomalies = new BoundedAnomalySink(256);
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { targetDll, "visit-on-threads", "8" },
            workingDirectory: null, sink: anomalies, entryModule: "DrHookSnapshotTarget");
        try
        {
            StopInfo? hold = session.WaitForStop(TimeSpan.FromSeconds(20));
            Assert.IsNotNull(hold, "No entry-module hold within 20 s.");
            Assert.AreEqual(StopReason.EntryModuleLoaded, hold.Reason, "The first stop is the entry-module hold.");

            // Ten removals, each at the breakpoint's first hit. In probe 126 nearly every removal had hits of other
            // threads behind it, delivered within 4 ms of the Continue.
            for (int round = 1; round <= 10; round++)
            {
                int id = session.SetBreakpointAtLine(source, line);
                Assert.AreNotEqual(0, id, $"Round {round}: the breakpoint at Program.cs:{line} did not bind.");
                session.Resume();
                StopInfo? hit = session.WaitForStop(TimeSpan.FromSeconds(20));
                Assert.IsNotNull(hit, $"Round {round}: no stop within 20 s of setting the breakpoint.");
                Assert.AreEqual(StopReason.Breakpoint, hit.Reason, $"Round {round}: the breakpoint's first hit.");
                Assert.IsTrue(session.RemoveBreakpoint(id), $"Round {round}: the breakpoint is removed.");

                session.Resume();
                StopInfo? after = session.WaitForStop(TimeSpan.FromMilliseconds(300));
                Assert.IsNull(after, $"Round {round}: nothing should stop the session after the removal; it stopped at a {after?.Reason}.");
                session.Pause();
                StopInfo? paused = session.WaitForStop(TimeSpan.FromSeconds(20));
                Assert.IsNotNull(paused, $"Round {round}: no Pause stop within 20 s.");
                Assert.AreEqual(StopReason.Pause, paused.Reason, $"Round {round}: the next stop is the Pause.");
            }

            EngineAnomaly[] removal = anomalies.Drain().Anomalies.Where(a => a.Operation.StartsWith("RemoveBreakpoint", StringComparison.Ordinal)).ToArray();
            Assert.AreEqual(0, removal.Length, $"Every deactivation succeeds: {string.Join("; ", removal.Select(a => a.Observed))}");
        }
        finally
        {
            session.Dispose();
        }
    }

    [TestMethod]
    public void APendingBreakpointRemoved_NeverBinds()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        Assert.IsTrue(File.Exists(targetDll), $"Snapshot target DLL not found at {targetDll} — build dependency missing?");
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        string[] lines = File.ReadAllLines(source);
        int removedLine = Array.FindIndex(lines, l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        int keptLine = Array.FindIndex(lines, l => l.Contains("SPAN_HERE", StringComparison.Ordinal)) + 1;
        Assert.IsTrue(removedLine > 0 && keptLine > 0, $"'SNAPSHOT_HERE' or 'SPAN_HERE' marker not found in {source}.");

        // The launch holds the target at the load of System.Private.CoreLib, the first module: the target's own module
        // has not loaded yet, so a breakpoint in it is pending.
        var anomalies = new BoundedAnomalySink(256);
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { targetDll },
            workingDirectory: null, sink: anomalies, entryModule: "System.Private.CoreLib");
        try
        {
            StopInfo? hold = session.WaitForStop(TimeSpan.FromSeconds(20));
            Assert.IsNotNull(hold, "No hold at System.Private.CoreLib's load within 20 s.");
            Assert.AreEqual(StopReason.EntryModuleLoaded, hold.Reason, "The first stop is the hold at System.Private.CoreLib's load.");

            // Two pending breakpoints: one in Worker.Compute, removed at once, and one in Worker.Scan, kept. Each beat of
            // the target calls Compute, then Scan: the first stop is Scan's breakpoint, and had the removed one bound,
            // Compute's would have come before it.
            int removed = session.SetBreakpointAtLine(source, removedLine);
            int kept = session.SetBreakpointAtLine(source, keptLine);
            Assert.IsTrue(removed != 0 && kept != 0, $"The breakpoints at Program.cs:{removedLine} and :{keptLine} were not registered.");
            Assert.AreEqual(0, session.ListBreakpoints().Count, "Before their module loads, both breakpoints are pending: none is set.");
            Assert.IsTrue(session.RemoveBreakpoint(removed), "A pending breakpoint is removed.");

            session.Resume();
            StopInfo? first = session.WaitForStop(TimeSpan.FromSeconds(20));
            Assert.IsNotNull(first, "No stop within 20 s: the kept breakpoint should have bound and been hit.");
            Assert.AreEqual(StopReason.Breakpoint, first.Reason, "The first stop is a breakpoint's.");
            string top = session.GetStackFrames()[0];
            StringAssert.Contains(top, "Scan", $"The first stop is the kept breakpoint's, in Worker.Scan, not the removed one's in Worker.Compute: {top}");
            Assert.AreEqual(kept, Assert.ContainsSingle(session.ListBreakpoints()).Id, "Only the kept breakpoint bound when the module loaded.");
        }
        finally
        {
            session.Dispose();
        }
    }
}
