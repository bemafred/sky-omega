// The guards beside a step (ADR-021), on every platform, though only Windows arm64 uses them. A machine that loses the processor's
// single-step flag loses the step: its stop never comes. Here a step is lost on purpose: armed, and .NET's stepper cancelled before
// the target runs, so that nothing but a guard can stop it.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Engine.Interop;
using SkyOmega.DrHook.Worker;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class GuardedStepTest
{
    /// <summary>A machine that loses every step while <see cref="Loses"/> is true.</summary>
    private sealed class LosingMachine(IStepBreakpoints guard) : IStepBreakpoints
    {
        public bool Loses { get; set; } = true;
        public int RunOnFrom { get; private set; } // hits of this step that were no stop

        public bool Make(nint thread, ResumeKind kind) => guard.Make(thread, kind);

        public void Set(ArmedStep step)
        {
            guard.Set(step);
            RunOnFrom = 0;
            if (Loses) Stepping.Deactivate(step.Stepper);
        }

        public void SetAgain() => guard.SetAgain();
        public StopInfo? Judge(in CallbackEvent e, StopInfo stop)
        {
            StopInfo? judged = guard.Judge(e, stop);
            if (judged is null) RunOnFrom++;
            return judged;
        }
        public StopInfo? AfterDecline(nint thread) => guard.AfterDecline(thread);
        public void TakeAway() => guard.TakeAway();
        public void GiveUp() => guard.GiveUp();
        public void Forget() => guard.Forget();
        public void Loaded(nint module) => guard.Loaded(module);
    }

    private static readonly string[] s_source = File.ReadAllLines(IntegrationTargetPaths.SnapshotTargetSource());
    private static int Line(string marker) => Array.FindIndex(s_source, l => l.EndsWith("// " + marker, StringComparison.Ordinal)) + 1;

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void AStepOver_EndsAtTheNextStatement_WhetherTheMachineLosesItOrNot(bool loses)
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        var anomalies = new BoundedAnomalySink(256);
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), [IntegrationTargetPaths.SnapshotTargetDll(), "steps"],
            workingDirectory: null, sink: anomalies, entryModule: "DrHookSnapshotTarget");
        try
        {
            session.GuardSteps(guard => new LosingMachine(guard) { Loses = loses });
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            int only = session.SetBreakpointAtLine(source, Line("BRANCHES_1"));
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at the first line is hit.");

            var lines = new List<int>();
            for (int step = 0; step < 40 && !lines.Contains(Line("BRANCHES_RETURN")); step++)
            {
                session.StepOver();
                StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(20));
                Assert.AreEqual(StopReason.Step, stop?.Reason, $"Step {step} ends.");
                Assert.AreEqual(loses, stop!.StepEndedByGuard, $"Step {step} is said to have ended by a guard when it was lost, and only then.");
                Assert.AreEqual(1, session.ListBreakpoints().Count, "The guards are in no list.");
                lines.Add(session.GetStackFrameLocations()[0].Line ?? 0);
            }

            int first = Line("BRANCHES_1"), test = Line("BRANCHES_IF"), brace = test - 1, loop = test - 2;
            int[] odd = [test, Line("BRANCHES_THEN"), Line("BRANCHES_THEN") + 3, loop], even = [test, Line("BRANCHES_ELSE"), Line("BRANCHES_ELSE") + 1, loop];
            int[] expected = [loop, loop, brace, .. even, loop, brace, .. odd, loop, brace, .. even, loop, Line("BRANCHES_TEXT"), Line("BRANCHES_RETURN")];
            Assert.AreEqual(string.Join(" ", expected), string.Join(" ", lines), $"The steps go from line {first} through every statement, in order.");

            session.RemoveBreakpoint(only);
            session.StepOver();
            Assert.AreEqual(StopReason.Step, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The step to the method's end.");
            session.StepOver();
            Assert.AreEqual(StopReason.Step, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The step out of the method.");
            Assert.IsTrue(session.GetStackFrameLocations()[0].Line is int back && (back == Line("CALLS_BRANCHES_HERE") || back == Line("CALLS_COUNTDOWN_HERE")),
                $"It stops in the caller, in the call or at the next statement: {session.GetStackFrames()[0]}");
        }
        finally { session.Dispose(); }

        Assert.AreEqual("", string.Join("; ", anomalies.Drain().Anomalies.Where(a => a.Kind is not (AnomalyKind.StepEndedByGuard or AnomalyKind.LaunchRepeated)).Select(a => $"{a.Kind} {a.Operation}: {a.Observed}")), "No other anomaly.");
        Assert.IsNull(session.DetachRefused, "The detach is not refused.");
    }

    [TestMethod]
    public void ALostStepIntoACall_StopsAfterTheCall_AndSaysThatTheMethodMayHaveRunThrough()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        var anomalies = new BoundedAnomalySink(256);
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), [IntegrationTargetPaths.SnapshotTargetDll(), "steps"],
            workingDirectory: null, sink: anomalies, entryModule: "DrHookSnapshotTarget");
        try
        {
            session.GuardSteps(guard => new LosingMachine(guard));
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, Line("CALLS_BRANCHES_HERE"));
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at the call is hit.");

            session.StepInto();
            StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(20));

            Assert.AreEqual(StopReason.Step, stop?.Reason, "The lost step is caught.");
            Assert.AreEqual($"Program.<Main>$ @ Program.cs:{Line("CALLS_COUNTDOWN_HERE")}", session.GetStackFrames()[0], "At the statement after the call.");
            Assert.AreEqual(StatementGuard.EndedByGuard + StatementGuard.EndedByGuardInto, stop!.Detail, "The stop says what was seen.");
            EngineAnomaly told = anomalies.Drain().Anomalies.Single(a => a.Kind == AnomalyKind.StepEndedByGuard);
            Assert.AreEqual($"Program.<Main>$ @ Program.cs:{Line("CALLS_COUNTDOWN_HERE")}", told.Context!["at"], "And an anomaly is recorded, with the place.");
        }
        finally { session.Dispose(); }
    }

    // A guard, the user's breakpoint and the step's own stop at one statement are one stop, and the user's breakpoint names it.
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void AGuardedStepThatEndsOnTheUsersBreakpoint_IsThatBreakpointsStop_CountedOnce_AndTheNextStepMoves(bool loses)
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), [IntegrationTargetPaths.SnapshotTargetDll(), "steps"],
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookSnapshotTarget");
        try
        {
            session.GuardSteps(guard => new LosingMachine(guard) { Loses = loses });
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, Line("BRANCHES_TEXT"));
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at the text is hit.");
            int atReturn = session.SetBreakpointAtLine(source, Line("BRANCHES_RETURN"));

            session.StepOver();
            StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(20));
            Assert.AreEqual(StopReason.Breakpoint, stop?.Reason, "The step ends on the user's breakpoint, and that is the stop.");
            Assert.AreEqual($"Steps.Branches @ Program.cs:{Line("BRANCHES_RETURN")}", session.GetStackFrames()[0], "At its line.");
            Assert.AreEqual(1, session.CaptureState(stop, new BoundedConsoleSink(1).Peek(), new BoundedLogSink(1).Peek(), new BoundedAnomalySink(1).Peek()).Breakpoints.Single(b => b.Info.Id == atReturn).HitCount, "Its hit is counted once.");

            session.StepOver();
            Assert.AreEqual(StopReason.Step, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The next step ends.");
            Assert.AreEqual($"Steps.Branches @ Program.cs:{Line("BRANCHES_RETURN") + 1}", session.GetStackFrames()[0], "It has moved, to the method's end.");
        }
        finally { session.Dispose(); }
    }

    // The condition and the log call a getter, so the target runs while they are evaluated, with the step's own stop queued if it was not lost.
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void AGuardedStepThatEndsWhereTheUsersBreakpointDeclines_EndsThere_AndTheLogIsWrittenOnce(bool loses)
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        var events = new BoundedLogSink(256);
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), [IntegrationTargetPaths.SnapshotTargetDll(), "steps"],
            workingDirectory: null, sink: events, entryModule: "DrHookSnapshotTarget");
        try
        {
            session.GuardSteps(guard => new LosingMachine(guard) { Loses = loses });
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, Line("BRANCHES_TEXT"));
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at the text is hit.");
            session.SetBreakpointAtLine(source, Line("BRANCHES_RETURN"), session.Compile(new BreakpointPolicySpec(LogMessage: "length {text.Length}", Suspend: SuspendPolicy.None)));

            session.StepOver();
            StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(20));

            Assert.AreEqual(StopReason.Step, stop?.Reason, "The breakpoint only logs, and the step ends.");
            Assert.AreEqual(loses, stop!.StepEndedByGuard, "By a guard when it was lost, and only then.");
            Assert.AreEqual($"Steps.Branches @ Program.cs:{Line("BRANCHES_RETURN")}", session.GetStackFrames()[0], "At the breakpoint's line.");
            Assert.AreEqual("length 2", string.Join("; ", events.Drain().Records.Select(l => l.Message)), "The log is written once.");
            Assert.AreEqual("", string.Join("; ", session.TakePassedOverStops()), "Nothing is told as passed over.");
        }
        finally { session.Dispose(); }
    }

    // The second thread runs the stepped method all the time, so its hits of the guards queue beside the step's, also after the guards
    // are taken away. None may be a stop, and none may be taken for the user's breakpoint.
    // A step that is lost needs its guards until they catch it, and on a busy machine the second thread can use up the 10 hits first, after which rule 8 lets the
    // step be lost (CI 52092073753). So those guards are given 1,000 here; the steps that are not lost run with the 10.
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void WhileAnotherThreadRunsTheSteppedMethod_EveryStepEndsOnItsOwnThread(bool loses)
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), [IntegrationTargetPaths.SnapshotTargetDll(), "steps-beside-a-thread"],
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookSnapshotTarget");
        try
        {
            LosingMachine machine = null!;
            session.GuardSteps(guard =>
            {
                if (loses) ((StatementGuard)guard).RunsOnFrom = 1000;
                return machine = new LosingMachine(guard) { Loses = loses };
            });
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            int call = session.SetBreakpointAtLine(source, Line("CALLS_BRANCHES_HERE"));
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The main thread is at the call.");
            int main = session.StoppedThreadId ?? 0;
            session.RemoveBreakpoint(call);
            int first = session.SetBreakpointAtLine(source, Line("BRANCHES_1"), session.Compile(new BreakpointPolicySpec(Condition: "whose == 2")));
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The main thread is in the method.");
            session.RemoveBreakpoint(first);

            var lines = new List<int>();
            for (int step = 0; step < 20; step++)
            {
                session.StepOver();
                StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(20));
                Assert.AreEqual(StopReason.Step, stop?.Reason, $"Step {step} ends; {machine.RunOnFrom} hits were run on from.");
                Assert.AreEqual(main, session.StoppedThreadId, $"Step {step} ends on the thread it began on.");
                lines.Add(session.GetStackFrameLocations()[0].Line ?? 0);
            }
            Assert.AreEqual(1, lines.Count(l => l == Line("BRANCHES_THEN")), $"The steps have gone through the loop's second turn, once: {string.Join(" ", lines)}");
        }
        finally { session.Dispose(); }
        Assert.IsNull(session.DetachRefused, "The detach is not refused.");
    }

    // 400 calls deep, each with three statements that have a guard: more hits than a step runs on from. The guards go, and .NET's step ends.
    [TestMethod]
    public void AStepOverADeepRecursion_PassesTheDeeperHits_AndEndsInItsOwnFrame()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), [IntegrationTargetPaths.SnapshotTargetDll(), "steps"],
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookSnapshotTarget");
        try
        {
            session.GuardSteps(guard => guard);
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            int call = session.SetBreakpointAtLine(source, Line("COUNTDOWN_CALL"));
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The outermost call is at its recursion.");
            session.RemoveBreakpoint(call);
            int depth = session.GetStackFrames().Count;

            session.StepOver();
            StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(60));

            Assert.AreEqual(StopReason.Step, stop?.Reason, "The step ends.");
            Assert.IsFalse(stop!.StepEndedByGuard, "By itself.");
            Assert.AreEqual(depth, session.GetStackFrames().Count, "In the frame it began in.");
            Assert.AreEqual($"Steps.Countdown @ Program.cs:{Line("COUNTDOWN_RETURN")}", session.GetStackFrames()[0], "At the next statement.");
        }
        finally { session.Dispose(); }
    }

    // The target sleeps inside the step, and the guards stand at the statements after it.
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ASessionEndedOrPausedWhileAGuardedStepRuns_LeavesNoGuardBehind(bool pauseFirst)
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        var anomalies = new BoundedAnomalySink(256);
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), [IntegrationTargetPaths.SnapshotTargetDll(), "steps"],
            workingDirectory: null, sink: anomalies, entryModule: "DrHookSnapshotTarget");
        try
        {
            session.GuardSteps(guard => new LosingMachine(guard));
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            int sleep = session.SetBreakpointAtLine(source, Line("SLEEPS_BETWEEN_STEPS_HERE"));
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at the Sleep is hit.");
            session.RemoveBreakpoint(sleep);
            session.StepOver();
            if (pauseFirst)
            {
                session.Pause();
                Assert.AreEqual(StopReason.Pause, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The target is paused inside the step.");
                session.Resume();
                Assert.IsNull(session.WaitForStop(TimeSpan.FromSeconds(1)), "The continue gave the step up: no guard stops the target.");
            }
        }
        finally { session.Dispose(); }

        Assert.AreEqual("", string.Join("; ", anomalies.Drain().Anomalies.Where(a => a.Kind != AnomalyKind.LaunchRepeated).Select(a => $"{a.Kind} {a.Operation}: {a.Observed}")), "The session ends with no anomaly.");
        Assert.IsNull(session.DetachRefused, "The detach is not refused.");
        Assert.IsNotNull(session.TargetExitWithin(TimeSpan.FromSeconds(10)), "The target ends on its exit request.");
    }

    [TestMethod]
    public async Task TheReplyToALostStep_SaysThatAGuardStoppedIt()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        using var session = new EngineSteppingSession(new CompositeEventSink());
        string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), ["exec", IntegrationTargetPaths.SnapshotTargetDll(), "steps"],
            cwd: null, source, Line("BRANCHES_TEXT"), hypothesis: "stops at the text", env: null, CancellationToken.None);
        using (JsonDocument doc = JsonDocument.Parse(launch))
            Assert.AreEqual("breakpoint", doc.RootElement.GetProperty("stoppedReason").GetString(), $"launch: {launch}");
        session.Debugged!.GuardSteps(guard => new LosingMachine(guard));

        string step = await session.StepOverAsync(hypothesis: null, CancellationToken.None);

        using (JsonDocument doc = JsonDocument.Parse(step))
        {
            Assert.AreEqual("step", doc.RootElement.GetProperty("stoppedReason").GetString(), $"The step ends: {step}");
            Assert.AreEqual("Step 1 (stepOver) ended. " + StatementGuard.EndedByGuard + " Describe what you observe.", doc.RootElement.GetProperty("prompt").GetString(), "And the reply says how.");
        }
        string stop = await session.StopAsync(hypothesis: "ends", CancellationToken.None);
        using (JsonDocument doc = JsonDocument.Parse(stop))
            Assert.AreEqual("stopped", doc.RootElement.GetProperty("status").GetString(), $"The session ends: {stop}");
    }
}
