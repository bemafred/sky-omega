// Layer 1 — INTEGRATION TEST: a func-eval at a Pause stop is refused, not a NullReferenceException.
//
// DrHook audit 2026-12-15, item 21, seen in probe 128 (finding 128). A Pause stop names no thread: every thread is halted,
// and none stopped the process. An eval runs on a thread, and Eval.CreateEval read thread 0's vtable, a
// NullReferenceException out of TryEvalStaticCallInt and every other eval. EvalStatus.SetupFailed is documented as the
// answer when there is no stop thread; now every eval gives it there. drhook_capture_visual, which runs its render as
// evals, refuses a Pause stop up front and says why, as a step there is refused.

using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModelContextProtocol.Protocol;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Mcp;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class EvalAtAPauseStopTest
{
    [TestMethod]
    public void AnEvalAtAPauseStop_IsSetupFailed()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        Assert.IsTrue(File.Exists(targetDll), $"Snapshot target DLL not found at {targetDll} — build dependency missing?");

        string report = Path.Combine(Path.GetTempPath(), $"drhook-runs-{Guid.NewGuid():N}.txt");
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", targetDll, "say-running", report },
            workingDirectory: null, sink: new BoundedAnomalySink(64), entryModule: "DrHookSnapshotTarget");
        try
        {
            StopInfo? hold = session.WaitForStop(TimeSpan.FromSeconds(20));
            Assert.AreEqual(StopReason.EntryModuleLoaded, hold?.Reason, "The first stop is the hold at the target's module load.");
            session.Resume();
            Assert.IsTrue(SpinWait.SpinUntil(() => File.Exists(report), TimeSpan.FromSeconds(120)), "The target says that its loop runs.");
            session.Pause();
            StopInfo? paused = session.WaitForStop(TimeSpan.FromSeconds(20));
            Assert.AreEqual(StopReason.Pause, paused?.Reason, "The pause stops the running target.");

            EvalStatus status = session.TryEvalStaticCallInt("System.Private.CoreLib", "System.GC", "CollectionCount", 0,
                TimeSpan.FromSeconds(5), out _);

            Assert.AreEqual(EvalStatus.SetupFailed, status, "A Pause stop names no thread for an eval to run on.");
        }
        finally
        {
            session.Dispose();
            try { File.Delete(report); } catch (IOException) { /* best effort */ }
        }
    }

    [TestMethod]
    public async Task ACaptureAtAPauseStop_IsRefused_AndSaysWhy()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        Assert.IsTrue(File.Exists(targetDll), $"Snapshot target DLL not found at {targetDll} — build dependency missing?");
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        Assert.IsTrue(marker > 0, $"'SNAPSHOT_HERE' marker not found in {source}.");

        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), Path.Combine(Path.GetTempPath(), $"drhook-test-{Guid.NewGuid():N}.ndjson"));
        var tools = new DrHookTools(supervisor);
        int pid = 0;
        try
        {
            string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", targetDll }, source, marker, "stops in Worker.Compute");
            StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
            using (JsonDocument doc = JsonDocument.Parse(launch))
                pid = doc.RootElement.GetProperty("pid").GetInt32();
            await tools.BreakClear();
            await tools.Continue("runs", waitForBreakpoint: false);
            string paused = await tools.Pause("halts");
            StringAssert.Contains(paused, "\"stoppedReason\": \"pause\"", $"pause: {paused}");

            ContentBlock[] captured = (await tools.CaptureVisual("refused", 100, 100, appModule: "Avalonia.Base")).ToArray();

            Assert.IsFalse(captured.Any(c => c is ImageContentBlock), "Nothing is captured.");
            string caption = string.Join(" ", captured.OfType<TextContentBlock>().Select(c => c.Text));
            StringAssert.Contains(caption, "This stop names no thread", $"The refusal says why: {caption}");
        }
        finally
        {
            supervisor.Dispose();
            if (pid != 0) { try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ } }
        }
    }
}
