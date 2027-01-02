// A step made of breakpoints alone (ADR-024), on every platform, though only Windows arm64 steps so. A step over and a step out
// set breakpoints of DrHook's own and arm no step of .NET's. Where .NET's step ends is the right answer, so two of the tests walk
// the same statements with both.
//
// The three tests whose target has other threads at work all the time meet two faults of .NET's now and then: a hit told after its thread has run
// on (finding 179), which the session tells in the stop's detail, and on Windows arm64 a thread that runs where there is no instruction, so that
// the target can neither halt nor end (finding 180), which the session reads when no stop comes. Told of one of them, such a test ends as
// inconclusive with KnownCause.Words. Everything else fails, and the failure says what the session saw: where the thread stood, or where every
// thread stands when no stop came, and the anomalies.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Engine;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class BreakpointStepTest
{
    /// <summary>Counts what the session's steps were made of, and the hits that were no stop.</summary>
    private sealed class Counted(IStepBreakpoints step) : IStepBreakpoints
    {
        public int Made { get; private set; }      // steps made of breakpoints alone
        public int OfDotNet { get; private set; }  // steps of .NET's that were armed
        public int RunOnFrom { get; private set; } // stops that were not for the caller, since the last step began

        public bool Make(nint thread, ResumeKind kind)
        {
            RunOnFrom = 0;
            bool made = step.Make(thread, kind);
            if (made) Made++; else OfDotNet++;
            return made;
        }

        public void SetAgain(IReadOnlyCollection<int> standing) => step.SetAgain(standing);
        public StopInfo? Judge(in CallbackEvent e, StopInfo stop)
        {
            StopInfo? judged = step.Judge(e, stop);
            if (judged is null) RunOnFrom++;
            return judged;
        }
        public StopInfo? AfterDecline(nint thread) => step.AfterDecline(thread);
        public void TakeAway() => step.TakeAway();
        public void GiveUp() => step.GiveUp();
        public void Forget() => step.Forget();
        public void Loaded(nint module) => step.Loaded(module);
    }

    private static readonly string[] s_source = File.ReadAllLines(IntegrationTargetPaths.SnapshotTargetSource());
    private static int Line(string marker) => Array.FindIndex(s_source, l => l.EndsWith("// " + marker, StringComparison.Ordinal)) + 1;

    [TestMethod]
    public void AStepOver_EndsAtTheNextStatement_AndNoStepOfDotNetsIsArmed()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        var anomalies = new BoundedAnomalySink(256);
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), [IntegrationTargetPaths.SnapshotTargetDll(), "steps"],
            workingDirectory: null, sink: anomalies, entryModule: "DrHookSnapshotTarget");
        try
        {
            Counted counted = null!;
            session.StepByBreakpoints(step => counted = new Counted(step));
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
                Assert.IsNull(stop!.Detail, $"Step {step} has nothing more to say.");
                Assert.AreEqual(1, session.ListBreakpoints().Count, "The step's breakpoints are in no list.");
                // A step ends at a statement, which has a line. Where one did not (Linux x64, .NET 11, 2026-12-30) the test had only said "0": now it says where the thread stood.
                int? line = session.GetStackFrameLocations()[0].Line;
                Assert.IsNotNull(line, $"Step {step} ends at a statement with a line. It ended in {string.Join(" < ", session.GetStackFrames())}, after the lines {string.Join(" ", lines)}; "
                    + $"{counted.Made} steps made of breakpoints, {counted.OfDotNet} of .NET's. Anomalies: {string.Join("; ", anomalies.Drain().Anomalies.Select(a => $"{a.Kind} at {a.Operation}: {a.Observed}"))}");
                lines.Add(line.Value);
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
            Assert.AreEqual($"Program.<Main>$ @ Program.cs:{Line("CALLS_BRANCHES_HERE")}", session.GetStackFrames()[0], "It stops in the caller, where the method returns to.");

            Assert.AreEqual(lines.Count + 2, counted.Made, "Every step was made of breakpoints.");
            Assert.AreEqual(0, counted.OfDotNet, "And no step of .NET's was armed.");
        }
        finally { session.Dispose(); }

        Assert.AreEqual("", string.Join("; ", anomalies.Drain().Anomalies.Where(a => a.Kind != AnomalyKind.LaunchRepeated).Select(a => $"{a.Kind} {a.Operation}: {a.Observed}")), "No anomaly.");
        Assert.IsNull(session.DetachRefused, "The detach is not refused.");
    }

    // The method is 8 calls deep, and each call below the stepped one comes back to the same address: those hits are in deeper frames.
    [TestMethod]
    public void AStepOut_EndsInTheCallersFrame_AlsoWhenDeeperCallsComeBackToTheSameAddress()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), [IntegrationTargetPaths.SnapshotTargetDll(), "steps-and-a-throw"],
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookSnapshotTarget");
        try
        {
            Counted counted = null!;
            session.StepByBreakpoints(step => counted = new Counted(step));
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            int text = session.SetBreakpointAtLine(source, Line("BRANCHES_TEXT"));
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint in Branches is hit.");
            session.RemoveBreakpoint(text);

            session.StepOut();
            Assert.AreEqual(StopReason.Step, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The step out of Branches ends.");
            Assert.AreEqual($"Program.<Main>$ @ Program.cs:{Line("CALLS_BRANCHES_HERE")}", session.GetStackFrames()[0], "In the caller, in the statement that called.");

            int sixth = session.SetBreakpointAtLine(source, Line("COUNTDOWN_IF"), session.Compile(new BreakpointPolicySpec(Condition: "n == 6")));
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The third call of the recursion is hit, with six below it to come.");
            session.RemoveBreakpoint(sixth);
            int depth = session.GetStackFrames().Count;

            session.StepOut();
            Assert.AreEqual(StopReason.Step, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The step out of the recursion's third call ends.");
            Assert.AreEqual(depth - 1, session.GetStackFrames().Count, "In its caller's frame.");
            Assert.AreEqual($"Steps.Countdown @ Program.cs:{Line("COUNTDOWN_CALL")}", session.GetStackFrames()[0], "In the statement that called.");
            Assert.AreEqual(6, counted.RunOnFrom, "The six calls below came back to the same address, each in a deeper frame, and none was the step's end.");
            Assert.AreEqual(0, counted.OfDotNet, "No step of .NET's was armed.");
        }
        finally { session.Dispose(); }
    }

    // 400 calls deep, and each call passes four statements that have a breakpoint: 1,600 stops of the program, were they left there. From the
    // first of them on, the one breakpoint is where the stepped call returns to, which each call below passes once.
    [TestMethod]
    public void AStepOverADeepRecursion_StopsTheProgramOnceForEachCallBelow_AndEndsInItsOwnFrame()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), [IntegrationTargetPaths.SnapshotTargetDll(), "steps"],
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookSnapshotTarget");
        try
        {
            Counted counted = null!;
            session.StepByBreakpoints(step => counted = new Counted(step));
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            int call = session.SetBreakpointAtLine(source, Line("COUNTDOWN_CALL"));
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The outermost call is at its recursion.");
            session.RemoveBreakpoint(call);
            int depth = session.GetStackFrames().Count;

            session.StepOver();
            StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(120));

            Assert.AreEqual(StopReason.Step, stop?.Reason, "The step ends.");
            Assert.AreEqual(depth, session.GetStackFrames().Count, "In the frame it began in.");
            Assert.AreEqual($"Steps.Countdown @ Program.cs:{Line("COUNTDOWN_RETURN")}", session.GetStackFrames()[0], "At the next statement.");
            Assert.IsTrue(counted.RunOnFrom is >= 399 and <= 420, $"The program stopped once for each of the 399 calls below as it returned, and a few times more, not at each of their statements: {counted.RunOnFrom} times.");
            Assert.AreEqual(0, counted.OfDotNet, "No step of .NET's was armed.");
        }
        finally { session.Dispose(); }
    }

    // The same statements with .NET's step and with breakpoints: from the throw, through the finally of the method between, to the handler two calls up.
    [TestMethod]
    public void AStepOverAThrow_GoesWhereDotNetsStepGoes_ThroughTheFinallyToTheCallersHandler()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        var walks = new List<string>();
        foreach (bool made in (bool[])[false, true])
        {
            DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), [IntegrationTargetPaths.SnapshotTargetDll(), "steps-and-a-throw"],
                workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookSnapshotTarget");
            try
            {
                Counted counted = null!;
                if (made) session.StepByBreakpoints(step => counted = new Counted(step));
                else session.StepByRuntime();
                Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
                int thrown = session.SetBreakpointAtLine(source, Line("THROWS_HERE"));
                session.Resume();
                Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at the throw is hit.");
                session.RemoveBreakpoint(thrown);

                var stops = new List<string>();
                for (int step = 0; step < 12 && !stops.Contains($"Program.<Main>$ @ Program.cs:{Line("SLEEPS_BETWEEN_STEPS_HERE")}"); step++)
                {
                    session.StepOver();
                    Assert.AreEqual(StopReason.Step, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, $"Step {step} ends ({(made ? "made of breakpoints" : ".NET's")}), after {string.Join(", ", stops)}.");
                    stops.Add(session.GetStackFrames()[0]);
                }
                walks.Add(string.Join(", ", stops));
                if (made) Assert.AreEqual(0, counted.OfDotNet, "No step of .NET's was armed.");
            }
            finally { session.Dispose(); }
        }

        StringAssert.Contains(walks[0], $"Steps.Passes @ Program.cs:{Line("PASSES_FINALLY")}, ", "A step of .NET's goes through the finally on the way.");
        StringAssert.Contains(walks[0], $"Steps.Caught @ Program.cs:{Line("CAUGHT_HANDLER")}, ", "And through the handler two calls up.");
        Assert.AreEqual(walks[0], walks[1], "The steps made of breakpoints end where .NET's end, each one.");
    }

    // A step over an await whose task is not done leaves the method: its thread goes back to the caller, and the rest of the method runs later,
    // on another thread. The step ends in the caller with source, at the statement that called. .NET's step ends in the method the compiler
    // made to start the async one, which has no line (2026-12-29, .NET 11.0.1). Neither goes on to the statement after the await.
    // The target sets the awaited task done only after the method has returned to it, so the await is not done when it is reached. Until 2026-12-30
    // this test stepped over the await of a method that yields to the thread pool. On a busy machine that method had ended there before the await
    // was reached, and the step ended at the next statement, as it should (CI 52680369503, Linux x64).
    [TestMethod]
    public void AStepOverAnAwaitThatIsNotDone_EndsInTheCallerWithSource()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), [IntegrationTargetPaths.SnapshotTargetDll(), "awaits", "later"],
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookSnapshotTarget");
        try
        {
            session.StepByBreakpoints(step => step);
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            int start = session.SetBreakpointAtLine(source, Line("AWAITS_FIRST"));
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at the method's first line is hit.");
            session.RemoveBreakpoint(start);
            int thread = session.StoppedThreadId ?? 0;

            session.StepOver();
            Assert.AreEqual(StopReason.Step, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The step to the await ends.");
            StringAssert.EndsWith(session.GetStackFrames()[0], $".MoveNext @ Program.cs:{Line("AWAITS_AWAIT")}", "At the await.");

            session.StepOver();
            Assert.AreEqual(StopReason.Step, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The step over the await ends.");
            Assert.AreEqual($"Program.<Main>$ @ Program.cs:{Line("CALLS_AWAITS_HERE")}", session.GetStackFrames()[0], "In the caller with source, at the statement that called.");
            Assert.AreEqual(thread, session.StoppedThreadId, "On the thread it began on.");
        }
        finally { session.Dispose(); }
    }

    // Over an await whose task is done the method goes on, and the step ends at the statement after the await, as over any other statement.
    [TestMethod]
    public void AStepOverAnAwaitThatIsDone_EndsAtTheNextStatement()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), [IntegrationTargetPaths.SnapshotTargetDll(), "awaits", "done"],
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookSnapshotTarget");
        try
        {
            session.StepByBreakpoints(step => step);
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            int start = session.SetBreakpointAtLine(source, Line("AWAITS_FIRST"));
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at the method's first line is hit.");
            session.RemoveBreakpoint(start);
            int thread = session.StoppedThreadId ?? 0;

            session.StepOver();
            Assert.AreEqual(StopReason.Step, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The step to the await ends.");
            StringAssert.EndsWith(session.GetStackFrames()[0], $".MoveNext @ Program.cs:{Line("AWAITS_AWAIT")}", "At the await.");

            session.StepOver();
            Assert.AreEqual(StopReason.Step, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The step over the await ends.");
            StringAssert.EndsWith(session.GetStackFrames()[0], $".MoveNext @ Program.cs:{Line("AWAITS_AFTER")}", "At the statement after the await.");
            Assert.AreEqual(thread, session.StoppedThreadId, "On the thread it began on.");
        }
        finally { session.Dispose(); }
    }

    // The step's breakpoint and the user's at one statement are one stop, and the user's breakpoint names it.
    [TestMethod]
    public void AStepThatEndsOnTheUsersBreakpoint_IsThatBreakpointsStop_CountedOnce_AndTheNextStepMoves()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), [IntegrationTargetPaths.SnapshotTargetDll(), "steps"],
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookSnapshotTarget");
        try
        {
            session.StepByBreakpoints(step => step);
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

    // The log calls a getter, so the target runs while it is evaluated, and the step's own hit is queued behind the user's breakpoint's.
    [TestMethod]
    public void AStepThatEndsWhereTheUsersBreakpointDeclines_EndsThere_AndTheLogIsWrittenOnce()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        var events = new BoundedLogSink(256);
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), [IntegrationTargetPaths.SnapshotTargetDll(), "steps"],
            workingDirectory: null, sink: events, entryModule: "DrHookSnapshotTarget");
        try
        {
            session.StepByBreakpoints(step => step);
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, Line("BRANCHES_TEXT"));
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at the text is hit.");
            session.SetBreakpointAtLine(source, Line("BRANCHES_RETURN"), session.Compile(new BreakpointPolicySpec(LogMessage: "length {text.Length}", Suspend: SuspendPolicy.None)));

            session.StepOver();
            StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(20));

            Assert.AreEqual(StopReason.Step, stop?.Reason, "The breakpoint only logs, and the step ends.");
            Assert.AreEqual($"Steps.Branches @ Program.cs:{Line("BRANCHES_RETURN")}", session.GetStackFrames()[0], "At the breakpoint's line.");
            Assert.AreEqual("length 2", string.Join("; ", events.Drain().Records.Select(l => l.Message)), "The log is written once.");
            Assert.AreEqual("", string.Join("; ", session.TakePassedOverStops()), "Nothing is told as passed over.");
        }
        finally { session.Dispose(); }
    }

    // The second thread runs the stepped method all the time, and every statement it passes is a hit of the step's breakpoints. None may be a
    // stop, and there is no limit to them: no step of .NET's is there to end the step when they are taken away.
    [TestMethod, TestCategory("Proving")]
    public void WhileAnotherThreadRunsTheSteppedMethod_EveryStepEndsOnItsOwnThread()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        var anomalies = new BoundedAnomalySink(256);
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), [IntegrationTargetPaths.SnapshotTargetDll(), "steps-beside-a-thread"],
            workingDirectory: null, sink: anomalies, entryModule: "DrHookSnapshotTarget");
        try
        {
            Counted counted = null!;
            session.StepByBreakpoints(step => counted = new Counted(step));
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            int call = session.SetBreakpointAtLine(source, Line("CALLS_BRANCHES_HERE"));
            session.Resume();
            StopInfo? atTheCall = session.WaitForStop(TimeSpan.FromSeconds(20)) ?? session.LookForAThreadAtNoInstruction();
            if (atTheCall?.ThreadAtNoInstruction is { } beforeTheCall) Assert.Inconclusive($"{KnownCause.Words} (finding 180): the target can neither halt nor end. {beforeTheCall.Says}");
            Assert.AreEqual(StopReason.Breakpoint, atTheCall?.Reason, $"The main thread is at the call. {atTheCall?.Detail}");
            if (atTheCall!.Detail is not null) Assert.Inconclusive($"{KnownCause.Words} (finding 179): a hit was told after its thread had run on, so there is no place to step from: {atTheCall.Detail}");
            int main = session.StoppedThreadId ?? 0;
            session.RemoveBreakpoint(call);
            int first = session.SetBreakpointAtLine(source, Line("BRANCHES_1"), session.Compile(new BreakpointPolicySpec(Condition: "whose == 2")));
            session.Resume();
            StopInfo? inTheMethod = session.WaitForStop(TimeSpan.FromSeconds(20)) ?? session.LookForAThreadAtNoInstruction();
            if (inTheMethod?.ThreadAtNoInstruction is { } beforeTheMethod) Assert.Inconclusive($"{KnownCause.Words} (finding 180): the target can neither halt nor end. {beforeTheMethod.Says}");
            Assert.AreEqual(StopReason.Breakpoint, inTheMethod?.Reason, $"The main thread is in the method. {inTheMethod?.Detail}");
            if (inTheMethod!.Detail is not null) Assert.Inconclusive($"{KnownCause.Words} (finding 179): a hit was told after its thread had run on, so there is no place to step from: {inTheMethod.Detail}");
            session.RemoveBreakpoint(first);

            var lines = new List<int>();
            int runOnFrom = 0;
            for (int step = 0; step < 20; step++)
            {
                session.StepOver();
                StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(20)) ?? session.LookForAThreadAtNoInstruction();
                if (stop?.ThreadAtNoInstruction is { } atTheStep) Assert.Inconclusive($"{KnownCause.Words} (finding 180): the target can neither halt nor end. {atTheStep.Says}");
                if (stop is { Reason: StopReason.Step or StopReason.Breakpoint, Detail: not null }) Assert.Inconclusive($"{KnownCause.Words} (finding 179): step {step}, a hit was told after its thread had run on: {stop.Detail}");
                if (stop is null)
                {
                    session.Pause();
                    // One look can come between two of the thread's exceptions, so a target that does not halt for the pause either is looked at once more.
                    StopInfo? paused = session.WaitForStop(TimeSpan.FromSeconds(20)) ?? session.LookForAThreadAtNoInstruction();
                    if (paused?.ThreadAtNoInstruction is { } afterThePause) Assert.Inconclusive($"{KnownCause.Words} (finding 180): the target can neither halt nor end. {afterThePause.Says}");
                    string stands = paused is { Reason: StopReason.Pause }
                        ? string.Join(" || ", session.GetThreads().Threads.Select(t => $"{t.Id} {t.Name}: {string.Join(" < ", t.Frames.Take(6).Select(f => f.Display))}"))
                        : $"no halt for a pause in 20 s, and no thread read at no instruction: {paused?.Reason.ToString() ?? "no stop"} {paused?.Detail}";
                    Assert.Fail($"step {step} told no end in 20 s, after the lines {string.Join(" ", lines)}; {counted.RunOnFrom} hits were run on from. Anomalies: {string.Join("; ", anomalies.Peek().Anomalies.Select(a => $"{a.Kind} at {a.Operation}: {a.Observed}"))}. The threads: {stands}");
                }
                if (stop.Reason != StopReason.Step)
                    Assert.Fail($"step {step} ended as {stop.Reason} {stop.Detail} on thread {session.StoppedThreadId}, and the stepped thread is {main}, "
                        + $"{(stop.EndsSession ? "and the session is over" : $"in {string.Join(" < ", session.GetStackFrames())}")}, after the lines {string.Join(" ", lines)}; {counted.RunOnFrom} hits were run on from. Anomalies: {string.Join("; ", anomalies.Peek().Anomalies.Select(a => $"{a.Kind} at {a.Operation}: {a.Observed}"))}");
                Assert.AreEqual(main, session.StoppedThreadId, $"Step {step} ends on the thread it began on.");
                // A step ends at a statement, which has a line. Where one did not (Linux x64, .NET 11, 2026-12-30) the test had only said "0": now it says where the thread stood.
                int? line = session.GetStackFrameLocations()[0].Line;
                Assert.IsNotNull(line, $"Step {step} ends at a statement with a line. It ended in {string.Join(" < ", session.GetStackFrames())}, after the lines {string.Join(" ", lines)}; "
                    + $"{counted.Made} steps made of breakpoints, {counted.OfDotNet} of .NET's. Anomalies: {string.Join("; ", anomalies.Peek().Anomalies.Select(a => $"{a.Kind} at {a.Operation}: {a.Observed}"))}");
                lines.Add(line.Value);
                runOnFrom += counted.RunOnFrom;
            }
            Assert.AreEqual(1, lines.Count(l => l == Line("BRANCHES_THEN")), $"The steps have gone through the loop's second turn, once: {string.Join(" ", lines)}");
            Assert.IsTrue(runOnFrom > 0, "The other thread's hits were run on from.");
            Assert.AreEqual(0, counted.OfDotNet, "No step of .NET's was armed.");
            Assert.AreEqual("", string.Join("; ", anomalies.Drain().Anomalies.Where(a => a.Kind == AnomalyKind.HitAwayFromItsBreakpoint).Select(a => $"{a.Operation}: {a.Observed}")),
                "Every hit that was told found its thread at the breakpoint.");
        }
        finally { session.Dispose(); }
        Assert.IsNull(session.DetachRefused, "The detach is not refused.");
    }

    // Four other threads throw and catch all the time, and each exception is three stops of the whole program that are told to nobody. The step's
    // breakpoints stay set through them. Taken away at each and set again, one step in eight ended a statement late: the stepped thread was at
    // its breakpoint when it went, and passed it without a hit (probe 177).
    [TestMethod, TestCategory("Proving")]
    public void WhileOtherThreadsMakeStopsThatAreToldToNobody_EveryStepEndsAtTheNextStatement()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        var anomalies = new BoundedAnomalySink(256);
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), [IntegrationTargetPaths.SnapshotTargetDll(), "steps-beside-throwers"],
            workingDirectory: null, sink: anomalies, entryModule: "DrHookSnapshotTarget");
        try
        {
            Counted counted = null!;
            session.StepByBreakpoints(step => counted = new Counted(step));
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, Line("BRANCHES_1"));
            int test = Line("BRANCHES_IF"), brace = test - 1, loop = test - 2;
            int[] odd = [test, Line("BRANCHES_THEN"), Line("BRANCHES_THEN") + 3, loop], even = [test, Line("BRANCHES_ELSE"), Line("BRANCHES_ELSE") + 1, loop];
            int[] expected = [loop, loop, brace, .. even, loop, brace, .. odd, loop, brace, .. even, loop, Line("BRANCHES_TEXT"), Line("BRANCHES_RETURN")];

            for (int walk = 0; walk < 3; walk++)
            {
                session.Resume();
                StopInfo? atTheStart = session.WaitForStop(TimeSpan.FromSeconds(20)) ?? session.LookForAThreadAtNoInstruction();
                if (atTheStart?.ThreadAtNoInstruction is { } beforeTheStart) Assert.Inconclusive($"{KnownCause.Words} (finding 180): the target can neither halt nor end. {beforeTheStart.Says}");
                Assert.AreEqual(StopReason.Breakpoint, atTheStart?.Reason, $"Walk {walk}: the breakpoint at the first line is hit. {atTheStart?.Detail}");
                if (atTheStart!.Detail is not null) Assert.Inconclusive($"{KnownCause.Words} (finding 179): a hit was told after its thread had run on, so there is no place to step from: {atTheStart.Detail}");
                int thread = session.StoppedThreadId ?? 0;
                var lines = new List<int>();
                for (int step = 0; step < expected.Length; step++)
                {
                    session.StepOver();
                    StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(20)) ?? session.LookForAThreadAtNoInstruction();
                    if (stop?.ThreadAtNoInstruction is { } atTheStep) Assert.Inconclusive($"{KnownCause.Words} (finding 180): the target can neither halt nor end. {atTheStep.Says}");
                    if (stop is { Reason: StopReason.Step or StopReason.Breakpoint, Detail: not null }) Assert.Inconclusive($"{KnownCause.Words} (finding 179): walk {walk}, step {step}, a hit was told after its thread had run on: {stop.Detail}");
                    if (stop is null)
                    {
                        session.Pause();
                        // One look can come between two of the thread's exceptions, so a target that does not halt for the pause either is looked at once more.
                        StopInfo? paused = session.WaitForStop(TimeSpan.FromSeconds(20)) ?? session.LookForAThreadAtNoInstruction();
                        if (paused?.ThreadAtNoInstruction is { } afterThePause) Assert.Inconclusive($"{KnownCause.Words} (finding 180): the target can neither halt nor end. {afterThePause.Says}");
                        string stands = paused is { Reason: StopReason.Pause }
                            ? string.Join(" || ", session.GetThreads().Threads.Select(t => $"{t.Id} {t.Name}: {string.Join(" < ", t.Frames.Take(6).Select(f => f.Display))}"))
                            : $"no halt for a pause in 20 s, and no thread read at no instruction: {paused?.Reason.ToString() ?? "no stop"} {paused?.Detail}";
                        Assert.Fail($"walk {walk}, step {step} told no end in 20 s, after the lines {string.Join(" ", lines)}; {counted.RunOnFrom} hits were run on from. Anomalies: {string.Join("; ", anomalies.Peek().Anomalies.Select(a => $"{a.Kind} at {a.Operation}: {a.Observed}"))}. The threads: {stands}");
                    }
                    if (stop.Reason != StopReason.Step)
                        Assert.Fail($"walk {walk}, step {step} ended as {stop.Reason} {stop.Detail} on thread {session.StoppedThreadId}, and the stepped thread is {thread}, "
                            + $"{(stop.EndsSession ? "and the session is over" : $"in {string.Join(" < ", session.GetStackFrames())}")}, after the lines {string.Join(" ", lines)}; {counted.RunOnFrom} hits were run on from. Anomalies: {string.Join("; ", anomalies.Peek().Anomalies.Select(a => $"{a.Kind} at {a.Operation}: {a.Observed}"))}");
                    // A step ends at a statement, which has a line. Where one did not (Linux x64, .NET 11, 2026-12-30) the test had only said "0": now it says where the thread stood.
                    int? line = session.GetStackFrameLocations()[0].Line;
                    Assert.IsNotNull(line, $"Walk {walk}, step {step} ends at a statement with a line. It ended in {string.Join(" < ", session.GetStackFrames())}, after the lines {string.Join(" ", lines)}; "
                        + $"{counted.Made} steps made of breakpoints, {counted.OfDotNet} of .NET's. Anomalies: {string.Join("; ", anomalies.Peek().Anomalies.Select(a => $"{a.Kind} at {a.Operation}: {a.Observed}"))}");
                    lines.Add(line.Value);
                }
                Assert.AreEqual(string.Join(" ", expected), string.Join(" ", lines), $"Walk {walk}: the steps go through every statement, in order. Anomalies: {string.Join("; ", anomalies.Peek().Anomalies.Select(a => $"{a.Kind} at {a.Operation}: {a.Observed}"))}");
            }
            Assert.AreEqual(0, counted.OfDotNet, "No step of .NET's was armed.");
            Assert.AreEqual("", string.Join("; ", anomalies.Drain().Anomalies.Where(a => a.Kind == AnomalyKind.HitAwayFromItsBreakpoint).Select(a => $"{a.Operation}: {a.Observed}")),
                "Every hit that was told found its thread at the breakpoint.");
        }
        finally { session.Dispose(); }
    }

    // The target sleeps inside the step, and the step's breakpoints stand at the statements after it.
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ASessionEndedOrPausedWhileAStepRuns_LeavesNoBreakpointBehind(bool pauseFirst)
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        var anomalies = new BoundedAnomalySink(256);
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), [IntegrationTargetPaths.SnapshotTargetDll(), "steps"],
            workingDirectory: null, sink: anomalies, entryModule: "DrHookSnapshotTarget");
        try
        {
            session.StepByBreakpoints(step => step);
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
                // time: room for a fault to show, a stop at a breakpoint the step left behind; the target reaches the next statement 20 ms after the continue
                Assert.IsNull(session.WaitForStop(TimeSpan.FromSeconds(1)), "The continue gave the step up: none of its breakpoints stops the target.");
            }
        }
        finally { session.Dispose(); }

        Assert.AreEqual("", string.Join("; ", anomalies.Drain().Anomalies.Where(a => a.Kind != AnomalyKind.LaunchRepeated).Select(a => $"{a.Kind} {a.Operation}: {a.Observed}")), "The session ends with no anomaly.");
        Assert.IsNull(session.DetachRefused, "The detach is not refused.");
        Assert.IsNotNull(session.TargetExitWithin(TimeSpan.FromSeconds(10)), "The target ends on its exit request.");
    }

    // A step into has a breakpoint at the first statement of every method with source: the stepped thread's hit there is its end.
    [TestMethod]
    public void AStepInto_EndsAtTheCalledMethodsFirstStatement_AndNoStepOfDotNetsIsArmed()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), [IntegrationTargetPaths.SnapshotTargetDll(), "steps"],
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookSnapshotTarget");
        try
        {
            Counted counted = null!;
            session.StepByBreakpoints(step => counted = new Counted(step));
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, Line("CALLS_BRANCHES_HERE"));
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at the call is hit.");

            session.StepInto();

            Assert.AreEqual(StopReason.Step, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The step into ends.");
            StringAssert.StartsWith(session.GetStackFrames()[0], "Steps.Branches @ Program.cs:", "In the called method.");
            Assert.AreEqual((1, 0), (counted.Made, counted.OfDotNet), "It was made of breakpoints, and no step of .NET's was armed.");
        }
        finally { session.Dispose(); }
    }

    // A method that reads its parameter in a lambda begins with code of the compiler's, which has no line: the object that holds the
    // parameter is made before the opening brace. .NET's step into ends in that code, and goes on to the method's first statement, where the
    // step made of breakpoints ends. The steps after it go on from there.
    [TestMethod]
    [DataRow(false, DisplayName = ".NET's step")]
    [DataRow(true, DisplayName = "the step made of breakpoints")]
    public void AStepIntoAMethodThatBeginsWithCodeOfTheCompilers_EndsAtItsFirstStatement(bool made)
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        var anomalies = new BoundedAnomalySink(256);
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), [IntegrationTargetPaths.SnapshotTargetDll(), "step-into-a-capture"],
            workingDirectory: null, sink: anomalies, entryModule: "DrHookSnapshotTarget");
        try
        {
            if (made) session.StepByBreakpoints(step => step);
            else session.StepByRuntime();
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, Line("CALLS_CAPTURES_HERE"));
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at the call is hit.");
            int thread = session.StoppedThreadId ?? 0;

            session.StepInto();
            Assert.AreEqual(StopReason.Step, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The step into ends.");
            FrameLocation first = session.GetStackFrameLocations()[0];
            Assert.AreEqual((source, Line("CAPTURES_BEGINS")), (first.File, first.Line), $"At the method's first statement, its opening brace: {session.GetStackFrames()[0]}.");
            Assert.AreEqual(thread, session.StoppedThreadId, "On the thread it began on.");

            session.StepOver();
            Assert.AreEqual(StopReason.Step, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The step over ends.");
            Assert.AreEqual(Line("CAPTURES_1"), session.GetStackFrameLocations()[0].Line, "At the statement that makes the lambda.");

            session.StepOver();
            Assert.AreEqual(StopReason.Step, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The second step over ends.");
            Assert.AreEqual(Line("CAPTURES_RETURN"), session.GetStackFrameLocations()[0].Line, "At the statement that calls the lambda.");
        }
        finally { session.Dispose(); }

        Assert.AreEqual("", string.Join("; ", anomalies.Drain().Anomalies.Where(a => a.Kind != AnomalyKind.LaunchRepeated).Select(a => $"{a.Kind} {a.Operation}: {a.Observed}")), "The session ends with no anomaly.");
    }

    // A module that loads while a step into is under way has ways in too: the statement stepped from loads another program of the user's
    // and calls its entry point. .NET's step ends at that program's first statement, and so does the one made of breakpoints.
    [TestMethod]
    [DataRow(false, DisplayName = ".NET's step")]
    [DataRow(true, DisplayName = "the step made of breakpoints")]
    public void AStepIntoAModuleThatLoadsDuringTheStep_EndsAtItsFirstStatement(bool made)
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        string[] late = File.ReadAllLines(IntegrationTargetPaths.FlawedTargetSource());
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), [IntegrationTargetPaths.SnapshotTargetDll(), "step-into-a-late-module", IntegrationTargetPaths.FlawedTargetDll()],
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookSnapshotTarget");
        try
        {
            if (made) session.StepByBreakpoints(step => step);
            else session.StepByRuntime();
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, Line("LOADS_AND_CALLS_HERE"));
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at the statement that loads and calls is hit.");

            session.StepInto();

            Assert.AreEqual(StopReason.Step, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The step into ends.");
            FrameLocation top = session.GetStackFrameLocations()[0];
            Assert.AreEqual((IntegrationTargetPaths.FlawedTargetSource(), Array.FindIndex(late, l => l.EndsWith("// BEGINS_HERE", StringComparison.Ordinal)) + 1), (top.File, top.Line),
                $"At the first statement of the program whose module loaded during the step: {session.GetStackFrames()[0]}.");
        }
        finally { session.Dispose(); }
    }

    // While a step into is under way, every method of the program's that another thread goes into is a hit of one of its breakpoints. The
    // statement stepped from asks another thread for a call and waits for it, so the hit comes before the statement ends, every time.
    [TestMethod]
    public void WhileAStepIntoIsUnderWay_AMethodAnotherThreadGoesInto_IsRunOnFrom()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), [IntegrationTargetPaths.SnapshotTargetDll(), "step-beside-a-call"],
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookSnapshotTarget");
        try
        {
            Counted counted = null!;
            session.StepByBreakpoints(step => counted = new Counted(step));
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, Line("ANOTHER_THREAD_CALLS_HERE"));

            for (int round = 0; round < 5; round++)
            {
                session.Resume();
                Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, $"Round {round}: the breakpoint at the statement is hit.");
                int thread = session.StoppedThreadId ?? 0;

                session.StepInto();
                StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(20));

                Assert.AreEqual(StopReason.Step, stop?.Reason, $"Round {round}: the step ends.");
                Assert.AreEqual(thread, session.StoppedThreadId, $"Round {round}: on the thread it began on.");
                Assert.AreEqual(Line("AFTER_THE_OTHER_THREADS_CALL"), session.GetStackFrameLocations()[0].Line, $"Round {round}: at the next statement.");
                Assert.IsTrue(counted.RunOnFrom >= 1, $"Round {round}: the other thread's hit in the method it went into was run on from.");
            }
            Assert.AreEqual(0, counted.OfDotNet, "No step of .NET's was armed.");
        }
        finally { session.Dispose(); }
    }

    // Four other threads call three methods each, all the time, and throw: hits of the step's breakpoints at any moment, and stops of the
    // whole program that are told to nobody.
    [TestMethod, TestCategory("Proving")]
    public void AStepIntoBesideThreadsThatCallMethods_EndsOnItsOwnThread_InTheMethodItsOwnThreadCalls()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        var anomalies = new BoundedAnomalySink(256);
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), [IntegrationTargetPaths.SnapshotTargetDll(), "steps-beside-throwers"],
            workingDirectory: null, sink: anomalies, entryModule: "DrHookSnapshotTarget");
        try
        {
            Counted counted = null!;
            session.StepByBreakpoints(step => counted = new Counted(step));
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, Line("CALLS_BRANCHES_HERE"));
            int test = Line("BRANCHES_IF"), brace = test - 1, loop = test - 2;
            int[] odd = [test, Line("BRANCHES_THEN"), Line("BRANCHES_THEN") + 3, loop], even = [test, Line("BRANCHES_ELSE"), Line("BRANCHES_ELSE") + 1, loop];
            // A method's first statement is its opening brace.
            int[] expected = [Line("BRANCHES_1") - 1, Line("BRANCHES_1"), loop, loop, brace, .. even, loop, brace, .. odd, loop, brace, .. even, loop, Line("BRANCHES_TEXT"), Line("BRANCHES_RETURN"),
                Line("BRANCHES_RETURN") + 1, Line("CALLS_BRANCHES_HERE"), Line("CALLS_COUNTDOWN_HERE"), Line("COUNTDOWN_IF") - 1];

            for (int walk = 0; walk < 2; walk++)
            {
                session.Resume();
                StopInfo? atTheStart = session.WaitForStop(TimeSpan.FromSeconds(20)) ?? session.LookForAThreadAtNoInstruction();
                if (atTheStart?.ThreadAtNoInstruction is { } beforeTheStart) Assert.Inconclusive($"{KnownCause.Words} (finding 180): the target can neither halt nor end. {beforeTheStart.Says}");
                Assert.AreEqual(StopReason.Breakpoint, atTheStart?.Reason, $"Walk {walk}: the breakpoint at the call is hit. {atTheStart?.Detail}");
                if (atTheStart!.Detail is not null) Assert.Inconclusive($"{KnownCause.Words} (finding 179): a hit was told after its thread had run on, so there is no place to step from: {atTheStart.Detail}");
                int thread = session.StoppedThreadId ?? 0;
                var lines = new List<int>();
                for (int step = 0; step < expected.Length; step++)
                {
                    session.StepInto();
                    StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(20)) ?? session.LookForAThreadAtNoInstruction();
                    if (stop?.ThreadAtNoInstruction is { } atTheStep) Assert.Inconclusive($"{KnownCause.Words} (finding 180): the target can neither halt nor end. {atTheStep.Says}");
                    if (stop is { Reason: StopReason.Step or StopReason.Breakpoint, Detail: not null }) Assert.Inconclusive($"{KnownCause.Words} (finding 179): walk {walk}, step {step}, a hit was told after its thread had run on: {stop.Detail}");
                    if (stop is null)
                    {
                        session.Pause();
                        // One look can come between two of the thread's exceptions, so a target that does not halt for the pause either is looked at once more.
                        StopInfo? paused = session.WaitForStop(TimeSpan.FromSeconds(20)) ?? session.LookForAThreadAtNoInstruction();
                        if (paused?.ThreadAtNoInstruction is { } afterThePause) Assert.Inconclusive($"{KnownCause.Words} (finding 180): the target can neither halt nor end. {afterThePause.Says}");
                        string stands = paused is { Reason: StopReason.Pause }
                            ? string.Join(" || ", session.GetThreads().Threads.Select(t => $"{t.Id} {t.Name}: {string.Join(" < ", t.Frames.Take(6).Select(f => f.Display))}"))
                            : $"no halt for a pause in 20 s, and no thread read at no instruction: {paused?.Reason.ToString() ?? "no stop"} {paused?.Detail}";
                        Assert.Fail($"walk {walk}, step {step} told no end in 20 s, after the lines {string.Join(" ", lines)}; {counted.RunOnFrom} hits were run on from. Anomalies: {string.Join("; ", anomalies.Peek().Anomalies.Select(a => $"{a.Kind} at {a.Operation}: {a.Observed}"))}. The threads: {stands}");
                    }
                    if (stop.Reason != StopReason.Step)
                        Assert.Fail($"walk {walk}, step {step} ended as {stop.Reason} {stop.Detail} on thread {session.StoppedThreadId}, and the stepped thread is {thread}, "
                            + $"{(stop.EndsSession ? "and the session is over" : $"in {string.Join(" < ", session.GetStackFrames())}")}, after the lines {string.Join(" ", lines)}; {counted.RunOnFrom} hits were run on from. Anomalies: {string.Join("; ", anomalies.Peek().Anomalies.Select(a => $"{a.Kind} at {a.Operation}: {a.Observed}"))}");
                    Assert.AreEqual(thread, session.StoppedThreadId, $"Walk {walk}, step {step} ends on the thread it began on.");
                    // A step ends at a statement, which has a line. Where one did not (Linux x64, .NET 11, 2026-12-30) the test had only said "0": now it says where the thread stood.
                    int? line = session.GetStackFrameLocations()[0].Line;
                    Assert.IsNotNull(line, $"Walk {walk}, step {step} ends at a statement with a line. It ended in {string.Join(" < ", session.GetStackFrames())}, after the lines {string.Join(" ", lines)}; "
                        + $"{counted.Made} steps made of breakpoints, {counted.OfDotNet} of .NET's. Anomalies: {string.Join("; ", anomalies.Peek().Anomalies.Select(a => $"{a.Kind} at {a.Operation}: {a.Observed}"))}");
                    lines.Add(line.Value);
                }
                Assert.AreEqual(string.Join(" ", expected), string.Join(" ", lines), $"Walk {walk}: into Branches, through it, back, and into Countdown. Anomalies: {string.Join("; ", anomalies.Peek().Anomalies.Select(a => $"{a.Kind} at {a.Operation}: {a.Observed}"))}");
            }
            Assert.AreEqual(0, counted.OfDotNet, "No step of .NET's was armed.");
            Assert.AreEqual("", string.Join("; ", anomalies.Drain().Anomalies.Where(a => a.Kind == AnomalyKind.HitAwayFromItsBreakpoint).Select(a => $"{a.Operation}: {a.Observed}")),
                "Every hit that was told found its thread at the breakpoint.");
        }
        finally { session.Dispose(); }
    }

    // The user's breakpoint at the called method's first statement, its opening brace, has a condition that runs a getter of the program's
    // own, on the stepped thread. The step's hit there comes first and takes its breakpoints away, so the getter runs past none.
    [TestMethod]
    public void AStepIntoAMethodWhoseBreakpointRunsCodeForItsCondition_EndsInThatMethod_NotInTheCodeTheConditionRan()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), [IntegrationTargetPaths.SnapshotTargetDll(), "steps"],
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookSnapshotTarget");
        try
        {
            session.StepByBreakpoints(step => step);
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            int call = session.SetBreakpointAtLine(source, Line("ASKS_CALL"));
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at the call is hit.");
            session.RemoveBreakpoint(call);
            int asks = session.SetBreakpointAtLine(source, Line("ANSWERS_FIRST") - 1, session.Compile(new BreakpointPolicySpec(Condition: "asked.N == -1")));

            session.StepInto();
            StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(20));

            Assert.AreEqual(StopReason.Step, stop?.Reason, $"The step into ends, and the breakpoint there declines. {stop?.Detail}");
            Assert.AreEqual($"Steps.Answers @ Program.cs:{Line("ANSWERS_FIRST") - 1}", session.GetStackFrames()[0], "At the called method's first statement.");
            Assert.AreEqual(1, session.CaptureState(stop, new BoundedConsoleSink(1).Peek(), new BoundedLogSink(1).Peek(), new BoundedAnomalySink(1).Peek()).Breakpoints.Single(b => b.Info.Id == asks).HitCount, "Its breakpoint was hit, and its condition asked.");
        }
        finally { session.Dispose(); }
    }

    // The library calls the lambda again, in the frame the step began in: that is not a way in, and the step is still under way when the
    // user's breakpoint there runs a getter of the program's own for its condition, on the stepped thread. The getter's first statement has
    // one of the step's breakpoints, and code that runs for an evaluation is none of the step's.
    [TestMethod]
    public void WhileAStepIntoIsUnderWay_CodeThatRunsForACondition_IsNotSteppedInto()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), [IntegrationTargetPaths.SnapshotTargetDll(), "steps"],
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookSnapshotTarget");
        try
        {
            session.StepByBreakpoints(step => step);
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            int first = session.SetBreakpointAtLine(source, Line("ASKS_EACH"));
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The lambda's first call is at its statement.");
            session.RemoveBreakpoint(first);
            int asks = session.SetBreakpointAtLine(source, Line("ASKS_EACH"), session.Compile(new BreakpointPolicySpec(Condition: "asked.N == -1")));

            session.StepInto();
            StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(20));

            Assert.AreEqual(StopReason.Step, stop?.Reason, $"The step ends. {stop?.Detail}");
            Assert.AreEqual($"Steps.AsksEach @ Program.cs:{Line("ASKS_EACH_CALL")}", session.GetStackFrames()[0], "In the method that called the library, when the library returns.");
            Assert.AreEqual(2, session.CaptureState(stop, new BoundedConsoleSink(1).Peek(), new BoundedLogSink(1).Peek(), new BoundedAnomalySink(1).Peek()).Breakpoints.Single(b => b.Info.Id == asks).HitCount, "The breakpoint was hit at the two calls after, and its condition asked at each.");
        }
        finally { session.Dispose(); }
    }

    // The library calls the lambda, and the iterator's body is run by the library's ToList: neither is called by the statement stepped from.
    [TestMethod]
    public void AStepIntoACallTheLibraryMakes_EndsInTheLambda_AndInTheIteratorsBody()
    {
        string source = Path.Combine(Path.GetDirectoryName(IntegrationTargetPaths.SnapshotTargetSource())!, "Written.cs");
        string[] written = File.ReadAllLines(source);
        int counts = Array.FindIndex(written, l => l.Contains("int first = numbers.Count(n =>", StringComparison.Ordinal)) + 1;
        int lists = Array.FindIndex(written, l => l.Contains("shop.Evens(4).ToList();", StringComparison.Ordinal)) + 1;
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), [IntegrationTargetPaths.SnapshotTargetDll(), "as-written"],
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookSnapshotTarget");
        try
        {
            Counted counted = null!;
            session.StepByBreakpoints(step => counted = new Counted(step));
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, counts);
            session.SetBreakpointAtLine(source, lists);
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at the statement with the lambda is hit.");

            session.StepInto();
            Assert.AreEqual(StopReason.Step, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The step into the Count ends.");
            string lambda = session.GetStackFrames()[0];
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at the statement with the iterator is hit.");
            session.StepInto();
            Assert.AreEqual(StopReason.Step, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The step into the ToList ends.");
            string iterator = session.GetStackFrames()[0];

            StringAssert.Contains(lambda, "<Over>b__", "In the lambda.");
            StringAssert.EndsWith(lambda, $"Written.cs:{counts + 1}", "At its statement.");
            StringAssert.Contains(iterator, "<Evens>d__", "In the iterator's body.");
            StringAssert.Contains(iterator, "MoveNext @ Written.cs:", "At a statement of it.");
            Assert.AreEqual(0, counted.OfDotNet, "No step of .NET's was armed.");
        }
        finally { session.Dispose(); }
    }
}
