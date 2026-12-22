// Layer 1 — INTEGRATION TEST: a snapshot of a process whose runtime does not answer ends, and says so.
//
// A debugger that holds the target at a stop holds its runtime too, the thread that answers diagnostics requests among it.
// Until 2026-12-23 drhook_snapshot waited for such a runtime for good: at the open, and, when the runtime fell silent during
// the capture, at the stop (finding 139 met the second kind in the runtime itself). Its monitor's open was bounded already.

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Engine.Diagnostics;
using SkyOmega.DrHook.Mcp;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class SnapshotAnswerTest
{
    [TestMethod]
    public async Task ASnapshotOfATargetHeldAtAStop_SaysThatItsRuntimeDoesNotAnswer_AndOneAfterTheContinueIsTaken()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { IntegrationTargetPaths.SnapshotTargetDll() },
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookSnapshotTarget");
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, marker);
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at SNAPSHOT_HERE is hit.");

            // The snapshot runs in drhook-mcp itself, so this supervisor starts no worker.
            using var supervisor = new Supervisor(AppContext.BaseDirectory, Path.Combine(Path.GetTempPath(), $"drhook-snapshot-answer-{Guid.NewGuid():N}.log"));
            var tools = new DrHookTools(supervisor);
            var clock = Stopwatch.StartNew();
            string held = await tools.Snapshot(session.ProcessId, "no answer: the debugger holds the runtime", 500, CancellationToken.None);
            using (JsonDocument doc = JsonDocument.Parse(held))
            {
                Assert.AreEqual("notAnswering", doc.RootElement.GetProperty("status").GetString(), $"snapshot: {held}");
                StringAssert.Contains(doc.RootElement.GetProperty("message").GetString(), "did not open a session within 10 s", $"snapshot: {held}");
            }
            Assert.IsTrue(clock.Elapsed < TimeSpan.FromSeconds(30), $"The snapshot ends near its bound of 10 s; it took {clock.Elapsed}.");

            session.ClearBreakpoints();
            session.Resume();
            string running = await tools.Snapshot(session.ProcessId, "threads: the target runs", 500, CancellationToken.None);
            using (JsonDocument doc = JsonDocument.Parse(running))
                Assert.IsFalse(doc.RootElement.TryGetProperty("message", out _), $"The target runs, and its runtime answers. snapshot: {running}");
        }
        finally { session.Dispose(); }
    }

    [TestMethod]
    public async Task ATargetThatIsHaltedDuringTheCapture_EndsTheSnapshotToo()
    {
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { IntegrationTargetPaths.SnapshotTargetDll() },
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookSnapshotTarget");
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.Resume();
            Thread.Sleep(1000); // main runs, and its loop beats

            var clock = Stopwatch.StartNew();
            Task<ObservationSnapshot> capture = new StackInspector().CaptureAsync(session.ProcessId, 3000, "halted on the way", CancellationToken.None);
            await Task.Delay(1500);
            session.Pause();
            Assert.AreEqual(StopReason.Pause, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The target is halted while the capture runs.");

            RuntimeNotAnsweringException silent = await Assert.ThrowsExactlyAsync<RuntimeNotAnsweringException>(() => capture);
            StringAssert.Contains(silent.Message, "within 10 s", "It says how long it waited.");
            Assert.IsTrue(clock.Elapsed < TimeSpan.FromSeconds(40), $"The capture of 3 s and the bound of 10 s; it took {clock.Elapsed}.");
            Assert.AreEqual(0, Directory.GetFiles(Path.GetTempPath(), $"drhook-snapshot-{session.ProcessId}-*").Length, "Its trace file is deleted.");
            session.Resume();
        }
        finally { session.Dispose(); }
    }
}
