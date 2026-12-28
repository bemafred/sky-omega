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
using Microsoft.Diagnostics.NETCore.Client;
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

            // The first request is still open, so a second snapshot waits for that one and makes none of its own.
            string again = await tools.Snapshot(session.ProcessId, "no answer: the debugger still holds the runtime", 500, CancellationToken.None);
            StringAssert.Contains(JsonDocument.Parse(again).RootElement.GetProperty("message").GetString(), "did not answer an earlier snapshot's request within 10 s", $"snapshot: {again}");

            // The debugger that holds the target, here this test's own, keeps its session, and the next snapshot is taken. On .NET 11 the
            // first one's giving up lost the session, or hung the runtime's diagnostics, 8 of 10 times (finding 143).
            session.ClearBreakpoints();
            session.Resume();
            string running = await tools.Snapshot(session.ProcessId, "threads: the target runs", 500, CancellationToken.None);
            using (JsonDocument doc = JsonDocument.Parse(running))
                Assert.IsFalse(doc.RootElement.TryGetProperty("message", out _), $"The target runs, and its runtime answers. snapshot: {running}");
        }
        finally { session.Dispose(); }
    }

    // The session's own target is not asked while it is at a stop: its managed threads stand still, so there is nothing to sample,
    // and its runtime does not finish the request before it is let go.
    [TestMethod]
    public async Task ASnapshotOfTheSessionsOwnTargetAtAStop_IsRefusedAtOnce_AndTheSessionGoesOn()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        string journal = Path.Combine(Path.GetTempPath(), $"drhook-snapshot-held-{Guid.NewGuid():N}.ndjson");
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), journal);
        var tools = new DrHookTools(supervisor);
        string stop = "";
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
            stop = await tools.Stop("the session ends");
            foreach (string file in new[] { journal, journal + ".1", journal + ".lock" })
                try { File.Delete(file); } catch (IOException) { /* best effort */ }
        }
        Assert.AreEqual("", string.Join("; ", JsonDocument.Parse(supervisor.DrainAnomaliesAsJson()).RootElement.GetProperty("anomalies").EnumerateArray().Where(a => a.GetProperty("kind").GetString() != "LaunchRepeated").Select(a => a.GetRawText())), $"Nothing went wrong. stop: {stop}");
    }

    [TestMethod]
    public async Task ATargetThatIsHaltedDuringTheCapture_EndsTheSnapshotToo()
    {
        string report = Path.Combine(Path.GetTempPath(), $"drhook-runs-{Guid.NewGuid():N}.txt");
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { IntegrationTargetPaths.SnapshotTargetDll(), "say-running", report },
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookSnapshotTarget");
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.Resume();
            Assert.IsTrue(SpinWait.SpinUntil(() => File.Exists(report), TimeSpan.FromSeconds(120)), "The target says that its loop runs.");

            var halted = new TaskCompletionSource();
            Task<ObservationSnapshot> capture = new StackInspector { Window = (_, _) => halted.Task }.CaptureAsync(session.ProcessId, 3000, "halted on the way", CancellationToken.None);
            Assert.IsTrue(SpinWait.SpinUntil(() => capture.IsCompleted || Directory.GetFiles(Path.GetTempPath(), $"drhook-snapshot-{session.ProcessId}-*").Length == 1, TimeSpan.FromSeconds(120)) && !capture.IsCompleted, "The capture is under way: it makes its file once the runtime has opened its session.");
            session.Pause();
            Assert.AreEqual(StopReason.Pause, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The target is halted while the capture runs.");
            var clock = Stopwatch.StartNew();
            halted.SetResult();

            RuntimeNotAnsweringException silent = await Assert.ThrowsExactlyAsync<RuntimeNotAnsweringException>(() => capture);
            StringAssert.Contains(silent.Message, "within 10 s", "It says how long it waited.");
            Assert.IsTrue(clock.Elapsed < TimeSpan.FromSeconds(40), $"The bound of 10 s, and no wait without end; it took {clock.Elapsed}.");
            Assert.AreEqual(0, Directory.GetFiles(Path.GetTempPath(), $"drhook-snapshot-{session.ProcessId}-*").Length, "Its trace file is deleted.");
            session.Resume();
        }
        finally
        {
            session.Dispose();
            try { File.Delete(report); } catch (IOException) { /* best effort */ }
        }
    }

    [TestMethod]
    public async Task ATargetThatEndsDuringTheCapture_EndsTheSnapshotAtOnce_AndLeavesNoFile()
    {
        using Process target = Process.Start(new ProcessStartInfo(IntegrationTargetPaths.DotnetHost(), new[] { IntegrationTargetPaths.SnapshotTargetDll(), "say-running" }) { RedirectStandardOutput = true })!;
        try
        {
            Assert.AreEqual("running", target.StandardOutput.ReadLine(), "The target says that its own code runs.");
            var ended = new TaskCompletionSource();
            Task<ObservationSnapshot> capture = new StackInspector { Window = (_, _) => ended.Task }.CaptureAsync(target.Id, 3000, "ends on the way", CancellationToken.None);
            Assert.IsTrue(SpinWait.SpinUntil(() => capture.IsCompleted || Directory.GetFiles(Path.GetTempPath(), $"drhook-snapshot-{target.Id}-*").Length == 1, TimeSpan.FromSeconds(120)) && !capture.IsCompleted, "The capture is under way: it makes its file once the runtime has opened its session.");
            target.Kill();
            target.WaitForExit();
            var clock = Stopwatch.StartNew();
            ended.SetResult();

            Exception? told = null;
            try { await capture; } catch (Exception ex) { told = ex; }
            Assert.IsInstanceOfType<ServerNotAvailableException>(told, $"The process is gone, and that is what the caller is told: {told}");
            Assert.IsTrue(clock.Elapsed < TimeSpan.FromSeconds(8), $"There is no wait for an answer that cannot come; it took {clock.Elapsed}.");
            Assert.AreEqual(0, Directory.GetFiles(Path.GetTempPath(), $"drhook-snapshot-{target.Id}-*").Length, "Its trace file is deleted.");
        }
        finally { if (!target.HasExited) target.Kill(); }
    }
}
