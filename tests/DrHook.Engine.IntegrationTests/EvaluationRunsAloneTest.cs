// Layer 1 — INTEGRATION TESTS for ADR-023: an evaluation runs alone, and what stops meanwhile has its turn.
//
// A condition, a log message or an expansion can call code of the target, and the target has to run for that. An evaluation is the debugger's
// question and no part of the target's own flow: so the target's other threads stand still while it runs, and a thread that had come to a stop
// of its own keeps that stop and has its turn when the evaluation is over. Where the evaluated code needs another thread the others run, and
// the session says so.
//
// The flawed target (DrHook.Engine.IntegrationTargets.Flawed), started with `laps`, has threads that all pass one line, lap after lap:
//   a condition that calls a getter judges every hit of every thread, and nothing is passed over or let run;
//   a condition that waits for a task judges every hit too, and the session tells that the other threads ran for it;
//   a step on one thread, while the others come to a breakpoint whose condition calls a getter, ends at its next statement on its own thread.
// Until ADR-023 every thread ran during an evaluation and its stop was passed over: such a condition judged about 1 hit in 5, and the step ended
// where its thread had run on to (finding 176).
//
// .NET can pass a thread over when it halts the target, and tell its hit after it has run on (finding 179): such a hit is a stop with a detail,
// its condition not evaluated. It is rare, and it is none of what is asked here: the tests count it and go on.
//
// On Windows arm64 .NET's own pass over a breakpoint can leave a thread running where there is no instruction, and the target can then neither
// halt nor end (finding 180). In these tests eight threads pass one breakpoint, 200 to 3,200 times, so they are the ones that meet it. It is not DrHook's to mend,
// and the session names it: when a halt for an evaluation is not answered the loss carries the thread, and when no stop comes the test asks the
// session to look. A test that is told of that thread ends as inconclusive, with the cause in its message. Nothing else ends so: no stop with
// no such thread, and a loss by any other cause, fail as they did. The message begins with KnownCause.Words, by which a run's inconclusive
// tests of this kind are counted apart from those that a platform does not have.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Engine;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class EvaluationRunsAloneTest
{
    [TestMethod, TestCategory("Proving")]
    public void AConditionThatCallsAGetter_JudgesEveryHitOfEveryThread_AndNothingElseRuns()
    {
        string source = IntegrationTargetPaths.FlawedTargetSource();
        int here = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// LAP_HERE", StringComparison.Ordinal)) + 1;
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { IntegrationTargetPaths.FlawedTargetDll(), "laps", "8", "25" },
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookFlawedTarget");
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            // True once for each thread, and to know it the getter runs at every hit.
            int breakpoint = session.SetBreakpointAtLine(source, here, session.Compile(new BreakpointPolicySpec(Condition: "work.Number >= 0 && lap == 7")));
            var stoppedFor = new List<string>();
            var passedOver = new List<string>();
            var othersRan = new List<string>();
            int toldLate = 0;
            while (true)
            {
                session.Resume();
                StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(30)) ?? session.LookForAThreadAtNoInstruction();
                if (stop?.ThreadAtNoInstruction is { } thread) Assert.Inconclusive($"{KnownCause.Words} (finding 180): the target can neither halt nor end. {thread.Says}");
                passedOver.AddRange(session.TakePassedOverStops());
                othersRan.AddRange(session.TakeOthersRan());
                Assert.IsNotNull(stop, $"A stop or the target's end comes; stopped so far for the threads {string.Join(",", stoppedFor)}.");
                if (stop.EndsSession) break;
                Assert.AreEqual(StopReason.Breakpoint, stop.Reason, $"The stops are the breakpoint's. {stop.Detail}");
                if (stop.Detail is not null) { toldLate++; continue; }
                stoppedFor.Add(session.GetArguments().First(a => a.Name == "which").RawValue!.ToString()!);
            }
            // A hit told after its thread had run on is counted as a hit too, and is a stop that says so (probe 180's way `getter`: 1,200 hits and passes with one such stop).
            Assert.AreEqual(200, session.GetBreakpointHits(breakpoint),
                $"Each of the 8 threads' 25 hits was judged. Passed over: {string.Join(" | ", passedOver)}. Others ran: {string.Join(" | ", othersRan)}");
            Assert.IsTrue(stoppedFor.Distinct().Count() == stoppedFor.Count && stoppedFor.Count >= 8 - toldLate && stoppedFor.Count <= 8,
                $"The condition was true once for each thread, and stopped for it: {string.Join(",", stoppedFor)}; {toldLate} hits were told after their thread had run on.");
            Assert.AreEqual(0, passedOver.Count, $"No stop was passed over: {string.Join(" | ", passedOver)}");
            // The getter waits for no thread, and .NET tells of no wait. On a machine that does not let an evaluation end in its 200 ms alone the others run then, and the
            // session says so: the 200 ms say only that no answer came (GitHub's macOS x64 runner, Build and test 52976365835: 1 of 200 evaluations, beside Mercury's
            // tests). Every hit is judged all the same, for a thread that comes to the breakpoint meanwhile keeps its stop.
            Assert.IsTrue(othersRan.All(told => told.StartsWith("work.Number: the other threads ran, for it had not ended alone in 200 ms", StringComparison.Ordinal)),
                $"A getter that needs no other thread runs alone, or the session says that its time alone went by: {string.Join(" | ", othersRan)}");
        }
        finally { session.Dispose(); }
    }

    [TestMethod, TestCategory("Proving")]
    public void AConditionThatWaitsForATask_JudgesEveryHit_AndTheSessionTellsThatTheOthersRan()
    {
        string source = IntegrationTargetPaths.FlawedTargetSource();
        int here = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// LAP_HERE", StringComparison.Ordinal)) + 1;
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { IntegrationTargetPaths.FlawedTargetDll(), "laps", "8", "25" },
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookFlawedTarget");
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            // The getter starts a task and waits for it: it needs a thread of the pool, and .NET tells a debugger of that wait.
            int breakpoint = session.SetBreakpointAtLine(source, here, session.Compile(new BreakpointPolicySpec(Condition: "work.FromATask == 1 && lap == 7")));
            var stoppedFor = new List<string>();
            var passedOver = new List<string>();
            var othersRan = new List<string>();
            int toldLate = 0;
            while (true)
            {
                session.Resume();
                StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(60)) ?? session.LookForAThreadAtNoInstruction();
                if (stop?.ThreadAtNoInstruction is { } thread) Assert.Inconclusive($"{KnownCause.Words} (finding 180): the target can neither halt nor end. {thread.Says}");
                passedOver.AddRange(session.TakePassedOverStops());
                othersRan.AddRange(session.TakeOthersRan());
                Assert.IsNotNull(stop, $"A stop or the target's end comes; stopped so far for the threads {string.Join(",", stoppedFor)}.");
                if (stop.EndsSession) break;
                Assert.AreEqual(StopReason.Breakpoint, stop.Reason, $"The stops are the breakpoint's. {stop.Detail}");
                if (stop.Detail is not null) { toldLate++; continue; }
                stoppedFor.Add(session.GetArguments().First(a => a.Name == "which").RawValue!.ToString()!);
            }
            Assert.AreEqual(200, session.GetBreakpointHits(breakpoint),
                $"Each of the 8 threads' 25 hits was judged: a thread that came to the breakpoint meanwhile kept its stop. Passed over: {string.Join(" | ", passedOver)}. Others ran: {string.Join(" | ", othersRan)}");
            Assert.IsTrue(stoppedFor.Distinct().Count() == stoppedFor.Count && stoppedFor.Count >= 8 - toldLate && stoppedFor.Count <= 8,
                $"The condition was true once for each thread, and stopped for it: {string.Join(",", stoppedFor)}; {toldLate} hits were told after their thread had run on.");
            Assert.AreEqual(0, passedOver.Count, $"No stop was passed over: {string.Join(" | ", passedOver)}");
            Assert.IsTrue(othersRan.Any(told => told.StartsWith("work.FromATask: the other threads ran, for .NET said that the evaluated code was about to wait for another thread", StringComparison.Ordinal)),
                $"The target went on while it was looked at, and the session says so: it names the getter, and that .NET told of its wait for the task: {string.Join(" | ", othersRan)}");
            // .NET does not tell of every wait on the way to that one. On .NET 11 the thread that queues the task's work can stand in the pool's own semaphore, where it
            // wakes a worker (LowLevelLifoSemaphore.WakeOneCore); the others then run when 200 ms have gone by (1 or 2 of the 200 evaluations on omega, 2026-12-31). It
            // waits there for a mutex of the operating system's, held by a worker that stands still where it came back from its wait (ADR-023, decision 7). The threads
            // at a stop never run.
            Assert.IsTrue(othersRan.All(told => told.StartsWith("work.FromATask: the other threads ran, for ", StringComparison.Ordinal)),
                $"Each telling names the getter and why the other threads ran, and none says that a thread at a stop ran: {string.Join(" | ", othersRan)}");
        }
        finally { session.Dispose(); }
    }

    // The statement stepped over ends only when the other threads have passed the breakpoint again: twice as many passes as there are threads, so each of them
    // comes to it at least once while the step is under way, and its condition is evaluated then, with the stepped thread standing still for it.
    // With .NET's own step, and with the step made of breakpoints that Windows arm64 has (ADR-024), here on every platform. And each of them once more with
    // every evaluation halted at once, so that the other threads run beside each one: what a machine does of itself only where an evaluation is given no 200 ms
    // (GitHub's macOS x64 runner, Build and test 52976365835). The step's breakpoints were taken away and set again at each such halt, and a hit the stepped
    // thread had come to was lost: the step ended a statement later (omega-windows, 2026-12-31, in the first or second run of five).
    [TestMethod, TestCategory("Proving")]
    [DataRow(false, false, DisplayName = ".NET's step")]
    [DataRow(true, false, DisplayName = "the step made of breakpoints")]
    [DataRow(false, true, DisplayName = ".NET's step, each evaluation halted at once")]
    [DataRow(true, true, DisplayName = "the step made of breakpoints, each evaluation halted at once")]
    public void AStep_WhileOtherThreadsComeToABreakpointWhoseConditionCallsAGetter_EndsAtItsNextStatementOnItsOwnThread(bool made, bool halted)
    {
        string source = IntegrationTargetPaths.FlawedTargetSource();
        string[] lines = File.ReadAllLines(source);
        int here = Array.FindIndex(lines, l => l.Contains("// LAP_HERE", StringComparison.Ordinal)) + 1;
        int begins = Array.FindIndex(lines, l => l.Contains("// MAIN_BEGINS_HERE", StringComparison.Ordinal)) + 1;
        int waits = Array.FindIndex(lines, l => l.Contains("// MAIN_WAITS_HERE", StringComparison.Ordinal)) + 1;
        int after = Array.FindIndex(lines, l => l.Contains("// MAIN_AFTER_THE_WAIT", StringComparison.Ordinal)) + 1;
        var anomalies = new BoundedAnomalySink(256);
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { IntegrationTargetPaths.FlawedTargetDll(), "laps", "8", "400", "main-waits" },
            workingDirectory: null, sink: anomalies, entryModule: "DrHookFlawedTarget");
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            if (made) session.StepByBreakpoints(step => step);
            if (halted) session.EvaluationsRunAloneFor(TimeSpan.Zero);
            // At every hit the getter runs, and the condition is false: the breakpoint of the laps stops for nobody.
            int breakpoint = session.SetBreakpointAtLine(source, here, session.Compile(new BreakpointPolicySpec(Condition: "work.Number < 0")));
            session.SetBreakpointAtLine(source, begins);
            session.Resume();
            StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(30)) ?? session.LookForAThreadAtNoInstruction();
            if (stop?.ThreadAtNoInstruction is { } atTheStart) Assert.Inconclusive($"{KnownCause.Words} (finding 180): the target can neither halt nor end. {atTheStart.Says}");
            Assert.AreEqual(StopReason.Breakpoint, stop?.Reason, $"The main thread comes to its breakpoint. {stop?.Detail}");
            if (stop!.Detail is not null) Assert.Inconclusive($"{KnownCause.Words} (finding 179): a hit was told after its thread had run on, so there is no place to step from: {stop.Detail}");
            int stepped = session.StoppedThreadId ?? 0;
            StringAssert.Contains(session.GetStackFrames()[0], $"Program.cs:{begins}", "It stands at the main thread's statement.");
            int hitsBefore = session.GetBreakpointHits(breakpoint);

            session.StepOver();
            stop = session.WaitForStop(TimeSpan.FromSeconds(30)) ?? session.LookForAThreadAtNoInstruction();
            if (stop?.ThreadAtNoInstruction is { } atTheFirstStep) Assert.Inconclusive($"{KnownCause.Words} (finding 180): the target can neither halt nor end. {atTheFirstStep.Says}");
            if (stop is { Reason: StopReason.Breakpoint, Detail: not null }) Assert.Inconclusive($"{KnownCause.Words} (finding 179): a hit of the laps was told after its thread had run on: {stop.Detail}");
            Assert.AreEqual(StopReason.Step, stop?.Reason, $"The step over the first statement ends. {stop?.Detail}");
            Assert.AreEqual(stepped, session.StoppedThreadId, "It ends on the thread that was stepped.");
            StringAssert.Contains(session.GetStackFrames()[0], $"Program.cs:{waits}", "It ends at the next statement, the one that waits for the other threads.");

            session.StepOver();
            stop = session.WaitForStop(TimeSpan.FromSeconds(60)) ?? session.LookForAThreadAtNoInstruction();
            if (stop?.ThreadAtNoInstruction is { } atTheSecondStep) Assert.Inconclusive($"{KnownCause.Words} (finding 180): the target can neither halt nor end. {atTheSecondStep.Says}");
            if (stop is { Reason: StopReason.Breakpoint, Detail: not null }) Assert.Inconclusive($"{KnownCause.Words} (finding 179): a hit of the laps was told after its thread had run on: {stop.Detail}");
            if (stop is null)
            {
                // No stop and no end in 60 s, and no thread at no instruction (Build and test 52976365835, Windows arm64, once, before the session could look;
                // not met in 82 runs on omega-windows). The target is halted and says where each of its threads stands, with what the session had told: a target
                // that stands still is a finding, and this is where it is read.
                int hitsSoFar = session.GetBreakpointHits(breakpoint) - hitsBefore;
                string passedBy = string.Join(" | ", session.TakePassedOverStops()), ran = string.Join(" | ", session.TakeOthersRan());
                session.Pause();
                // A target that does not halt for the pause either is looked at once more: one look can come between two of the thread's exceptions.
                StopInfo? paused = session.WaitForStop(TimeSpan.FromSeconds(20)) ?? session.LookForAThreadAtNoInstruction();
                if (paused?.ThreadAtNoInstruction is { } afterThePause) Assert.Inconclusive($"{KnownCause.Words} (finding 180): the target can neither halt nor end. {afterThePause.Says}");
                string stands = paused is not { Reason: StopReason.Pause }
                    ? $"it did not halt for a pause in 20 s, and the session read no thread of it at no instruction, before the pause or after (it looks on Windows arm64): {paused?.Reason.ToString() ?? "no stop"} {paused?.Detail}"
                    : string.Join(" || ", session.GetThreads().Threads.Select(t => $"{t.Id} {t.Name}: {string.Join(" < ", t.Frames.Take(6).Select(f => f.Display))}"));
                Assert.Fail($"The step over the statement that waits told no end in 60 s. Hits meanwhile: {hitsSoFar}. Passed over: {passedBy}. Others ran: {ran}. " +
                    $"Anomalies: {string.Join(" | ", anomalies.Peek().Anomalies.Select(a => $"{a.Kind} {a.Operation}: {a.Observed}"))}. The threads: {stands}");
            }
            Assert.AreEqual(StopReason.Step, stop.Reason, $"The step over the statement that waits ends. {stop.Detail}");
            Assert.AreEqual(stepped, session.StoppedThreadId, "It ends on the thread that was stepped.");
            StringAssert.Contains(session.GetStackFrames()[0], $"Program.cs:{after}", "It ends at the statement after the wait.");

            // Of the 16 passes the statement waited for, at most 8 were of threads that had passed the line before the step began.
            int hitsDuring = session.GetBreakpointHits(breakpoint) - hitsBefore;
            IReadOnlyList<string> passedOver = session.TakePassedOverStops(), othersRan = session.TakeOthersRan();
            Assert.IsTrue(hitsDuring >= 8, $"The other threads came to the breakpoint while the step was under way, and their condition was evaluated beside it: {hitsDuring} hits.");
            Assert.AreEqual(0, passedOver.Count, $"No stop was passed over: {string.Join(" | ", passedOver)}");
            // As in the first test: the getter waits for no thread, and where its time alone went by the session says so (GitHub's macOS x64 runner, once).
            Assert.IsTrue(othersRan.All(told => told.StartsWith($"work.Number: the other threads ran, for it had not ended alone in {(halted ? 0 : 200)} ms", StringComparison.Ordinal)),
                $"Nothing else ran for the getter, or the session says that its time alone went by: {string.Join(" | ", othersRan)}");
            if (halted) Assert.IsTrue(othersRan.Count > 0, "With no time alone the other threads ran beside the evaluations, and the session says so.");
        }
        finally { session.Dispose(); }
    }
}
