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
using System.Text.RegularExpressions;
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
                // .NET 10 does not open the session while it is held; .NET 11 opens it and does not end it.
                StringAssert.Matches(doc.RootElement.GetProperty("message").GetString(), new Regex($"The runtime of process {session.ProcessId} did not (open a|stop the) session within 10 s"), $"snapshot: {held}");
            }
            Assert.IsTrue(clock.Elapsed < TimeSpan.FromSeconds(30), $"The snapshot ends near its bound of 10 s; it took {clock.Elapsed}.");

            // On .NET 11 the request itself can hang the runtime's diagnostics for good, and lose this session at the continue
            // (finding 143), so there is no snapshot to ask for afterwards. drhook_snapshot does not ask its own held target.
            if (DebugSession.ProcessRuntimeMajor is not 10) return;
            session.ClearBreakpoints();
            session.Resume();
            string running = await tools.Snapshot(session.ProcessId, "threads: the target runs", 500, CancellationToken.None);
            using (JsonDocument doc = JsonDocument.Parse(running))
                Assert.IsFalse(doc.RootElement.TryGetProperty("message", out _), $"The target runs, and its runtime answers. snapshot: {running}");
        }
        finally { session.Dispose(); }
    }

    // Finding 143. The session's own target is not asked while it is at a stop. On .NET 11 the request hung the runtime's
    // diagnostics in 4 of 5 runs and lost the session at the next continue in 3 of 4; on .NET 10 it cost 10 s.
    [TestMethod]
    public async Task ASnapshotOfTheSessionsOwnTargetAtAStop_IsRefusedAtOnce_AndTheSessionGoesOn()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        string journal = Path.Combine(Path.GetTempPath(), $"drhook-snapshot-held-{Guid.NewGuid():N}.ndjson");
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), journal);
        var tools = new DrHookTools(supervisor);
        try
        {
            string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll() }, source, marker, "stops at the beat");
            StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
            int pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();

            var clock = Stopwatch.StartNew();
            string held = await tools.Snapshot(pid, "refused: this session holds it", 500, CancellationToken.None);
            Assert.AreEqual("heldAtAStop", JsonDocument.Parse(held).RootElement.GetProperty("status").GetString(), $"snapshot: {held}");
            Assert.IsTrue(clock.Elapsed < TimeSpan.FromSeconds(5), $"Its runtime is not asked, so there is nothing to wait for; it took {clock.Elapsed}.");

            await tools.BreakClear();
            StringAssert.Contains(await tools.Continue("runs on", waitForBreakpoint: false), "\"status\": \"running\"", "The session goes on.");
            string running = await tools.Snapshot(pid, "threads: the target runs", 500, CancellationToken.None);
            Assert.IsFalse(JsonDocument.Parse(running).RootElement.TryGetProperty("message", out _), $"The target runs, and its runtime answers. snapshot: {running}");
            StringAssert.Contains(await tools.Pause("halts"), "\"stoppedReason\": \"pause\"", "The debugger still has its target.");
        }
        finally
        {
            await tools.Stop("the session ends");
            foreach (string file in new[] { journal, journal + ".1", journal + ".lock" })
                try { File.Delete(file); } catch (IOException) { /* best effort */ }
        }
        Assert.AreEqual(0, JsonDocument.Parse(supervisor.DrainAnomaliesAsJson()).RootElement.GetProperty("count").GetInt32(), "Nothing went wrong.");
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
