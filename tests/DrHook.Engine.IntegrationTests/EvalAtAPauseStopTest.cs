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
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Worker;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class EvalAtAPauseStopTest
{
    [TestMethod]
    public void AnEvalAtAPauseStop_IsSetupFailed()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        Assert.IsTrue(File.Exists(targetDll), $"Snapshot target DLL not found at {targetDll} — build dependency missing?");

        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", targetDll },
            workingDirectory: null, sink: new BoundedAnomalySink(64), entryModule: "DrHookSnapshotTarget");
        try
        {
            StopInfo? hold = session.WaitForStop(TimeSpan.FromSeconds(20));
            Assert.AreEqual(StopReason.EntryModuleLoaded, hold?.Reason, "The first stop is the hold at the target's module load.");
            session.Resume();
            Thread.Sleep(200);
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

        using var session = new EngineSteppingSession(new CompositeEventSink());
        int pid = 0;
        try
        {
            string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), new[] { "exec", targetDll }, cwd: null,
                source, marker, hypothesis: "stops in Worker.Compute", env: null, CancellationToken.None);
            StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
            using (JsonDocument doc = JsonDocument.Parse(launch))
                pid = doc.RootElement.GetProperty("pid").GetInt32();
            await session.ClearBreakpointsAsync(category: null, CancellationToken.None);
            await session.ContinueAsync("runs", waitForBreakpoint: false, CancellationToken.None);
            Thread.Sleep(200);
            string paused = await session.PauseAsync("halts", CancellationToken.None);
            StringAssert.Contains(paused, "\"stoppedReason\": \"pause\"", $"pause: {paused}");

            (byte[]? png, string caption) = session.CaptureVisual("refused", 100, 100,
                "Avalonia.Base", "Avalonia.Application", "get_Current", "ApplicationLifetime/MainWindow",
                "Avalonia.Base", "Avalonia.PixelSize", "Avalonia.Media.Imaging.RenderTargetBitmap", "Render", "Save");

            Assert.IsNull(png, $"caption: {caption}");
            StringAssert.Contains(caption, "Pause stop names no thread", $"The refusal says why: {caption}");
        }
        finally
        {
            try { session.Dispose(); } catch { /* idempotent */ }
            if (pid != 0) { try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ } }
        }
    }
}
