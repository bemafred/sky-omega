// Layer 1 — INTEGRATION TEST: drhook_break_clear clears what the engine has armed, and refuses a category it does not know.
//
// DrHook audit 2026-12-15, item 10. The session drhook-mcp's worker runs (EngineSteppingSession) kept maps of its own beside
// the engine's lists, keyed by file:line and by function name, and drhook_break_clear walked those. A second breakpoint at
// a line replaced the first's id in the map, so a clear left the first armed. And a category other than the three exact
// names cleared nothing and said "cleared". Now the session keeps no such maps: remove and clear read the engine's lists.

using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Worker;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class BreakpointClearTest
{
    // The launch sets a breakpoint at the marker; a logpoint at the same line is the second there.
    [TestMethod]
    public async Task TwoBreakpointsAtOneLine_AreBothCleared()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        Assert.IsTrue(File.Exists(targetDll), $"Snapshot target DLL not found at {targetDll} — build dependency missing?");
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        Assert.IsTrue(marker > 0, $"'SNAPSHOT_HERE' marker not found in {source}.");

        using var session = new EngineSteppingSession(new CompositeEventSink());
        int pid = 0;
        try
        {
            string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), new[] { "exec", targetDll }, cwd: null,
                source, marker, hypothesis: "stops in Worker.Compute", env: null, CancellationToken.None);
            using (JsonDocument doc = JsonDocument.Parse(launch))
            {
                Assert.AreEqual("breakpoint", doc.RootElement.GetProperty("stoppedReason").GetString(), $"launch: {launch}");
                pid = doc.RootElement.GetProperty("pid").GetInt32();
            }
            string logpoint = await session.SetBreakpointAsync(source, marker, condition: null, hitCount: null,
                logMessage: "n={n}", suspend: "none", CancellationToken.None);
            StringAssert.Contains(logpoint, "\"status\": \"added\"", $"logpoint: {logpoint}");

            string cleared = await session.ClearBreakpointsAsync(category: null, CancellationToken.None);
            using (JsonDocument doc = JsonDocument.Parse(cleared))
                Assert.AreEqual(2, doc.RootElement.GetProperty("sourceCleared").GetInt32(), $"Both breakpoints at line {marker} are cleared: {cleared}");

            string listed = session.ListBreakpoints();
            using JsonDocument listDoc = JsonDocument.Parse(listed);
            Assert.AreEqual(0, listDoc.RootElement.GetProperty("count").GetInt32(), $"Nothing is left armed: {listed}");
        }
        finally
        {
            try { session.Dispose(); } catch { /* idempotent */ }
            if (pid != 0) { try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ } }
        }
    }

    [TestMethod]
    public async Task AnUnknownCategory_IsRefused_AndADifferentlyCasedOneClears()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        Assert.IsTrue(File.Exists(targetDll), $"Snapshot target DLL not found at {targetDll} — build dependency missing?");
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        Assert.IsTrue(marker > 0, $"'SNAPSHOT_HERE' marker not found in {source}.");

        using var session = new EngineSteppingSession(new CompositeEventSink());
        int pid = 0;
        try
        {
            string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), new[] { "exec", targetDll }, cwd: null,
                source, marker, hypothesis: "stops in Worker.Compute", env: null, CancellationToken.None);
            using (JsonDocument doc = JsonDocument.Parse(launch))
            {
                Assert.AreEqual("breakpoint", doc.RootElement.GetProperty("stoppedReason").GetString(), $"launch: {launch}");
                pid = doc.RootElement.GetProperty("pid").GetInt32();
            }

            string refused = await session.ClearBreakpointsAsync("sources", CancellationToken.None);
            StringAssert.Contains(refused, "Unknown category", $"'sources' is no category: {refused}");
            string listed = session.ListBreakpoints();
            using (JsonDocument doc = JsonDocument.Parse(listed))
                Assert.AreEqual(1, doc.RootElement.GetProperty("count").GetInt32(), $"The launch's breakpoint is still armed: {listed}");

            string cleared = await session.ClearBreakpointsAsync("Source", CancellationToken.None);
            using (JsonDocument doc = JsonDocument.Parse(cleared))
                Assert.AreEqual(1, doc.RootElement.GetProperty("sourceCleared").GetInt32(), $"'Source' is the source category: {cleared}");
        }
        finally
        {
            try { session.Dispose(); } catch { /* idempotent */ }
            if (pid != 0) { try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ } }
        }
    }
}
