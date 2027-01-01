// Layer 1 — INTEGRATION TEST: every reply with metrics tells of the target's collections since the reply before it.
//
// ADR-019: a session of the target's GC events runs beside every debug session. The launch opens it while dbgshim holds the
// target's runtime, so it sees the target's first collection (probe 131); an attach opens it before the debugger attaches
// (probe 132). At a stop the events from before it are still on their way for up to about 100 ms, and the reply waits for
// them (probe 133): a collection just before a stop is in that stop's reply, not in the next one. No collection is
// reported as zeros, and a monitor that does not run is said.

using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Mcp;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class GcMonitorTest
{
    [TestMethod]
    public async Task EachReply_TellsOfTheCollectionsSinceTheOneBefore_FromTheTargetsFirstToItsLast()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        Assert.IsTrue(File.Exists(targetDll), $"Snapshot target DLL not found at {targetDll} — build dependency missing?");
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// COLLECTED_HERE", StringComparison.Ordinal)) + 1;
        Assert.IsTrue(marker > 0, $"'COLLECTED_HERE' marker not found in {source}.");

        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), Path.Combine(Path.GetTempPath(), $"drhook-test-{Guid.NewGuid():N}.ndjson"));
        var tools = new DrHookTools(supervisor);
        int pid = 0;
        try
        {
            string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", targetDll, "collect" }, source, marker, "stops after three collections");
            using (JsonDocument doc = JsonDocument.Parse(launch))
            {
                Assert.AreEqual("breakpoint", doc.RootElement.GetProperty("stoppedReason").GetString(), $"launch: {launch}");
                pid = doc.RootElement.GetProperty("pid").GetInt32();
                StringAssert.StartsWith(doc.RootElement.GetProperty("monitor").GetString(), "running: ", $"launch: {launch}");
                JsonElement gc = doc.RootElement.GetProperty("metrics").GetProperty("gc");
                Assert.AreEqual(3, gc.GetProperty("gen0").GetInt32(), $"Every collection counts as one of generation 0, the target's first included: {launch}");
                Assert.AreEqual(2, gc.GetProperty("gen1").GetInt32(), $"launch: {launch}");
                Assert.AreEqual(1, gc.GetProperty("gen2").GetInt32(), $"The last one came just before the stop: {launch}");
                Assert.IsTrue(gc.GetProperty("pauseMs").GetDouble() >= gc.GetProperty("longestPauseMs").GetDouble(), $"launch: {launch}");
                Assert.IsTrue(gc.GetProperty("longestPauseMs").GetDouble() > 0, $"launch: {launch}");
                Assert.IsTrue(gc.GetProperty("heapMB").GetDouble() > 0, $"launch: {launch}");
            }

            string stepped = await tools.StepOver("no collection on this line");
            using (JsonDocument doc = JsonDocument.Parse(stepped))
            {
                JsonElement gc = doc.RootElement.GetProperty("metrics").GetProperty("gc");
                Assert.AreEqual(0, gc.GetProperty("gen0").GetInt32(), $"None since the launch's reply, and it is said as a zero: {stepped}");
                Assert.AreEqual(0.0, gc.GetProperty("pauseMs").GetDouble(), $"stepped: {stepped}");
                Assert.IsFalse(gc.TryGetProperty("waitedOnDebugger", out _), $"stepped: {stepped}");
            }

            string ended = await tools.Continue("one more collection, and the end");
            using (JsonDocument doc = JsonDocument.Parse(ended))
            {
                Assert.AreEqual("processExited", doc.RootElement.GetProperty("stoppedReason").GetString(), $"ended: {ended}");
                Assert.AreEqual(1, doc.RootElement.GetProperty("metrics").GetProperty("gc").GetProperty("gen0").GetInt32(),
                    $"The end's reply has the collection between the last stop and the end: {ended}");
                Assert.IsFalse(doc.RootElement.GetProperty("metrics").GetProperty("gc").TryGetProperty("incomplete", out _),
                    $"A target that ends by itself sends all its events: {ended}");
            }
        }
        finally
        {
            supervisor.Dispose();
            if (pid != 0) { try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ } }
        }
    }

    [TestMethod]
    public async Task ACollectionThatRunsInTheBackgroundAtAStop_IsCounted_AndSaidToBeRunning()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        string[] lines = File.ReadAllLines(source);
        int running = Array.FindIndex(lines, l => l.Contains("// BACKGROUND_RUNNING_HERE", StringComparison.Ordinal)) + 1;
        int over = Array.FindIndex(lines, l => l.Contains("// BACKGROUND_ENDED_HERE", StringComparison.Ordinal)) + 1;
        Assert.IsTrue(running > 0 && over > 0, $"The markers were not found in {source}.");

        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), Path.Combine(Path.GetTempPath(), $"drhook-test-{Guid.NewGuid():N}.ndjson"));
        var tools = new DrHookTools(supervisor);
        int pid = 0;
        try
        {
            string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", targetDll, "collect-in-background" }, source, running, "a background collection has just begun");
            StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
            using (JsonDocument doc = JsonDocument.Parse(launch))
            {
                pid = doc.RootElement.GetProperty("pid").GetInt32();
                JsonElement gc = doc.RootElement.GetProperty("metrics").GetProperty("gc");
                Assert.IsTrue(gc.GetProperty("gen2").GetInt32() >= 2, $"The blocking collection and the background one: {launch}");
                Assert.IsTrue(gc.TryGetProperty("backgroundRunning", out _), $"Its thread is held at the stop, so it has not ended: {launch}");
            }

            await tools.BreakSource(source, over);
            string ended = await tools.Continue("the background collection has ended");
            StringAssert.Contains(ended, "\"stoppedReason\": \"breakpoint\"", $"ended: {ended}");
            using (JsonDocument doc = JsonDocument.Parse(ended))
            {
                JsonElement gc = doc.RootElement.GetProperty("metrics").GetProperty("gc");
                Assert.IsFalse(gc.TryGetProperty("backgroundRunning", out _), $"ended: {ended}");
                Assert.IsTrue(gc.GetProperty("heapMB").GetDouble() > 0, $"ended: {ended}");
            }
        }
        finally
        {
            supervisor.Dispose();
            if (pid != 0) { try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ } }
        }
    }

    [TestMethod]
    public async Task ACollectionThatWaitedOnTheDebugger_IsToldApart()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// THREADS_FROM_HERE", StringComparison.Ordinal)) + 1;
        Assert.IsTrue(marker > 0, $"'THREADS_FROM_HERE' marker not found in {source}.");

        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), Path.Combine(Path.GetTempPath(), $"drhook-test-{Guid.NewGuid():N}.ndjson"));
        var tools = new DrHookTools(supervisor);
        int pid = 0;
        try
        {
            string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", targetDll, "collect-beside-new-threads" }, source, marker, "stops before any thread is started");
            StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
            using (JsonDocument doc = JsonDocument.Parse(launch))
                pid = doc.RootElement.GetProperty("pid").GetInt32();
            await tools.BreakClear();

            string ended = await tools.Continue("20 collections, each beside a thread that starts");

            using (JsonDocument doc = JsonDocument.Parse(ended))
            {
                JsonElement gc = doc.RootElement.GetProperty("metrics").GetProperty("gc");
                Assert.AreEqual(20, gc.GetProperty("gen0").GetInt32(), $"ended: {ended}");
                // The wait is .NET 10's (finding 129). On .NET 11.0.1 probe 129 met none in 35 runs under a debugger.
                if (!gc.TryGetProperty("waitedOnDebugger", out _) && !launch.Contains("\"lockedRuntime\": \".NET 10\"", StringComparison.Ordinal))
                    Assert.Inconclusive("The target's runtime let no collection wait on the debugger, so there is none to tell apart.");
                JsonElement waited = gc.GetProperty("waitedOnDebugger");
                int collections = waited.GetProperty("collections").GetInt32();
                Assert.IsTrue(collections is > 0 and <= 20, $"The suspensions that the runtime began again: {ended}");
                Assert.IsTrue(waited.GetProperty("restarts").GetInt64() >= collections, $"ended: {ended}");
            }
        }
        finally
        {
            supervisor.Dispose();
            if (pid != 0) { try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ } }
        }
    }

    [TestMethod]
    public async Task ATargetWhoseRuntimeHasNoDiagnosticsServer_IsDebuggedWithoutTheMonitor_AndTheRepliesSaySo()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// COLLECTED_HERE", StringComparison.Ordinal)) + 1;

        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), Path.Combine(Path.GetTempPath(), $"drhook-test-{Guid.NewGuid():N}.ndjson"));
        var tools = new DrHookTools(supervisor);
        int pid = 0;
        try
        {
            string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", targetDll, "collect" }, source, marker, "stops as with the monitor", env: ["DOTNET_EnableDiagnostics_IPC=0"]);

            using JsonDocument doc = JsonDocument.Parse(launch);
            Assert.AreEqual("breakpoint", doc.RootElement.GetProperty("stoppedReason").GetString(), $"The debug session does not need the monitor: {launch}");
            pid = doc.RootElement.GetProperty("pid").GetInt32();
            StringAssert.StartsWith(doc.RootElement.GetProperty("monitor").GetString(), "not running: ", $"launch: {launch}");
            JsonElement gc = doc.RootElement.GetProperty("metrics").GetProperty("gc");
            Assert.IsTrue(gc.TryGetProperty("notMeasured", out _), $"Not measured is not the same as none: {launch}");
            Assert.IsFalse(gc.TryGetProperty("gen0", out _), $"launch: {launch}");
            Assert.IsTrue(JsonDocument.Parse(tools.DrainAnomalies()).RootElement.GetProperty("anomalies").EnumerateArray().Any(a => a.GetProperty("kind").GetString() == "MonitorNotRunning"), "The missing monitor is an anomaly.");
        }
        finally
        {
            supervisor.Dispose();
            if (pid != 0) { try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ } }
        }
    }

    [TestMethod]
    public async Task ATargetThatIsKilled_CannotSendItsLastEvents_AndTheEndsReplySaysSo()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        Assert.IsTrue(marker > 0, $"'SNAPSHOT_HERE' marker not found in {source}.");

        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), Path.Combine(Path.GetTempPath(), $"drhook-test-{Guid.NewGuid():N}.ndjson"));
        var tools = new DrHookTools(supervisor);
        int pid = 0;
        try
        {
            string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", targetDll }, source, marker, "stops in a loop that does not end by itself");
            using (JsonDocument doc = JsonDocument.Parse(launch))
            {
                Assert.AreEqual("breakpoint", doc.RootElement.GetProperty("stoppedReason").GetString(), $"launch: {launch}");
                pid = doc.RootElement.GetProperty("pid").GetInt32();
                Assert.IsFalse(doc.RootElement.GetProperty("metrics").GetProperty("gc").TryGetProperty("incomplete", out _), $"Nothing is missing at a stop: {launch}");
            }
            await tools.BreakClear();
            Task<string> continuing = Task.Run(() => tools.Continue("runs until something outside ends it"));
            Assert.IsTrue(SpinWait.SpinUntil(() => supervisor.SessionLastState?.StartsWith("running", StringComparison.Ordinal) == true, TimeSpan.FromSeconds(120)), "The worker says that the target runs: the continue waits.");
            using (Process target = Process.GetProcessById(pid)) target.Kill();

            string ended = await continuing;
            using (JsonDocument doc = JsonDocument.Parse(ended))
            {
                Assert.AreEqual("processExited", doc.RootElement.GetProperty("stoppedReason").GetString(), $"ended: {ended}");
                string? incomplete = doc.RootElement.GetProperty("metrics").GetProperty("gc").GetProperty("incomplete").GetString();
                StringAssert.StartsWith(incomplete, "the target's last GC events did not come", $"ended: {ended}");
            }
        }
        finally
        {
            supervisor.Dispose();
            if (pid != 0) { try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ } }
        }
    }

    [TestMethod]
    public async Task AnAttach_HasTheMonitorToo()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;

        string report = Path.Combine(Path.GetTempPath(), $"drhook-runs-{Guid.NewGuid():N}.txt");

        // Not this host's child on Linux and macOS (finding 87): a shell starts it in the background, says its pid and ends.
        int pid;
        if (OperatingSystem.IsWindows())
        {
            var direct = new ProcessStartInfo(IntegrationTargetPaths.DotnetHost()) { UseShellExecute = false };
            foreach (string a in new[] { "exec", targetDll, "say-running", report }) direct.ArgumentList.Add(a);
            using Process started = Process.Start(direct)!;
            pid = started.Id;
        }
        else
        {
            var shell = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, RedirectStandardOutput = true };
            foreach (string a in new[] { "-c", "\"$0\" \"$@\" >/dev/null 2>&1 & echo $!", IntegrationTargetPaths.DotnetHost(), "exec", targetDll, "say-running", report }) shell.ArgumentList.Add(a);
            using Process started = Process.Start(shell)!;
            pid = int.Parse(started.StandardOutput.ReadLine()!, CultureInfo.InvariantCulture);
            started.WaitForExit();
        }
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), Path.Combine(Path.GetTempPath(), $"drhook-test-{Guid.NewGuid():N}.ndjson"));
        var tools = new DrHookTools(supervisor);
        try
        {
            Assert.IsTrue(SpinWait.SpinUntil(() => File.Exists(report), TimeSpan.FromSeconds(120)), "The target says that its loop runs.");

            string attached = await tools.Attach(pid, "stops in Worker.Compute", source, marker);

            using JsonDocument doc = JsonDocument.Parse(attached);
            Assert.AreEqual("attached", doc.RootElement.GetProperty("status").GetString(), $"attached: {attached}");
            StringAssert.StartsWith(doc.RootElement.GetProperty("monitor").GetString(), "running: ", $"attached: {attached}");
            Assert.IsTrue(doc.RootElement.GetProperty("metrics").GetProperty("gc").TryGetProperty("gen0", out _), $"attached: {attached}");
        }
        finally
        {
            supervisor.Dispose();
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
            try { File.Delete(report); } catch (IOException) { /* best effort */ }
        }
    }
}
