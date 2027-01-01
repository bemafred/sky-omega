// A step that has not completed when the session goes on or ends (finding 137). ICorDebug refuses to detach while a step is
// outstanding, and one is whenever another stop came before the step's end: a breakpoint inside the call it steps over is
// enough. Until 2026-12-21 nothing cancelled it. The detach was refused, an attached target stayed halted for good, the
// debugger crashed in mscordbi when the target ended, and a continue stopped where the old step ended.

using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Mcp;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class UnfinishedStepTest
{
    [TestMethod]
    public void ASessionEndedAtABreakpointInsideASteppedOverCall_DetachesAndTheTargetAnswersItsExitRequest()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        string[] lines = File.ReadAllLines(source);
        int call = Array.FindIndex(lines, l => l.Contains("worker.Compute(beat, \"tick\");", StringComparison.Ordinal)) + 1;
        int inside = Array.FindIndex(lines, l => l.Contains("// SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        string report = Path.Combine(Path.GetTempPath(), $"drhook-unfinished-step-{Guid.NewGuid():N}.txt");
        var anomalies = new BoundedAnomalySink(256);
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(),
            new[] { IntegrationTargetPaths.SnapshotTargetDll(), "report-attached-on-exit-request", report },
            workingDirectory: null, sink: anomalies, entryModule: "DrHookSnapshotTarget");
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, call);
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at the call is hit.");
            session.SetBreakpointAtLine(source, inside);
            session.StepOver();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint inside the call comes before the step's end.");
        }
        finally { session.Dispose(); }

        Assert.AreEqual("", string.Join("; ", anomalies.Drain().Anomalies.Where(a => a.Kind != AnomalyKind.LaunchRepeated).Select(a => $"{a.Kind} {a.Operation}: {a.Observed}")), "The session ends with no anomaly.");
        Assert.IsNull(session.DetachRefused, "The detach is not refused.");
        Assert.IsNotNull(session.TargetExitWithin(TimeSpan.FromSeconds(10)), "The target ends on its exit request.");
        Assert.AreEqual("attached=False", File.ReadAllText(report).Trim(), "Its handler ran, after the debugger had detached.");
        File.Delete(report);
    }

    // ADR-021: a step that ends where the user has a breakpoint queues two stops, the breakpoint's and its own. Until 2026-12-25 the
    // step's own came at the next resume: the next step did not move, and a continue stopped at once at the same line.
    [TestMethod]
    public void AStepThatEndsOnABreakpoint_IsOneStop_AndTheNextStepMoves_AndAContinueRunsOn()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        string[] lines = File.ReadAllLines(source);
        int snapshot = Array.FindIndex(lines, l => l.Contains("// SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        int keepAlive = Array.FindIndex(lines, l => l.Contains("GC.KeepAlive(tags);", StringComparison.Ordinal)) + 1;
        int returnTotal = Array.FindIndex(lines, l => l.Contains("return Total;", StringComparison.Ordinal)) + 1;
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { IntegrationTargetPaths.SnapshotTargetDll() },
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookSnapshotTarget");
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            int first = session.SetBreakpointAtLine(source, snapshot);
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at SNAPSHOT_HERE is hit.");
            session.SetBreakpointAtLine(source, keepAlive);

            session.StepOver();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The step ends on the breakpoint, and the breakpoint is the stop.");
            Assert.AreEqual($"Worker.Compute @ Program.cs:{keepAlive}", session.GetStackFrames()[0], "The stop is at the breakpoint's line.");

            session.StepOver();
            Assert.AreEqual(StopReason.Step, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The next step completes.");
            Assert.AreEqual($"Worker.Compute @ Program.cs:{returnTotal}", session.GetStackFrames()[0], "The next step moves to the next line.");

            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The next beat stops at SNAPSHOT_HERE.");
            session.StepOver();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The step ends on the breakpoint again.");
            session.RemoveBreakpoint(first);
            int beat = session.GetArguments().Single(a => a.Name == "n").RawValue is { } n ? Convert.ToInt32(n, CultureInfo.InvariantCulture) : -1;
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The continue runs on to the breakpoint, and does not stop for the old step.");
            Assert.AreEqual(beat + 1, Convert.ToInt32(session.GetArguments().Single(a => a.Name == "n").RawValue, CultureInfo.InvariantCulture), "The breakpoint is hit in the next beat.");
        }
        finally { session.Dispose(); }
    }

    // A condition that calls code in the target runs the target, and the step's own stop, queued behind the breakpoint's, comes
    // while it does. When the condition is then false, the step has still ended here.
    [TestMethod]
    public void AStepThatEndsOnABreakpointWhoseConditionCallsCodeAndIsFalse_StillEndsThere()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        string[] lines = File.ReadAllLines(source);
        int snapshot = Array.FindIndex(lines, l => l.Contains("// SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        int keepAlive = Array.FindIndex(lines, l => l.Contains("GC.KeepAlive(tags);", StringComparison.Ordinal)) + 1;
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { IntegrationTargetPaths.SnapshotTargetDll() },
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookSnapshotTarget");
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, snapshot);
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at SNAPSHOT_HERE is hit.");
            session.SetBreakpointAtLine(source, keepAlive, session.Compile(new BreakpointPolicySpec(Condition: "label.Length == 7", Suspend: SuspendPolicy.All)));

            session.StepOver();

            StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(20));
            Assert.AreEqual(StopReason.Step, stop?.Reason, $"The condition is false, and the step ends. {stop?.Detail} {string.Join("; ", session.TakePassedOverStops())}");
            Assert.AreEqual($"Worker.Compute @ Program.cs:{keepAlive}", session.GetStackFrames()[0], "It ends at the next line.");
        }
        finally { session.Dispose(); }
    }

    // Through drhook-mcp's tools: the step's reply said "Step 1 complete" when a breakpoint had stopped it.
    [TestMethod]
    public async Task AStepThatABreakpointInterrupts_IsNotSaidToBeComplete_AndTheSessionEnds()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        string[] lines = File.ReadAllLines(source);
        int call = Array.FindIndex(lines, l => l.Contains("worker.Compute(beat, \"tick\");", StringComparison.Ordinal)) + 1;
        int inside = Array.FindIndex(lines, l => l.Contains("// SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), Path.Combine(Path.GetTempPath(), $"drhook-test-{Guid.NewGuid():N}.ndjson"));
        var tools = new DrHookTools(supervisor);
        int pid = 0;
        try
        {
            string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll() }, source, call, "stops at the call");
            using (JsonDocument doc = JsonDocument.Parse(launch))
            {
                Assert.AreEqual("breakpoint", doc.RootElement.GetProperty("stoppedReason").GetString(), $"launch: {launch}");
                pid = doc.RootElement.GetProperty("pid").GetInt32();
            }
            await tools.BreakSource(source, inside);

            string step = await tools.StepOver();

            using (JsonDocument doc = JsonDocument.Parse(step))
            {
                Assert.AreEqual("breakpoint", doc.RootElement.GetProperty("stoppedReason").GetString(), $"The breakpoint inside the call comes first: {step}");
                Assert.AreEqual("Step 1 (stepOver) did not complete: a breakpoint stop came first. The next continue or step gives up the unfinished one. Describe what you observe.",
                    doc.RootElement.GetProperty("prompt").GetString(), "The reply says the step did not complete.");
            }
            string stop = await tools.Stop("ends");
            using (JsonDocument doc = JsonDocument.Parse(stop))
                Assert.AreEqual("stopped", doc.RootElement.GetProperty("status").GetString(), $"The session ends, and the detach is not refused: {stop}");
        }
        finally
        {
            if (pid != 0) { try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ } }
        }
    }

    [TestMethod]
    public void AnAttachedTarget_LeftAtABreakpointInsideASteppedOverCall_RunsOn()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        string[] lines = File.ReadAllLines(source);
        int call = Array.FindIndex(lines, l => l.Contains("worker.Compute(beat, \"tick\");", StringComparison.Ordinal)) + 1;
        int inside = Array.FindIndex(lines, l => l.Contains("// SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;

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
        try
        {
            Assert.IsTrue(SpinWait.SpinUntil(() => File.Exists(report), TimeSpan.FromSeconds(120)), "The target says that its loop runs.");
            var anomalies = new BoundedAnomalySink(256);
            DebugSession session = DebugSession.Attach(pid, anomalies);
            try
            {
                session.Pause();
                Assert.AreEqual(StopReason.Pause, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The target is paused.");
                session.SetBreakpointAtLine(source, call);
                session.Resume();
                Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at the call is hit.");
                session.SetBreakpointAtLine(source, inside);
                session.StepOver();
                Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint inside the call comes before the step's end.");
            }
            finally { session.Dispose(); }

            Assert.IsNull(session.DetachRefused, "The detach is not refused.");
            // A halted target never reaches its loop's next line; a second session's breakpoint there shows that this one does.
            DebugSession again = DebugSession.Attach(pid, anomalies);
            try
            {
                again.Pause();
                Assert.AreEqual(StopReason.Pause, again.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The target can be attached to again.");
                again.SetBreakpointAtLine(source, call);
                again.Resume();
                Assert.AreEqual(StopReason.Breakpoint, again.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The target runs its loop.");
            }
            finally { again.Dispose(); }
            Assert.AreEqual("", string.Join("; ", anomalies.Drain().Anomalies.Where(a => a.Kind != AnomalyKind.TargetIsHostChild).Select(a => $"{a.Kind} {a.Operation}: {a.Observed}")), "Both sessions end with no anomaly.");
        }
        finally
        {
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
            try { File.Delete(report); } catch (IOException) { /* best effort */ }
        }
    }

    [TestMethod]
    public void AContinue_FromABreakpointInsideASteppedOverCall_DoesNotStopWhereTheStepWouldHaveEnded()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        string[] lines = File.ReadAllLines(source);
        int call = Array.FindIndex(lines, l => l.Contains("worker.Compute(beat, \"tick\");", StringComparison.Ordinal)) + 1;
        int inside = Array.FindIndex(lines, l => l.Contains("// SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        int sleep = Array.FindIndex(lines, l => l.Contains("Thread.Sleep(50);", StringComparison.Ordinal)) + 1;
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { IntegrationTargetPaths.SnapshotTargetDll() },
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookSnapshotTarget");
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, call);
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at the call is hit.");
            session.SetBreakpointAtLine(source, inside);
            session.SetBreakpointAtLine(source, sleep);
            session.StepOver();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint inside the call comes before the step's end.");

            session.Resume();

            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The continue runs to the next breakpoint.");
            Assert.AreEqual($"Program.<Main>$ @ Program.cs:{sleep}", session.GetStackFrames()[0], "It is the one at the Sleep, past the step's end.");
        }
        finally { session.Dispose(); }
    }

    [TestMethod]
    public void ASessionEndedWhileAStepStillRuns_Detaches()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int call = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// NEVER_RETURNS_HERE", StringComparison.Ordinal)) + 1;
        string report = Path.Combine(Path.GetTempPath(), $"drhook-inside-{Guid.NewGuid():N}.txt");
        var anomalies = new BoundedAnomalySink(256);
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { IntegrationTargetPaths.SnapshotTargetDll(), "step-that-waits", report },
            workingDirectory: null, sink: anomalies, entryModule: "DrHookSnapshotTarget");
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, call);
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at the call is hit.");
            session.StepOver();
            Assert.IsTrue(SpinWait.SpinUntil(() => File.Exists(report), TimeSpan.FromSeconds(120)), "The target is inside the call the step runs over, which never returns.");
        }
        finally
        {
            session.Dispose();
            try { File.Delete(report); } catch (IOException) { /* best effort */ }
        }

        Assert.AreEqual("", string.Join("; ", anomalies.Drain().Anomalies.Where(a => a.Kind != AnomalyKind.LaunchRepeated).Select(a => $"{a.Kind} {a.Operation}: {a.Observed}")), "The session ends with no anomaly.");
        Assert.IsNull(session.DetachRefused, "The detach is not refused.");
        Assert.IsNotNull(session.TargetExitWithin(TimeSpan.FromSeconds(10)), "The target ends on its exit request.");
    }

    [TestMethod]
    public void ATargetThatEndsDuringAStep_LeavesTheSessionToEndCleanly()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int exit = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// EXIT_HERE", StringComparison.Ordinal)) + 1;
        var anomalies = new BoundedAnomalySink(256);
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { IntegrationTargetPaths.SnapshotTargetDll(), "exit-with", "7" },
            workingDirectory: null, sink: anomalies, entryModule: "DrHookSnapshotTarget");
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, exit);
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at the exit is hit.");
            session.StepOver();
            Assert.AreEqual(StopReason.ProcessExited, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The target ends inside the step.");
        }
        finally { session.Dispose(); }

        Assert.AreEqual("", string.Join("; ", anomalies.Drain().Anomalies.Where(a => a.Kind != AnomalyKind.LaunchRepeated).Select(a => $"{a.Kind} {a.Operation}: {a.Observed}")), "The session ends with no anomaly.");
        TargetExit? ended = session.TargetExitWithin(TimeSpan.FromSeconds(10));
        // On Unix the debugger library has a reaper of its own, which may collect the exit status before DrHook's wait reads it (finding 87). DrHook cannot
        // remove it, and says so: then how the target ended is not known, and there is nothing to compare.
        if (ended is { Kind: TargetExitKind.Unknown, WhyUnknown: TargetExit.CollectedByAnotherReaper }) Assert.Inconclusive($"{KnownCause.Words} (finding 87): the target {ended.Description}.");
        Assert.AreEqual(7, ended?.Code, $"The target's own exit code. The target {ended?.Description ?? "has no end that was read within 10 s"}.");
    }

    [TestMethod]
    public void AKillAtABreakpointInsideASteppedOverCall_EndsTheTargetAndTheSession()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        string[] lines = File.ReadAllLines(source);
        int call = Array.FindIndex(lines, l => l.Contains("worker.Compute(beat, \"tick\");", StringComparison.Ordinal)) + 1;
        int inside = Array.FindIndex(lines, l => l.Contains("// SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        var anomalies = new BoundedAnomalySink(256);
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { IntegrationTargetPaths.SnapshotTargetDll() },
            workingDirectory: null, sink: anomalies, entryModule: "DrHookSnapshotTarget");
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, call);
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at the call is hit.");
            session.SetBreakpointAtLine(source, inside);
            session.StepOver();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint inside the call comes before the step's end.");

            Assert.AreEqual(AbandonOutcome.KilledWhileStopped, session.Abandon(), "The target is killed while stopped.");
        }
        finally { session.Dispose(); }

        Assert.IsNull(session.DetachRefused, "The detach is not refused.");
        Assert.AreEqual("", string.Join("; ", anomalies.Drain().Anomalies.Where(a => a.Kind != AnomalyKind.LaunchRepeated).Select(a => $"{a.Kind} {a.Operation}: {a.Observed}")), "The session ends with no anomaly.");
    }
}
