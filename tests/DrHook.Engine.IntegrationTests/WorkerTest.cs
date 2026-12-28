// Layer 1 — INTEGRATION TEST: the debugger worker (ADR-016 6.7's design, accepted 2026-11-21).
//
// drhook-mcp's supervisor runs every session in a drhook-worker of its own, and relays the session's tools to it over
// the worker's stdin and stdout. These tests drive the supervisor as drhook-mcp's tools do, with the worker this
// suite's build carries in worker/ beside drhook-mcp: a session through a worker, whose records reach drhook-mcp's
// drain buffers; a target that ends before its breakpoint; drhook-mcp ending with a session open, at a stop and during
// a continue that waits; a target drhook_stop left running, held by its worker and killed through it; and a worker that
// stops answering, discarded. The session's own logic keeps its tests in this process (SessionEndTest and the others
// drive EngineSteppingSession directly).

using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Engine.Interop;
using SkyOmega.DrHook.Mcp;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class WorkerTest
{
    public TestContext TestContext { get; set; } = null!;

    // The worker drhook-mcp's build carries, copied beside drhook-mcp into this suite's output.
    private static readonly string WorkerDirectory = Path.Combine(AppContext.BaseDirectory, "worker");

    // Each test's own journal, not the one in DrHook's directory.
    private readonly string _journal = Path.Combine(Path.GetTempPath(), $"drhook-worker-test-journal-{Guid.NewGuid():N}.ndjson");

    [TestCleanup]
    public void DeleteTheJournal()
    {
        foreach (string file in new[] { _journal, _journal + ".1", _journal + ".lock" })
            try { File.Delete(file); } catch (IOException) { /* best effort */ }
    }

    [TestMethod]
    public async Task ASession_RunsInAWorkerOfItsOwn_ItsAnomaliesReachTheDrain_AndTheWorkerEndsWithIt()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        using var supervisor = new Supervisor(WorkerDirectory, _journal);
        int pid = 0;
        try
        {
            string launch = (await supervisor.CallAsync("drhook_launch", Launch(targetDll, source, "SNAPSHOT_HERE"), CancellationToken.None)).Result!;
            using (JsonDocument doc = JsonDocument.Parse(launch))
            {
                Assert.AreEqual("launched", doc.RootElement.GetProperty("status").GetString(), $"launch: {launch}");
                Assert.AreEqual("breakpoint", doc.RootElement.GetProperty("stoppedReason").GetString(), $"launch: {launch}");
                pid = doc.RootElement.GetProperty("pid").GetInt32();
            }
            int worker = supervisor.SessionWorkerPid ?? throw new AssertFailedException("No worker is in session after the launch.");
            Assert.AreNotEqual(Environment.ProcessId, worker, "The session must run in a worker, not in drhook-mcp.");
            if (!OperatingSystem.IsWindows())
                Assert.AreEqual(worker, ProcessParentage.ParentOf(pid), "The target is the worker's child: the worker launched it.");

            // depth 999 is clamped, once for the locals and once for the arguments (probe 41): two DepthClamped
            // anomalies, raised in the worker and forwarded to drhook-mcp's buffer.
            string locals = (await supervisor.CallAsync("drhook_locals", new JsonObject { ["hypothesis"] = "doubled and contribution", ["depth"] = 999 }, CancellationToken.None)).Result!;
            StringAssert.Contains(locals, "\"contribution\"", $"locals: {locals}");
            using (JsonDocument drained = JsonDocument.Parse(supervisor.DrainAnomaliesAsJson()))
            {
                int clamped = 0;
                foreach (JsonElement a in drained.RootElement.GetProperty("anomalies").EnumerateArray())
                    if (a.GetProperty("kind").GetString() == "DepthClamped") clamped++;
                Assert.AreEqual(2, clamped, $"drained: {drained.RootElement}");
            }

            string stopped = (await supervisor.CallAsync("drhook_stop", new JsonObject { ["hypothesis"] = "the session ends" }, CancellationToken.None)).Result!;
            StringAssert.Contains(stopped, "\"status\": \"stopped\"", $"stop: {stopped}");
            Assert.IsFalse(stopped.Contains("targetLeftRunning", StringComparison.Ordinal), $"The exit request the worker sent should have ended the target: {stopped}");
            // The worker sent it as finding 117 measured: on Windows by way of the target's console, and back on drhook-mcp's
            // console after. A step that went otherwise is reported as an anomaly of RequestExit, forwarded here.
            using (JsonDocument drained = JsonDocument.Parse(supervisor.DrainAnomaliesAsJson()))
                foreach (JsonElement a in drained.RootElement.GetProperty("anomalies").EnumerateArray())
                    Assert.IsFalse(a.GetProperty("operation").GetString()!.StartsWith("RequestExit", StringComparison.Ordinal), $"The exit request did not go as measured: {a}");
            Assert.IsNull(supervisor.SessionWorkerPid, "No worker is in session once the session has ended.");
            Assert.IsTrue(Ended(worker, TimeSpan.FromSeconds(10)), $"The worker {worker} should end with its session.");
        }
        finally
        {
            if (pid != 0) { try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ } }
        }
    }

    [TestMethod]
    public async Task ATargetThatEndsBeforeItsBreakpoint_ItsConsoleReachesTheDrain_AndItsWorkerEnds()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        string report = Path.Combine(Path.GetTempPath(), $"drhook-worker-console-{Guid.NewGuid():N}.txt");
        using var supervisor = new Supervisor(WorkerDirectory, _journal);
        try
        {
            JsonObject args = Launch(targetDll, source, "SNAPSHOT_HERE");
            args["args"] = new JsonArray("exec", targetDll, "console-streams", report);
            string launch = (await supervisor.CallAsync("drhook_launch", args, CancellationToken.None)).Result!;
            StringAssert.Contains(launch, "\"stoppedReason\": \"processExited\"", $"launch: {launch}");
            Assert.IsNull(supervisor.SessionWorkerPid, "The session ended with its target: no worker is in session.");

            string console = supervisor.DrainConsoleAsJson();
            StringAssert.Contains(console, "CONSOLE_ISOLATION_STDOUT", $"console: {console}");
            StringAssert.Contains(console, "CONSOLE_ISOLATION_STDERR", $"console: {console}");
        }
        finally
        {
            try { File.Delete(report); } catch { /* best effort */ }
        }
    }

    [TestMethod]
    public async Task DrHookMcpEnding_WithASessionOpen_EndsTheSessionAsStopDoes_AndTheWorkerExits()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        var supervisor = new Supervisor(WorkerDirectory, _journal);
        int pid = 0;
        try
        {
            string launch = (await supervisor.CallAsync("drhook_launch", Launch(targetDll, source, "SNAPSHOT_HERE"), CancellationToken.None)).Result!;
            StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
            using (JsonDocument doc = JsonDocument.Parse(launch)) pid = doc.RootElement.GetProperty("pid").GetInt32();
            long? start = ProcessLifetime.StartOf(pid); // null on Windows
            int worker = supervisor.SessionWorkerPid!.Value;

            supervisor.Dispose(); // drhook-mcp's end: the worker's stdin closes

            Assert.IsTrue(Ended(worker, TimeSpan.FromSeconds(10)), $"The worker {worker} should exit once drhook-mcp has ended.");
            if (!OperatingSystem.IsWindows())
            {
                // As drhook_stop ends it: detached, then asked to exit; the target has no SIGTERM handler, so it ends.
                var waited = Stopwatch.StartNew();
                while (ProcessLifetime.HasEnded(pid, start!.Value) != true && waited.Elapsed < TimeSpan.FromSeconds(5)) Thread.Sleep(50); // time: asks again
                Assert.AreEqual(true, ProcessLifetime.HasEnded(pid, start.Value), $"The target {pid} should have ended with its session.");
            }
        }
        finally
        {
            supervisor.Dispose();
            if (pid != 0) { try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ } }
        }
    }

    [TestMethod]
    public async Task DrHookMcpEnding_DuringAContinueThatWaits_EndsTheWait_ThenTheSessionAsStopDoes()
    {
        // Finding 116: the worker's end ran after the request running, so a continue that waited held it until the
        // target stopped, ended, or the worker's 30 s EndBound passed. Meanwhile drhook-mcp's health request for the
        // continue, 5 s after it began, could not be sent to a worker whose stdin drhook-mcp had closed, so the worker
        // was suspected and discarded: killed, and its owned target with it. Now the continue's wait is cancelled at the
        // end: the continue answers so, nothing is discarded, and the session ends as drhook_stop ends it.
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        var supervisor = new Supervisor(WorkerDirectory, _journal);
        int pid = 0;
        try
        {
            string launch = (await supervisor.CallAsync("drhook_launch", Launch(targetDll, source, "SNAPSHOT_HERE"), CancellationToken.None)).Result!;
            StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
            using (JsonDocument doc = JsonDocument.Parse(launch)) pid = doc.RootElement.GetProperty("pid").GetInt32();
            long? start = ProcessLifetime.StartOf(pid); // null on Windows
            int worker = supervisor.SessionWorkerPid!.Value;

            // No breakpoint left, so the continue waits for a stop that does not come.
            await supervisor.CallAsync("drhook_break_clear", new JsonObject(), CancellationToken.None);
            Task<WorkerAnswer> continuing = supervisor.CallAsync("drhook_continue", new JsonObject { ["hypothesis"] = "no stop comes", ["waitForBreakpoint"] = true }, CancellationToken.None);
            Assert.IsTrue(SpinWait.SpinUntil(() => supervisor.SessionLastState?.StartsWith("running", StringComparison.Ordinal) == true, TimeSpan.FromSeconds(120)), "The worker says that the target runs.");
            Assert.IsFalse(continuing.IsCompleted, "The continue should still wait: no breakpoint is left.");

            var clock = Stopwatch.StartNew();
            supervisor.Dispose(); // drhook-mcp's end: the worker's stdin closes

            Assert.IsTrue(Ended(worker, TimeSpan.FromSeconds(10)), $"The worker {worker} should exit once drhook-mcp has ended.");
            TestContext.WriteLine($"the worker exited {clock.ElapsedMilliseconds} ms after drhook-mcp's end");
            string continued = (await continuing.WaitAsync(TimeSpan.FromSeconds(30))).Result!;
            StringAssert.Contains(continued, "The wait for a stop was cancelled", $"continue: {continued}");
            Assert.IsFalse(File.Exists(_journal), $"Nothing is discarded or killed, so nothing is journaled: {(File.Exists(_journal) ? File.ReadAllText(_journal) : "")}");
            string anomalies = supervisor.DrainAnomaliesAsJson();
            Assert.IsFalse(anomalies.Contains("\"WorkerSuspected\"", StringComparison.Ordinal), $"anomalies: {anomalies}");
            if (!OperatingSystem.IsWindows())
            {
                // As drhook_stop ends it: detached, then asked to exit; the target has no SIGTERM handler, so it ends.
                var waited = Stopwatch.StartNew();
                while (ProcessLifetime.HasEnded(pid, start!.Value) != true && waited.Elapsed < TimeSpan.FromSeconds(5)) Thread.Sleep(50); // time: asks again
                Assert.AreEqual(true, ProcessLifetime.HasEnded(pid, start.Value), $"The target {pid} should have ended with its session.");
            }
        }
        finally
        {
            supervisor.Dispose();
            if (pid != 0) { try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ } }
        }
    }

    [TestMethod]
    public async Task ATargetStopLeftRunning_IsHeldByItsWorker_AndKillEndsItThroughThatWorker()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        string report = Path.Combine(Path.GetTempPath(), $"drhook-worker-left-running-{Guid.NewGuid():N}.txt");
        using var supervisor = new Supervisor(WorkerDirectory, _journal);
        int pid = 0;
        try
        {
            JsonObject args = Launch(targetDll, source, "SNAPSHOT_HERE");
            // A target whose handler for its exit request (SIGTERM, on Windows CTRL+BREAK) cancels it.
            args["args"] = new JsonArray("exec", targetDll, "ignore-exit-request", report);
            string launch = (await supervisor.CallAsync("drhook_launch", args, CancellationToken.None)).Result!;
            StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
            using (JsonDocument doc = JsonDocument.Parse(launch)) pid = doc.RootElement.GetProperty("pid").GetInt32();
            long? start = ProcessLifetime.StartOf(pid);
            int worker = supervisor.SessionWorkerPid!.Value;

            string stopped = (await supervisor.CallAsync("drhook_stop", new JsonObject { ["hypothesis"] = "it refuses to exit" }, CancellationToken.None)).Result!;
            StringAssert.Contains(stopped, "\"targetLeftRunning\": true", $"stop: {stopped}");
            // The worker's request reached the target after the detach, and the target refused it.
            Assert.IsTrue(File.Exists(report), "The target's handler for its exit request wrote nothing: the worker's request never reached it.");
            Assert.AreEqual("attached=False", File.ReadAllText(report).Trim(), "The exit request reached the target while the debugger was attached.");
            Assert.IsNull(supervisor.SessionWorkerPid, "The session has ended.");
            Assert.IsFalse(Ended(worker, TimeSpan.FromMilliseconds(500)), "The worker holds the target left running, so it stays.");

            string killed = (await supervisor.CallAsync("drhook_kill", new JsonObject { ["hypothesis"] = "it refused to exit; end it" }, CancellationToken.None)).Result!;
            using (JsonDocument doc = JsonDocument.Parse(killed))
            {
                Assert.AreEqual("killed", doc.RootElement.GetProperty("status").GetString(), $"kill: {killed}");
                Assert.AreEqual(pid, doc.RootElement.GetProperty("pid").GetInt32(), $"kill: {killed}");
                Assert.AreEqual("detached", doc.RootElement.GetProperty("killedWhile").GetString(), $"kill: {killed}");
            }
            if (start is long started) Assert.AreEqual(true, ProcessLifetime.HasEnded(pid, started), $"The target {pid} should have ended.");
            Assert.IsTrue(Ended(worker, TimeSpan.FromSeconds(10)), $"The worker {worker} should end once its target has.");

            // The kill was journaled before it was sent (ADR-016 6.9): who, why, and the target's identity, nothing more.
            string[] journal = File.ReadAllLines(_journal);
            JsonNode kill = JsonNode.Parse(Assert.ContainsSingle(journal))!;
            Assert.AreEqual("drhook_kill", (string?)kill["entry"], $"journal: {journal[0]}");
            Assert.AreEqual(worker, (int)kill["workerPid"]!, $"journal: {journal[0]}");
            Assert.AreEqual("it refused to exit; end it", (string?)kill["reason"], $"journal: {journal[0]}");
            Assert.AreEqual(pid, (int)kill["target"]!["pid"]!, $"journal: {journal[0]}");
            Assert.IsTrue((bool)kill["target"]!["owned"]!, $"journal: {journal[0]}");
            StringAssert.Contains((string?)kill["target"]!["program"], "dotnet", $"journal: {journal[0]}");
            Assert.IsFalse(journal[0].Contains(targetDll, StringComparison.Ordinal), $"The journal holds no arguments: {journal[0]}");

            string again = (await supervisor.CallAsync("drhook_kill", new JsonObject { ["hypothesis"] = "nothing is left" }, CancellationToken.None)).Result!;
            StringAssert.Contains(again, "no target that drhook_stop left running", $"second kill: {again}");
        }
        finally
        {
            if (pid != 0) { try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ } }
            try { File.Delete(report); } catch { /* best effort */ }
        }
    }

    [TestMethod]
    public async Task AWorkerThatStopsAnswering_IsDiscarded_ItsOwnedTargetIsEnded_AndAFreshSessionWorks()
    {
        // SIGSTOP stands in for a hung worker: it answers nothing, health requests included (ADR-016 6.8). Windows has
        // no such stop for a process.
        if (OperatingSystem.IsWindows()) Assert.Inconclusive("SIGSTOP stands in for a hung worker; Windows has none.");
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        using var supervisor = new Supervisor(WorkerDirectory, _journal);
        int pid = 0, worker = 0, fresh = 0;
        try
        {
            string launch = (await supervisor.CallAsync("drhook_launch", Launch(targetDll, source, "SNAPSHOT_HERE"), CancellationToken.None)).Result!;
            StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
            using (JsonDocument doc = JsonDocument.Parse(launch)) pid = doc.RootElement.GetProperty("pid").GetInt32();
            long start = ProcessLifetime.StartOf(pid)!.Value;
            worker = supervisor.SessionWorkerPid!.Value;
            supervisor.DrainAnomaliesAsJson(); // only what the discard raises, below
            string workersFiles = $"*-{worker}-{ProcessLifetime.DisambiguationKeyOf(worker)}*";
            Assert.AreEqual(3, Directory.GetFiles(Path.GetTempPath(), workersFiles).Length, "While it runs the worker has its socket and the debugger's two pipes.");

            // No breakpoint left, so the continue waits for a stop that does not come; meanwhile the worker is stopped,
            // once it has reported the target running. It reports that when the target has run 250 ms without a stop
            // (EngineSteppingSession.RunningNotice), and the discard journals the last state it reported. A fixed second
            // was the wait before: in CI 49404565285 on macOS x64 the worker stopped then had last reported the launch's
            // stop. The bound is ten times the ~3 s a 350 ms slice took on that runner (CI 49307818300).
            await supervisor.CallAsync("drhook_break_clear", new JsonObject(), CancellationToken.None);
            var clock = Stopwatch.StartNew();
            Task<WorkerAnswer> continuing = supervisor.CallAsync("drhook_continue", new JsonObject { ["hypothesis"] = "no stop comes", ["waitForBreakpoint"] = true }, CancellationToken.None);
            while (supervisor.SessionLastState?.StartsWith("running", StringComparison.Ordinal) != true
                   && !continuing.IsCompleted && clock.Elapsed < TimeSpan.FromSeconds(30))
                await Task.Delay(50); // time: asks again
            Assert.IsFalse(continuing.IsCompleted, $"The continue should still wait: no breakpoint is left. It answered {(continuing.IsCompleted ? continuing.Result.Result : "")}");
            string? reported = supervisor.SessionLastState;
            StringAssert.StartsWith(reported, "running", $"The worker should report the target running within 30 s of the continue; it last reported {reported ?? "nothing"}.");
            long stoppedAt = clock.ElapsedMilliseconds;
            using (Process stop = Process.Start("kill", $"-STOP {worker}")) stop.WaitForExit();

            string discarded = (await continuing).Result!;
            TestContext.WriteLine($"discarded {clock.ElapsedMilliseconds} ms after the continue, the worker stopped at {stoppedAt} ms: {discarded}");
            using (JsonDocument doc = JsonDocument.Parse(discarded))
            {
                JsonElement root = doc.RootElement;
                Assert.AreEqual("workerDiscarded", root.GetProperty("status").GetString(), $"continue: {discarded}");
                StringAssert.Contains(root.GetProperty("reason").GetString(), "health request", $"continue: {discarded}");
                Assert.AreEqual("unknown", root.GetProperty("cause").GetString(), $"continue: {discarded}");
                Assert.AreEqual(pid, root.GetProperty("target").GetProperty("pid").GetInt32(), $"continue: {discarded}");
                Assert.AreEqual("ended", root.GetProperty("target").GetProperty("state").GetString(), $"continue: {discarded}");
                Assert.IsTrue(root.GetProperty("target").GetProperty("endedByDrHook").GetBoolean(), $"continue: {discarded}");
            }
            Assert.IsTrue(Ended(worker, TimeSpan.FromSeconds(5)), $"The discarded worker {worker} should have been killed.");
            Assert.AreEqual(0, Directory.GetFiles(Path.GetTempPath(), workersFiles).Length, "None of the worker's own files is left (finding 147).");
            Assert.AreEqual(true, ProcessLifetime.HasEnded(pid, start), $"The owned target {pid} should have been ended.");

            // Journaled before each act (ADR-016 6.9): the discard, then the kill of its owned target.
            string[] journal = File.ReadAllLines(_journal);
            Assert.AreEqual(2, journal.Length, $"journal: {string.Join("\n", journal)}");
            JsonNode discard = JsonNode.Parse(journal[0])!, killAfter = JsonNode.Parse(journal[1])!;
            Assert.AreEqual("discard", (string?)discard["entry"], journal[0]);
            Assert.AreEqual(worker, (int)discard["workerPid"]!, journal[0]);
            Assert.AreEqual("drhook_continue", (string?)discard["tool"], journal[0]);
            Assert.AreEqual(pid, (int)discard["target"]!["pid"]!, journal[0]);
            Assert.AreEqual(start, (long)discard["target"]!["start"]!, journal[0]);
            StringAssert.StartsWith((string?)discard["target"]!["lastKnown"], "running", journal[0]);
            Assert.AreEqual("kill after discard", (string?)killAfter["entry"], journal[1]);
            Assert.AreEqual(pid, (int)killAfter["pid"]!, journal[1]);
            Assert.IsNull(supervisor.SessionWorkerPid, "No worker is in session after the discard.");
            string anomalies = supervisor.DrainAnomaliesAsJson();
            StringAssert.Contains(anomalies, "\"WorkerSuspected\"", $"anomalies: {anomalies}");
            StringAssert.Contains(anomalies, "\"WorkerDiscarded\"", $"anomalies: {anomalies}");
            StringAssert.Contains(anomalies, "\"journal\"", $"The discard's anomaly carries its journal entry: {anomalies}");

            // A fresh worker's session works.
            string again = (await supervisor.CallAsync("drhook_launch", Launch(targetDll, source, "SNAPSHOT_HERE"), CancellationToken.None)).Result!;
            using (JsonDocument doc = JsonDocument.Parse(again))
            {
                Assert.AreEqual("breakpoint", doc.RootElement.GetProperty("stoppedReason").GetString(), $"launch after the discard: {again}");
                fresh = doc.RootElement.GetProperty("pid").GetInt32();
            }
            Assert.AreNotEqual(worker, supervisor.SessionWorkerPid, "The session after a discard runs in a fresh worker.");
            await supervisor.CallAsync("drhook_kill", new JsonObject { ["hypothesis"] = "end the fresh session" }, CancellationToken.None);
        }
        finally
        {
            if (worker != 0) { try { Process.GetProcessById(worker).Kill(); } catch { /* already gone */ } }
            foreach (int p in new[] { pid, fresh })
                if (p != 0) { try { Process.GetProcessById(p).Kill(entireProcessTree: true); } catch { /* already gone */ } }
        }
    }

    // drhook_launch's arguments as drhook-mcp's tool passes them: dotnet exec the target, with a breakpoint at the line
    // that carries the marker.
    // DrHook audit 2026-12-15, item 1: after a continue that did not wait, nobody waited for the target's next stop, and
    // the stops the session resumes by itself were resumed only inside a wait. A logpoint's first hit held the target
    // while the reply and the views said it ran: through drhook-mcp, no record in 2 s at the target's 50 ms beat. The
    // worker now watches such a target between requests, on the thread that runs them.
    [TestMethod]
    public async Task ALogpoint_LogsItsHits_WhileTheTargetRunsAfterAContinueThatDoesNotWait()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int snapshot = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        using var supervisor = new Supervisor(WorkerDirectory, _journal);
        try
        {
            string launch = (await supervisor.CallAsync("drhook_launch", Launch(targetDll, source, "SPAN_HERE"), CancellationToken.None)).Result!;
            StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
            await supervisor.CallAsync("drhook_break_clear", new JsonObject(), CancellationToken.None);
            string logpoint = (await supervisor.CallAsync("drhook_break_source", new JsonObject
            {
                ["sourceFile"] = source, ["line"] = snapshot, ["logMessage"] = "beat n={n}", ["suspend"] = "none",
            }, CancellationToken.None)).Result!;
            StringAssert.Contains(logpoint, "\"status\": \"added\"", $"logpoint: {logpoint}");

            string running = (await supervisor.CallAsync("drhook_continue",
                new JsonObject { ["hypothesis"] = "runs and logs", ["waitForBreakpoint"] = false }, CancellationToken.None)).Result!;
            StringAssert.Contains(running, "\"status\": \"running\"", $"continue: {running}");
            // A target held at the logpoint's first hit logs nothing. One that runs logs at its beat, every 50 ms and a
            // little more: on omega about 35 records in 2 s, on a CI runner (macOS arm64, CI 49562748912) 9. So the test
            // waits for 5 records, up to 10 s, rather than counting a fixed time.
            int count = 0;
            var waited = Stopwatch.StartNew();
            while (count < 5 && waited.Elapsed < TimeSpan.FromSeconds(10))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250)); // time: asks again
                using JsonDocument logs = JsonDocument.Parse(supervisor.DrainLogAsJson());
                count += logs.RootElement.GetProperty("count").GetInt32();
            }
            Assert.IsTrue(count >= 5, $"The logpoint should log while the target runs: {count} records in {waited.Elapsed.TotalSeconds:F1} s.");

            string paused = (await supervisor.CallAsync("drhook_pause", new JsonObject { ["hypothesis"] = "it halts" }, CancellationToken.None)).Result!;
            StringAssert.Contains(paused, "\"stoppedReason\": \"pause\"", $"pause: {paused}");
        }
        finally
        {
            await supervisor.CallAsync("drhook_stop", new JsonObject { ["hypothesis"] = "the session ends" }, CancellationToken.None);
        }
    }

    // Audit items 1 and 2: a breakpoint's stop that comes while the target runs after a continue that did not wait is
    // held, and the next continue reports it, resuming nothing. Until 2026-12-15 that continue resumed the target again,
    // and the Continue released the breakpoint's stop as soon as it came: the reply described a stop the target had
    // already left. And a pause asked at a stop is refused: it would queue, and halt the target at its next resume.
    [TestMethod]
    public async Task AStopThatComesWhileNoRequestWaits_IsHeld_AndTheNextContinueReportsIt()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        using var supervisor = new Supervisor(WorkerDirectory, _journal);
        try
        {
            string launch = (await supervisor.CallAsync("drhook_launch", Launch(targetDll, source, "SNAPSHOT_HERE"), CancellationToken.None)).Result!;
            StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");

            string pausedAtAStop = (await supervisor.CallAsync("drhook_pause", new JsonObject { ["hypothesis"] = "refused" }, CancellationToken.None)).Result!;
            StringAssert.Contains(pausedAtAStop, "not running", $"A pause at a stop is refused: {pausedAtAStop}");

            string running = (await supervisor.CallAsync("drhook_continue",
                new JsonObject { ["hypothesis"] = "runs to the next beat", ["waitForBreakpoint"] = false }, CancellationToken.None)).Result!;
            StringAssert.Contains(running, "\"status\": \"running\"", $"continue: {running}");
            Assert.IsTrue(SpinWait.SpinUntil(() => supervisor.SessionLastState?.StartsWith("stopped", StringComparison.Ordinal) == true, TimeSpan.FromSeconds(120)), "The worker says that the target has stopped again: the next beat hits the breakpoint.");

            string continued = (await supervisor.CallAsync("drhook_continue",
                new JsonObject { ["hypothesis"] = "reports the held stop", ["waitForBreakpoint"] = true }, CancellationToken.None)).Result!;
            StringAssert.Contains(continued, "\"stoppedReason\": \"breakpoint\"", $"continue: {continued}");
            StringAssert.Contains(continued, "came while the target ran", $"The continue reports the stop it found held: {continued}");

            // The target is at the second beat's hit, n = 2, and has not run past it.
            string locals = (await supervisor.CallAsync("drhook_locals", new JsonObject { ["hypothesis"] = "n is 2", ["depth"] = 0 }, CancellationToken.None)).Result!;
            using JsonDocument doc = JsonDocument.Parse(locals);
            int n = -1;
            foreach (JsonElement v in doc.RootElement.GetProperty("variables").EnumerateArray())
                if (v.GetProperty("name").GetString() == "n") n = v.GetProperty("value").GetInt32();
            Assert.AreEqual(2, n, $"The held stop is the second beat's: {locals}");
        }
        finally
        {
            await supervisor.CallAsync("drhook_stop", new JsonObject { ["hypothesis"] = "the session ends" }, CancellationToken.None);
        }
    }

    private static JsonObject Launch(string targetDll, string source, string marker)
    {
        Assert.IsTrue(File.Exists(targetDll), $"Snapshot target DLL not found at {targetDll} — build dependency missing?");
        int line = Array.FindIndex(File.ReadAllLines(source), l => l.Contains(marker, StringComparison.Ordinal)) + 1;
        Assert.IsTrue(line > 0, $"'{marker}' marker not found in {source}.");
        string runtimeDir = Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory());
        string dotnet = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(runtimeDir)))!,
            OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        return new JsonObject
        {
            ["program"] = dotnet,
            ["args"] = new JsonArray("exec", targetDll),
            ["cwd"] = null,
            ["sourceFile"] = source,
            ["line"] = line,
            ["hypothesis"] = "stops in Worker.Compute",
            ["env"] = null,
        };
    }

    // Whether the process with this PID has ended within the bound. The worker is drhook-mcp's child here as well, the
    // test's: Process reads its end.
    private static bool Ended(int pid, TimeSpan bound)
    {
        try
        {
            using Process p = Process.GetProcessById(pid);
            return p.WaitForExit(bound);
        }
        catch (ArgumentException) { return true; }
    }
}
