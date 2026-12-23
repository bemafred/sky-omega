// Layer 1 — INTEGRATION TEST: what is asked of a target that runs, watched, after a drhook_continue that did not wait.
//
// DrHook audit 2026-12-15, item 20 (finding 141). ICorDebug answers about modules, frames and variables for a target that stands
// still. drhook_break_source set its breakpoint while the target ran, beside the callback pump's thread. Of 3,000 set as
// their module loaded, 65 stayed pending for good, and now and then the walk through the modules crashed the debugger
// (probe 141). drhook_locals found "0 variables" and did not say that the target ran. Now the engine refuses such an
// operation unless the target is at a stop, and drhook-worker halts a running target for a change of its breakpoints and
// lets it run on. The loss depends on timing, so probe 141 measures it; these tests hold the rule that prevents it.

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
public sealed class RunningTargetTest
{
    [TestMethod]
    public void ARunningTarget_IsNotRead_AndABreakpointIsSetWhileItIsHalted()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll() },
            workingDirectory: null, sink: new BoundedAnomalySink(64), entryModule: "DrHookSnapshotTarget");
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.Resume();
            Assert.IsNull(session.WaitForStop(TimeSpan.FromSeconds(1)), "Nothing stops the target: it runs.");

            Assert.ThrowsExactly<InvalidOperationException>(() => session.SetBreakpointAtLine(source, marker), "A breakpoint set in a running target.");
            Assert.ThrowsExactly<InvalidOperationException>(() => session.EnumerateModules(), "The modules of a running target.");
            Assert.ThrowsExactly<InvalidOperationException>(() => session.GetLocals(), "The locals of a running target.");
            Assert.AreEqual(0, session.ListBreakpoints().Count, "The breakpoints can be listed at any time; none was set.");

            int id = 0;
            StopInfo? halted = session.WhileHalted(TimeSpan.FromSeconds(20), () => id = session.SetBreakpointAtLine(source, marker));

            Assert.AreEqual(StopReason.Pause, halted?.Reason, "The target was halted for it.");
            Assert.IsTrue(id > 0, "The breakpoint was set while the target was halted.");
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The target ran on, and stops at the breakpoint.");
        }
        finally { session.Dispose(); }
    }

    [TestMethod]
    public async Task TheBreakpointTools_ChangeAWatchedTargetsBreakpoints_ItRunsOn_AndAnInspectionSaysThatItRuns()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        string[] lines = File.ReadAllLines(source);
        int first = Array.FindIndex(lines, l => l.Contains("SPAN_HERE", StringComparison.Ordinal)) + 1;
        int beat = Array.FindIndex(lines, l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        var logs = new BoundedLogSink(1024);
        using var session = new EngineSteppingSession(logs);
        string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll() }, cwd: null,
            source, first, hypothesis: "stops before the beats", env: null, CancellationToken.None);
        StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
        int pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
        try
        {
            await session.ClearBreakpointsAsync(category: null, CancellationToken.None);
            await session.ContinueAsync("runs watched", waitForBreakpoint: false, CancellationToken.None);

            StringAssert.Contains(await session.InspectVariablesAsync(depth: 0, "asked of a running target", CancellationToken.None), "The target is running", "drhook_locals says that the target runs.");
            StringAssert.Contains(await session.ExpandAsync("n", Array.Empty<string>(), "asked of a running target", CancellationToken.None), "The target is running", "drhook_expand says that the target runs.");

            string set = await session.SetBreakpointAsync(source, beat, condition: null, hitCount: null, logMessage: "n={n}", suspend: "none", CancellationToken.None);
            StringAssert.Contains(set, "\"status\": \"added\"", $"The logpoint is set in the running target: {set}");
            Assert.IsTrue(session.Watching, "The target runs on, watched.");
            int logged = 0;
            var waited = Stopwatch.StartNew();
            while (logged == 0 && waited.Elapsed < TimeSpan.FromSeconds(20))
            {
                session.WatchWhileRunning(TimeSpan.FromMilliseconds(100));
                logged += logs.Drain().Records.Count;
            }
            Assert.IsTrue(logged > 0, "The target ran on into the logpoint.");

            int id = JsonDocument.Parse(set).RootElement.GetProperty("id").GetInt32();
            StringAssert.Contains(await session.RemoveByIdAsync(id, CancellationToken.None), "\"status\": \"removed\"", "The logpoint is removed from the running target.");
            Assert.IsTrue(session.Watching, "The target still runs, watched.");
            Assert.AreEqual(0, JsonDocument.Parse(session.ListBreakpoints()).RootElement.GetProperty("count").GetInt32(), "No breakpoint is left.");

            string paused = await session.PauseAsync("halts", CancellationToken.None);
            StringAssert.Contains(paused, "\"stoppedReason\": \"pause\"", $"The operator's own pause still halts it: {paused}");
        }
        finally
        {
            session.Dispose();
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }
}
