// Layer 1 — INTEGRATION TEST: the launch, step, continue, pause and locals responses carry the target's process metrics.
//
// DRHOOK.md promised the target's working set, private bytes and thread count, with their changes since the previous
// response, in every step, continue and pause response. From the switch from netcoredbg at 1.8.1 until 2026-12-15 the
// `metrics` field was a placeholder. Now the session reads them with the BCL's Process, which reads a stopped target as a
// running one (probe 128). At a stop the target's managed threads are held, so what this test reads itself just after a
// response is close to what the response read; the runtime's native threads may still start or end meanwhile. On macOS
// the BCL gives no private bytes, and the field is left out.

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
public sealed class ProcessMetricsTest
{
    [TestMethod]
    public async Task TheLaunchAndAStep_CarryTheTargetsMetrics_TheStepWithTheirChanges()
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
                JsonElement metrics = doc.RootElement.GetProperty("metrics");
                using Process target = Process.GetProcessById(pid);
                double workingSet = metrics.GetProperty("workingSetMB").GetDouble();
                Assert.IsTrue(Math.Abs(workingSet - target.WorkingSet64 / 1048576.0) < 2.0,
                    $"The working set is the target's: {target.WorkingSet64 / 1048576.0:F1} MB read here. {launch}");
                int threads = metrics.GetProperty("threadCount").GetInt32();
                Assert.IsTrue(Math.Abs(threads - target.Threads.Count) <= 2,
                    $"The thread count is the target's: {target.Threads.Count} read here. {launch}");
                Assert.AreEqual(!OperatingSystem.IsMacOS(), metrics.TryGetProperty("privateBytesMB", out JsonElement privateBytes),
                    $"Private bytes are given on Linux and Windows, not on macOS: {launch}");
                if (!OperatingSystem.IsMacOS())
                    Assert.IsTrue(privateBytes.GetDouble() > 0, $"launch: {launch}");
                Assert.IsFalse(metrics.TryGetProperty("deltaWorkingSetMB", out _), $"The session's first response has no previous one: {launch}");
            }

            string stepped = await session.StepOverAsync("the next line of Worker.Compute", CancellationToken.None);
            using (JsonDocument doc = JsonDocument.Parse(stepped))
            {
                JsonElement metrics = doc.RootElement.GetProperty("metrics");
                Assert.IsTrue(metrics.TryGetProperty("deltaWorkingSetMB", out _), $"The step gives the change since the launch: {stepped}");
                Assert.IsTrue(metrics.TryGetProperty("deltaThreadCount", out _), $"stepped: {stepped}");
                Assert.AreEqual(!OperatingSystem.IsMacOS(), metrics.TryGetProperty("deltaPrivateBytesMB", out _), $"stepped: {stepped}");
            }
        }
        finally
        {
            try { session.Dispose(); } catch { /* idempotent */ }
            if (pid != 0) { try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ } }
        }
    }
}
