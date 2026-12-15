// Layer 1 — INTEGRATION TEST promoting probe 126: a removed breakpoint stops the session no more.
//
// Probe 126 found two ways a removed breakpoint still stopped it, on omega. Hits that other threads made before the
// removal were delivered by ICorDebug at the Continue after it, and WaitForStop surfaced a hit whose breakpoint has no
// entry as a Breakpoint stop: with 8 threads, 268 such stops in 46 of 50 removals, none on the thread of the stop the
// breakpoint was removed at. And RemoveBreakpoint did not look at pending breakpoints: one set and removed before its
// module loaded returned false, bound when the module loaded, and stopped the session 6,654 times in the next second.
// Now WaitForStop resumes a hit of a breakpoint that is not set, and RemoveBreakpoint forgets a pending one.
//
// The pending breakpoint is tested here: one thread, the same outcome on every run. The hits of other threads are not.
// Whether one comes at all depends on how the target's threads are scheduled, which a test does not control; a test of
// them needs threads that keep hitting the line, and pausing such a target took 1 to 7 s on the 4-core test runners,
// and once on Windows arm64 had not ended after 70 s (CI runs 49488563470 and 49513025345, probe run 49513031015).
// Probe 126 and its records are the evidence for that path, and for its fix.

using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Engine;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class RemovedBreakpointTest
{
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
            // Listed as pending, since the DrHook audit's item 9 (2026-12-15); until then a pending breakpoint was in no list.
            Assert.IsTrue(session.ListBreakpoints() is [PendingLineBreakpointInfo, PendingLineBreakpointInfo],
                $"Before their module loads, both breakpoints are pending: none is set. {string.Join(", ", session.ListBreakpoints())}");
            Assert.IsTrue(session.RemoveBreakpoint(removed), "A pending breakpoint is removed.");

            session.Resume();
            StopInfo? first = session.WaitForStop(TimeSpan.FromSeconds(20));
            Assert.IsNotNull(first, "No stop within 20 s: the kept breakpoint should have bound and been hit.");
            Assert.AreEqual(StopReason.Breakpoint, first.Reason, "The first stop is a breakpoint's.");
            string top = session.GetStackFrames()[0];
            StringAssert.Contains(top, "Scan", $"The first stop is the kept breakpoint's, in Worker.Scan, not the removed one's in Worker.Compute: {top}");
            BreakpointInfo bound = Assert.ContainsSingle(session.ListBreakpoints());
            Assert.AreEqual(kept, bound.Id, "Only the kept breakpoint bound when the module loaded.");
            Assert.IsInstanceOfType<LineBreakpointInfo>(bound, "The kept breakpoint is set, no longer pending.");
        }
        finally
        {
            session.Dispose();
        }
    }
}
