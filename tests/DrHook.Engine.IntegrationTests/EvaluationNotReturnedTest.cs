// Layer 1 — INTEGRATION TESTS for ADR-020: an evaluation the target does not return from.
//
// A debugging session is there to find flawed code, and a getter that never returns is such a flaw: a finding about the
// target, told with where it is stuck, while the session stays truthful and ends cleanly. The flawed target
// (DrHook.Engine.IntegrationTargets.Flawed) has a getter for each case probe 138 measured on macOS, Linux and Windows:
//   a spin, which the runtime's abort ends (D3): the thread is back at its stop, and the session evaluates again;
//   a sleep in a finally block, which no abort ends (D4): the evaluation is held, the target halted, a detach refused (D5), and the end of a
//     launched target's session kills it;
//   a late return, which ends a held evaluation when the target runs, told at that stop;
//   a getter that needs a thread which itself stands at a breakpoint: the other threads run, then that one too, its stop passed over, and both
//     are told (D7 as ADR-023 changed it; what an evaluation that needs nobody does is in EvaluationRunsAloneTest);
//   an attached target with a held evaluation: the detach is refused, and a kill ends it; and the worker's replies, which
//     tell the held evaluation and the ways on, refuse drhook_stop and drhook_detach, and end the session at drhook_kill.
// Until ADR-020 an evaluation that did not return was TimedOut: the runtime's abort was asked for and not followed, the
// eval was left outstanding, the session's next stop was the abort's, and a detach was refused with nothing said why.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Mcp;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class EvaluationNotReturnedTest
{
    [TestMethod]
    public void AGetterThatSpins_IsAborted_AndTheSessionIsBackAtItsStop()
    {
        string source = IntegrationTargetPaths.FlawedTargetSource();
        string[] lines = File.ReadAllLines(source);
        int use = Array.FindIndex(lines, l => l.Contains("// USE_HERE", StringComparison.Ordinal)) + 1;
        int spins = Array.FindIndex(lines, l => l.Contains("// SPINS_HERE", StringComparison.Ordinal)) + 1;
        var anomalies = new BoundedAnomalySink(256);
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { IntegrationTargetPaths.FlawedTargetDll() },
            workingDirectory: null, sink: anomalies, entryModule: "DrHookFlawedTarget");
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, use);
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at USE_HERE is hit.");
            session.ClearBreakpoints();

            EvalStatus status = session.TryEvalMemberCall("holder", "Spins", TimeSpan.FromSeconds(2), out _);
            Assert.AreEqual(EvalStatus.Aborted, status, $"The getter spins for ever, and the runtime's abort ends a spin. {session.EvaluationFinding}");
            StringAssert.Contains(session.EvaluationFinding, $"get_Spins @ Program.cs:{spins}", "The finding says where the getter was.");
            Assert.IsNull(session.HeldEvaluation, "Nothing is held.");
            StringAssert.Contains(session.GetStackFrames()[0], $"Program.cs:{use}", "The thread is back where the evaluation began.");
            Assert.AreEqual(EvalStatus.Completed, session.TryEvalMemberCall("holder", "Fast", TimeSpan.FromSeconds(10), out ArgumentValue fast), "The session evaluates again.");
            Assert.IsTrue(Equals(fast.RawValue, 1), $"holder.Fast is 1; got {fast.RawValue ?? "(null)"}.");
            Assert.AreEqual("", string.Join("; ", anomalies.Drain().Anomalies.Where(a => a.Kind != AnomalyKind.LaunchRepeated).Select(a => $"{a.Kind} {a.Operation}: {a.Observed}")), "An aborted evaluation is no anomaly.");
        }
        finally { session.Dispose(); }
        Assert.IsNull(session.DetachRefused, "The session's end detaches: no evaluation is outstanding.");
    }

    [TestMethod]
    public void AConditionWhoseGetterSpins_FaultsWithWhereTheGetterWas()
    {
        string source = IntegrationTargetPaths.FlawedTargetSource();
        string[] lines = File.ReadAllLines(source);
        int use = Array.FindIndex(lines, l => l.Contains("// USE_HERE", StringComparison.Ordinal)) + 1;
        int spins = Array.FindIndex(lines, l => l.Contains("// SPINS_HERE", StringComparison.Ordinal)) + 1;
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { IntegrationTargetPaths.FlawedTargetDll() },
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookFlawedTarget");
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            BreakpointPolicy policy = session.Compile(new BreakpointPolicySpec(Condition: "holder.Spins == 1", Suspend: SuspendPolicy.All));
            session.SetBreakpointAtLine(source, use, policy);
            session.Resume();

            // A condition waits 10 s for a getter; the abort then ends the spin in about 0.5 s.
            StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(40));
            Assert.AreEqual(StopReason.ConditionError, stop?.Reason, "A condition whose getter does not return faults.");
            StringAssert.Contains(stop!.Detail, $"get_Spins @ Program.cs:{spins}", "The fault says where the getter was.");
            StringAssert.Contains(stop.Detail, "aborted", "The fault says the getter was aborted.");
            Assert.IsNull(session.HeldEvaluation, "Nothing is held.");
            StringAssert.Contains(session.GetStackFrames()[0], $"Program.cs:{use}", "The session is at the breakpoint whose condition faulted.");
        }
        finally { session.Dispose(); }
        Assert.IsNull(session.DetachRefused, "The session's end detaches: no evaluation is outstanding.");
    }

    [TestMethod]
    public void ALogpointWhoseGetterSleeps_HoldsTheEvaluation_SurfacesIt_AndTheEndOfTheSessionKillsTheTarget()
    {
        string source = IntegrationTargetPaths.FlawedTargetSource();
        string[] lines = File.ReadAllLines(source);
        int use = Array.FindIndex(lines, l => l.Contains("// USE_HERE", StringComparison.Ordinal)) + 1;
        int sleeps = Array.FindIndex(lines, l => l.Contains("// SLEEPS_HERE", StringComparison.Ordinal)) + 1;
        var logs = new BoundedLogSink(256);
        var anomalies = new BoundedAnomalySink(256);
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { IntegrationTargetPaths.FlawedTargetDll() },
            workingDirectory: null, sink: new CompositeEventSink(anomalies, logs, new BoundedConsoleSink(64)), entryModule: "DrHookFlawedTarget");
        int pid = session.ProcessId;
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            BreakpointPolicy policy = session.Compile(new BreakpointPolicySpec(LogMessage: "Sleeps={holder.Sleeps}", Suspend: SuspendPolicy.None));
            session.SetBreakpointAtLine(source, use, policy);
            session.Resume();

            // The logpoint's getter sleeps for ever: 10 s, the abort, which does not end it, 2 s followed, then held.
            StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(40));
            Assert.AreEqual(StopReason.ConditionError, stop?.Reason, "A logpoint whose evaluation is held surfaces: resuming the target is not what it asked for.");
            HeldEvaluation? held = session.HeldEvaluation;
            Assert.IsNotNull(held, "The evaluation is held.");
            Assert.AreEqual("holder.Sleeps", held.Expression);
            Assert.IsTrue(held.Halted, "The target halted to show where the thread is.");
            StringAssert.Contains(string.Join(" | ", held.Stack), $"get_Sleeps @ Program.cs:{sleeps}", "The held thread's frames show the getter.");
            Assert.AreEqual($"The log message could not be rendered: {held.Describe()}", stop!.Detail, "The stop says what is held, and where.");
            Assert.AreEqual($"<log fault: {held.Describe()}>", string.Join(" | ", logs.Peek().Records.Where(r => r.IsFault).Select(r => r.Message)),
                "The logpoint's message is its fault, and the fault is logged once.");

            // The stop is a halt, which names no thread; its frames are the held thread's: the getter, the start of the
            // evaluation, and below it the code the evaluation interrupted.
            string[] frames = session.GetStackFrames().ToArray();
            int inGetter = Array.FindIndex(frames, f => f.EndsWith($"get_Sleeps @ Program.cs:{sleeps}", StringComparison.Ordinal));
            Assert.IsTrue(inGetter >= 0, $"The getter is on the stack: {string.Join(" | ", frames)}");
            Assert.AreEqual("[evaluation]", frames[inGetter + 1], $"The evaluation starts below the getter: {string.Join(" | ", frames)}");
            StringAssert.EndsWith(frames[inGetter + 2], $"Program.cs:{use}", "The code the evaluation interrupted is below it, at the logpoint.");
            Assert.ThrowsExactly<InvalidOperationException>(() => session.DetachLeaveRunning(), "A detach is refused while the evaluation is held.");
            Assert.AreEqual(EvalStatus.SetupFailed, session.TryEvalMemberCall("holder", "Fast", TimeSpan.FromSeconds(2), out _),
                "The session is at the halt, which names no thread to evaluate on.");
        }
        finally { session.Dispose(); }
        Assert.IsNotNull(session.TargetExitWithin(TimeSpan.FromSeconds(10)), "The end of the session killed the launched target: it cannot be detached from while the evaluation is held.");
        Assert.ThrowsExactly<ArgumentException>(() => Process.GetProcessById(pid), $"target {pid} is still in the process table");
        Assert.AreEqual("", string.Join("; ", anomalies.Drain().Anomalies.Where(a => a.Kind != AnomalyKind.LaunchRepeated).Select(a => $"{a.Kind} {a.Operation}: {a.Observed}")), "The kill is the session's end, no anomaly.");
    }

    [TestMethod]
    public void AHeldGetterThatReturnsLate_EndsWhenTheTargetRuns_AndIsTold()
    {
        string source = IntegrationTargetPaths.FlawedTargetSource();
        string[] lines = File.ReadAllLines(source);
        int use = Array.FindIndex(lines, l => l.Contains("// USE_HERE", StringComparison.Ordinal)) + 1;
        string returns = Path.Combine(Path.GetTempPath(), $"drhook-late-returns-{Guid.NewGuid():N}");
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { IntegrationTargetPaths.FlawedTargetDll() },
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookFlawedTarget",
            env: new Dictionary<string, string> { ["DRHOOK_LATE_RETURNS"] = returns });
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, use);
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at USE_HERE is hit.");
            session.ClearBreakpoints();

            // The getter returns once the file is there, and that is after the evaluation is held (2 s, the abort, 2 s followed).
            Assert.AreEqual(EvalStatus.Held, session.TryEvalMemberCall("holder", "Late", TimeSpan.FromSeconds(2), out _), session.EvaluationFinding);
            File.WriteAllText(returns, "");
            session.Resume();
            StopInfo? ended = session.WaitForStop(TimeSpan.FromSeconds(20));
            Assert.IsTrue(ended?.Reason is StopReason.EvalComplete or StopReason.EvalException, $"The held evaluation ends when its getter returns; got {ended?.Reason}.");
            StringAssert.Contains(ended!.Detail, "held evaluation of holder.Late", "The stop says the held evaluation ended.");
            Assert.IsNull(session.HeldEvaluation, "Nothing is held now.");
            StringAssert.Contains(session.GetStackFrames()[0], $"Program.cs:{use}", "The thread is back where the evaluation began.");
        }
        finally
        {
            session.Dispose();
            File.Delete(returns);
        }
        Assert.IsNull(session.DetachRefused, "The session's end detaches: the evaluation is no longer outstanding.");
    }

    [TestMethod]
    public void AGetterThatNeedsAThreadAtABreakpoint_LetsItRun_AndItsStopIsPassedOverAndTold()
    {
        string source = IntegrationTargetPaths.FlawedTargetSource();
        string[] lines = File.ReadAllLines(source);
        int use = Array.FindIndex(lines, l => l.Contains("// USE_HERE", StringComparison.Ordinal)) + 1;
        int side = Array.FindIndex(lines, l => l.Contains("// SIDE_HERE", StringComparison.Ordinal)) + 1;
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { IntegrationTargetPaths.FlawedTargetDll() },
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookFlawedTarget");
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, use);
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at USE_HERE is hit.");
            session.ClearBreakpoints();
            session.SetBreakpointAtLine(source, side);

            // The getter returns when the side thread has passed SIDE_HERE three times more. The side thread stands still at first (ADR-023). .NET tells
            // of no wait here, the getter sleeps and asks again: so the other threads run when it has not ended alone. The side thread then comes to its
            // breakpoint and stands there for its turn, and the getter still waits for it: so that thread runs too, and its stops are passed over.
            EvalStatus status = session.TryEvalMemberCall("holder", "Slow", TimeSpan.FromSeconds(60), out ArgumentValue slow);
            Assert.AreEqual(EvalStatus.Completed, status, $"Another thread's stop does not end the evaluation. {session.EvaluationFinding}");
            Assert.IsTrue(Equals(slow.RawValue, 1), $"holder.Slow is 1; got {slow.RawValue ?? "(null)"}.");
            IReadOnlyList<string> othersRan = session.TakeOthersRan();
            Assert.AreEqual(2, othersRan.Count, $"It is told that the other threads ran, and that the one at a stop ran too: {string.Join(" | ", othersRan)}");
            StringAssert.Contains(othersRan[0], "Slow", "It names what was evaluated.");
            StringAssert.Contains(othersRan[0], "the other threads ran, for it had not ended alone in 200 ms", "First the threads that stand at no stop.");
            StringAssert.Contains(othersRan[0], "; it stood in ", $"And where the getter's code stood then: {othersRan[0]}");
            StringAssert.Contains(othersRan[1], "the threads that stood at a stop ran too", "Then the one the getter waits for.");
            StringAssert.Contains(othersRan[1], "get_Slow", $"And that it stood in the getter: {othersRan[1]}");
            Assert.AreEqual(0, session.TakeOthersRan().Count, "Each is told once.");
            IReadOnlyList<string> passedOver = session.TakePassedOverStops();
            Assert.AreEqual(1, passedOver.Count, $"The side thread's breakpoint came while the getter waited, and one place is one entry: {string.Join(" | ", passedOver)}");
            StringAssert.Contains(passedOver[0], $"Program.cs:{side}", "It is told where it was.");
            StringAssert.Matches(passedOver[0], new Regex(@", passed over \d+ times while an evaluation ran$"), "It is told that it was passed over, and how many times.");
            Assert.AreEqual(0, session.TakePassedOverStops().Count, "Each is told once.");
            StringAssert.Contains(session.GetStackFrames()[0], $"Program.cs:{use}", "The session is at its own stop, on its own thread.");
        }
        finally { session.Dispose(); }
        Assert.IsNull(session.DetachRefused, "The session's end detaches: no evaluation is outstanding.");
    }

    [TestMethod]
    public void AnAttachedTarget_WithAHeldEvaluation_RefusesADetach_AndAKillEndsIt()
    {
        string source = IntegrationTargetPaths.FlawedTargetSource();
        string targetDll = IntegrationTargetPaths.FlawedTargetDll();
        string[] lines = File.ReadAllLines(source);
        int use = Array.FindIndex(lines, l => l.Contains("// USE_HERE", StringComparison.Ordinal)) + 1;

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
                session.SetBreakpointAtLine(source, use);
                session.Resume();
                Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at USE_HERE is hit.");
                session.ClearBreakpoints();

                // An abort waits for a finally block to end, and this one spins for ever.
                Assert.AreEqual(EvalStatus.Held, session.TryEvalMemberCall("holder", "SpinsInFinally", TimeSpan.FromSeconds(2), out _), session.EvaluationFinding);
                Assert.AreEqual("this: Holder", string.Join(", ", session.GetArguments().Select(a => $"{a.Name}: {a.TypeName}")), "The variables at the halt are the held getter's.");
                Assert.ThrowsExactly<InvalidOperationException>(() => session.DetachLeaveRunning(), "A detach is refused while the evaluation is held.");
                Assert.AreEqual(AbandonOutcome.KilledWhileStopped, session.Abandon(), "The kill ends the target, halted.");
            }
            finally { session.Dispose(); }
            Assert.IsNotNull(session.TargetExitWithin(TimeSpan.FromSeconds(10)), "The target has ended.");
            Assert.AreEqual("", string.Join("; ", anomalies.Drain().Anomalies.Where(a => a.Kind != AnomalyKind.TargetIsHostChild).Select(a => $"{a.Kind} {a.Operation}: {a.Observed}")),
                "The kill ends the session with no anomaly.");
        }
        finally
        {
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
            try { File.Delete(report); } catch (IOException) { /* best effort */ }
        }
    }

    [TestMethod]
    public async Task TheWorker_WithAHeldEvaluationInAnAttachedTarget_RefusesStopAndDetach_AndKillEndsTheSession()
    {
        string source = IntegrationTargetPaths.FlawedTargetSource();
        string targetDll = IntegrationTargetPaths.FlawedTargetDll();
        string[] lines = File.ReadAllLines(source);
        int use = Array.FindIndex(lines, l => l.Contains("// USE_HERE", StringComparison.Ordinal)) + 1;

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
        string journal = Path.Combine(Path.GetTempPath(), $"drhook-held-evaluation-{Guid.NewGuid():N}.ndjson");
        try
        {
            Assert.IsTrue(SpinWait.SpinUntil(() => File.Exists(report), TimeSpan.FromSeconds(120)), "The target says that its loop runs.");
            using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), journal);
            var tools = new DrHookTools(supervisor);
            string attach = await tools.Attach(pid, "stops at USE_HERE", source, use);
            using (JsonDocument doc = JsonDocument.Parse(attach))
                Assert.AreEqual("breakpoint", doc.RootElement.GetProperty("stoppedReason").GetString(), $"attach: {attach}");
            await tools.BreakClear();
            await tools.BreakSource(source, use, "holder.SpinsInFinally == 1");

            // The condition's getter spins in a finally block, which an abort waits for: 10 s, the abort, 2 s, then held.
            string continued = await tools.Continue("the condition's getter never returns");
            using (JsonDocument doc = JsonDocument.Parse(continued))
            {
                Assert.AreEqual("conditionError", doc.RootElement.GetProperty("stoppedReason").GetString(), $"continue: {continued}");
                JsonElement held = doc.RootElement.GetProperty("heldEvaluation");
                Assert.AreEqual("holder.SpinsInFinally", held.GetProperty("expression").GetString(), $"continue: {continued}");
                StringAssert.Contains(held.GetProperty("waysOn").GetString(), "drhook_kill ends the target", "The reply says the ways on.");
                StringAssert.Contains(doc.RootElement.GetProperty("prompt").GetString(), "The condition could not be evaluated: holder.SpinsInFinally did not return", "The prompt says what was found.");
                string[] stack = doc.RootElement.GetProperty("currentState").GetProperty("stack").EnumerateArray().Select(f => f.GetString()!).ToArray();
                StringAssert.StartsWith(stack[0], "Holder.get_SpinsInFinally @ Program.cs:", $"The state is where the held thread is. continue: {continued}");
                Assert.AreEqual("[evaluation]", stack[1], $"continue: {continued}");
                StringAssert.EndsWith(stack[2], $"Program.cs:{use}", $"The breakpoint's line is below the evaluation. continue: {continued}");
            }

            string variables = await tools.Locals("the held getter's: this, a Holder");
            using (JsonDocument doc = JsonDocument.Parse(variables))
            {
                Assert.AreEqual(1, doc.RootElement.GetProperty("variableCount").GetInt32(), $"locals: {variables}");
                StringAssert.StartsWith(doc.RootElement.GetProperty("frame").GetString(), "Holder.get_SpinsInFinally @ Program.cs:", "The reply says whose variables they are.");
            }

            string step = await tools.StepOver("refused: the held evaluation's thread is in the getter");
            StringAssert.Contains(step, "A step is refused while the evaluation is held", $"step: {step}");

            string stopped = await tools.Stop("refused: an evaluation is held, and the target is not DrHook's to end");
            using (JsonDocument doc = JsonDocument.Parse(stopped))
                Assert.AreEqual("refused", doc.RootElement.GetProperty("status").GetString(), $"stop: {stopped}");
            Assert.IsNotNull(supervisor.SessionWorkerPid, "The refused stop leaves the session open.");

            string detached = await tools.Detach("refused: ICorDebug cannot detach while an evaluation is held");
            using (JsonDocument doc = JsonDocument.Parse(detached))
                Assert.AreEqual("refused", doc.RootElement.GetProperty("status").GetString(), $"detach: {detached}");
            Assert.IsNotNull(supervisor.SessionWorkerPid, "The refused detach leaves the session open.");

            string killed = await tools.Kill("the way on: end the target");
            using (JsonDocument doc = JsonDocument.Parse(killed))
                Assert.AreEqual("killed", doc.RootElement.GetProperty("status").GetString(), $"kill: {killed}");
            Assert.IsNull(supervisor.SessionWorkerPid, "The kill ends the session.");
        }
        finally
        {
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
            try { File.Delete(report); } catch (IOException) { /* best effort */ }
            foreach (string file in new[] { journal, journal + ".1", journal + ".lock" })
                try { File.Delete(file); } catch (IOException) { /* best effort */ }
        }
    }
}
