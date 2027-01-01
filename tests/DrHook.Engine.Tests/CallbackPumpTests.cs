// In-process tests for the continue-loop with stopping control (ADR-006 Phase 2). The pump's
// contract is producer/consumer plumbing independent of mscordbi, so the test plays both
// roles: it enqueues callbacks the way the host thunks would (via IManagedCallbackSink) and
// supplies the Continue delegate the way DebugSession wires controller.Continue.
//
// Two behaviors are covered: INFORMATIONAL callbacks drain + auto-continue one-for-one (the
// increment-1 firehose), and STOPPING callbacks (breakpoint/step/break) suppress the Continue,
// surface a StopInfo via WaitForStop, and resume only on Resume — the increment-2 keystone.
//
// Determinism: Dispose() completes both queues and Joins the worker, and GetConsumingEnumerable
// drains every buffered item before ending, so once Dispose returns the worker has provably
// processed the queue and the Join barrier publishes its writes. No sleeps for the drain tests.
//
// The stopping tests show what the worker did, and what it did not, by a callback sent after it: the worker takes its queue in
// order, so once it tells of that callback, everything before it is done and nothing can be added to it. Each Continue (and each
// pause sent, breakpoint bound, hold asked) is written into the sink's list, among the callbacks told of: one history in the
// worker's order, and the part before the later callback is compared whole. A count waited for can be passed, and says nothing of
// what comes after it; a short wait without a stop says only that none came yet (CI 52680369503). A wait's limit means "no answer".

using System.Threading;
using SkyOmega.DrHook.Engine;
using Xunit;

namespace SkyOmega.DrHook.Engine.Tests;

public sealed class CallbackPumpTests
{
    private sealed class RecordingSink : IDebugEventSink
    {
        public List<string> Events { get; } = new();
        public List<EngineAnomaly> Anomalies { get; } = new();
        public void OnEvent(string name) { lock (Events) Events.Add(name); }
        public void OnAnomaly(EngineAnomaly anomaly) { lock (Anomalies) Anomalies.Add(anomaly); }
    }

    [Fact]
    public void Pump_DrainsBacklogEnqueuedBeforeStart_InOrder()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);

        pump.OnCallback(CallbackKind.Informational, "CreateProcess", 0, 0, 0);
        pump.OnCallback(CallbackKind.Informational, "CreateAppDomain", 0, 0, 0);
        pump.OnCallback(CallbackKind.Informational, "LoadModule", 0, 0, 0);

        pump.Start((_, _) => 0, () => { });
        pump.Dispose();

        Assert.Equal(new[] { "CreateProcess", "CreateAppDomain", "LoadModule" }, sink.Events.ToArray());
    }

    [Fact]
    public void Pump_DrainsEventsEnqueuedAfterStart()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);

        pump.Start((_, _) => 0, () => { });
        pump.OnCallback(CallbackKind.Informational, "LoadModule", 0, 0, 0);
        pump.OnCallback(CallbackKind.Informational, "LoadClass", 0, 0, 0);
        pump.Dispose();

        Assert.Equal(new[] { "LoadModule", "LoadClass" }, sink.Events.ToArray());
    }

    [Fact]
    public void Pump_AutoContinues_InformationalEvents_OncePerEvent()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);

        int continues = 0;
        pump.OnCallback(CallbackKind.Informational, "CreateProcess", 0, 0, 0);
        pump.OnCallback(CallbackKind.Informational, "CreateThread", 0, 0, 0);
        pump.OnCallback(CallbackKind.Informational, "LoadModule", 0, 0, 0);

        pump.Start((_, _) => { Interlocked.Increment(ref continues); return 0; }, () => { });
        pump.Dispose();

        Assert.Equal(3, continues);
        Assert.Equal(3, sink.Events.Count);
    }

    [Fact]
    public void StoppingCallback_SuppressesContinue_AndSurfacesStop_UntilResume()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);

        pump.Start((_, _) => { lock (sink.Events) sink.Events.Add("continued"); return 0; }, () => { });

        // A breakpoint hit must NOT be auto-continued — the worker parks at the stop.
        pump.OnCallback(CallbackKind.BreakpointHit, "Breakpoint", 0, 0x1234, 0);

        StopInfo? stop = pump.WaitForStop(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.NotNull(stop);
        Assert.Equal(StopReason.Breakpoint, stop!.Reason);
        lock (sink.Events) Assert.Empty(sink.Events);   // parked: not continued, and a stop is no part of the informational firehose

        pump.Resume();
        pump.OnCallback(CallbackKind.Informational, "AfterTheResume", 0, 0, 0);
        Assert.True(SpinWait.SpinUntil(() => { lock (sink.Events) return sink.Events.Contains("AfterTheResume"); }, TimeSpan.FromSeconds(10)),
            "The pump should get past the Resume to the callback after it.");
        lock (sink.Events) Assert.Equal(new[] { "continued" }, sink.Events.TakeWhile(told => told != "AfterTheResume").ToArray()); // the Resume continued the stop, once
    }

    [Fact]
    public void StepResume_RoutesKindAndStopThread_ToTheResumeHandler()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);

        // The handler runs on the pump's worker thread. Kind and thread are published together, as one object,
        // so the test never sees the kind of a call without its thread (two separate writes raced on arm64).
        Tuple<ResumeKind, nint>? seen = null;
        pump.Start((kind, thread) => { Volatile.Write(ref seen, Tuple.Create(kind, thread)); return 0; }, () => { });

        // Park at a stop carrying a specific thread pointer, then step.
        pump.OnCallback(CallbackKind.BreakpointHit, "Breakpoint", 0, 0xABCD, 0);
        Assert.NotNull(pump.WaitForStop(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));

        pump.StepOver();

        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref seen)?.Item1 == ResumeKind.StepOver, TimeSpan.FromSeconds(2)),
            "the step kind should reach the resume handler");
        Assert.Equal((nint)0xABCD, Volatile.Read(ref seen)!.Item2); // the stop thread is handed to the handler (for the stepper)
    }

    [Fact]
    public void RequestPause_CallsPauseHandler_SurfacesPauseStop_AndResumeContinuesOnce()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);

        pump.Start(
            (_, _) => { lock (sink.Events) sink.Events.Add("continued"); return 0; },
            () => { lock (sink.Events) sink.Events.Add("pause sent"); });

        pump.OnCallback(CallbackKind.Informational, "CreateProcess", 0, 0, 0); // the attach is answered
        pump.RequestPause();

        StopInfo? stop = pump.WaitForStop(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.NotNull(stop);
        Assert.Equal(StopReason.Pause, stop!.Reason);
        lock (sink.Events) Assert.Equal(new[] { "CreateProcess", "continued", "pause sent" }, sink.Events.ToArray()); // CreateProcess's own Continue; the pause is sent, and not yet resumed

        pump.Resume();
        pump.OnCallback(CallbackKind.Informational, "AfterTheResume", 0, 0, 0);
        Assert.True(SpinWait.SpinUntil(() => { lock (sink.Events) return sink.Events.Contains("AfterTheResume"); }, TimeSpan.FromSeconds(10)),
            "The pump should get past the Resume to the callback after it.");
        lock (sink.Events) Assert.Equal(new[] { "CreateProcess", "continued", "pause sent", "continued" }, sink.Events.TakeWhile(told => told != "AfterTheResume").ToArray()); // the Resume continued the Pause stop, once
    }

    // Finding 172: mscordbi sends the attach without waiting until the target has read it, and on Windows the next request is written over it. A pause sent then can be read twice,
    // and the session's first breakpoint is never hit. The CreateProcess callback is the target's answer to the attach, and the target is halted at it: nothing need be sent.
    [Fact]
    public void APauseAskedBeforeTheAttachIsAnswered_HoldsTheTargetAtTheAnswer_AndSendsNothing()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);
        pump.Start((_, _) => { lock (sink.Events) sink.Events.Add("continued"); return 0; }, () => { lock (sink.Events) sink.Events.Add("pause sent"); });

        // The callback after the request shows that the worker has read the request, while the attach is not answered. A real target sends none before
        // CreateProcess; the pump tells of this one and continues it as any other. Until 2026-12-30 the test took 300 ms without a stop for it: a worker
        // later than that read the request after the answer, and sent the pause.
        pump.RequestPause();
        pump.OnCallback(CallbackKind.Informational, "BeforeTheAnswer", 0, 0, 0);
        Assert.True(SpinWait.SpinUntil(() => { lock (sink.Events) return sink.Events.Contains("BeforeTheAnswer"); }, TimeSpan.FromSeconds(10)),
            "The pump should get past the pause request to the callback after it.");
        Assert.Null(pump.WaitForStop(TimeSpan.Zero, TestContext.Current.CancellationToken)); // the request held nothing

        pump.OnCallback(CallbackKind.Informational, "CreateProcess", 0, 0, 0);
        Assert.Equal(StopReason.Pause, pump.WaitForStop(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken)?.Reason);
        lock (sink.Events) Assert.Equal(new[] { "BeforeTheAnswer", "continued", "CreateProcess" }, sink.Events.ToArray()); // held at the answer: it is not continued

        pump.Resume();
        pump.OnCallback(CallbackKind.Informational, "AfterTheResume", 0, 0, 0);
        Assert.True(SpinWait.SpinUntil(() => { lock (sink.Events) return sink.Events.Contains("AfterTheResume"); }, TimeSpan.FromSeconds(10)),
            "The pump should get past the Resume to the callback after it.");
        lock (sink.Events) Assert.Equal(new[] { "BeforeTheAnswer", "continued", "CreateProcess", "continued" }, sink.Events.TakeWhile(told => told != "AfterTheResume").ToArray()); // the Resume continued the answer, once; no pause was sent
    }

    [Fact]
    public void ATargetThatEndsBeforeItAnswersTheAttach_IsToldAsExited_ThoughAPauseWasAsked()
    {
        using var pump = new CallbackPump(new RecordingSink());
        pump.Start((_, _) => 0, () => { });

        pump.RequestPause();
        pump.OnCallback(CallbackKind.Informational, "ExitProcess", 0, 0, 0);

        Assert.Equal(StopReason.ProcessExited, pump.WaitForStop(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken)?.Reason);
    }

    // The teardown begins, and then the attach is answered. The callback after the answer shows the pump got past it. Nothing was held on the way: the
    // answer was continued, once, and nothing before it; no pause was sent; no stop was published. Until 2026-12-30 the pump read the teardown before
    // the answer. A teardown and an answer that both came between its two reads had the pause sent and a Pause stop published, two Continues, and
    // this test waited for a count of exactly one that had passed (CI 52680369503, macOS arm64; 5 of 838,588 rounds of these calls on omega).
    [Fact]
    public void APauseAskedBeforeTheAttachIsAnswered_HoldsNothing_OnceTheSessionDetaches()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);
        int pauseCalls = 0;
        var toldAtEachContinue = new List<int>(); // how many callbacks the pump had told of when it continued
        pump.Start((_, _) => { lock (sink.Events) toldAtEachContinue.Add(sink.Events.Count); return 0; }, () => Interlocked.Increment(ref pauseCalls));

        pump.RequestPause();
        pump.ContinueUntilDetached();
        pump.OnCallback(CallbackKind.Informational, "CreateProcess", 0, 0, 0);
        pump.OnCallback(CallbackKind.Informational, "AfterTheAnswer", 0, 0, 0);

        Assert.True(SpinWait.SpinUntil(() => { lock (sink.Events) return sink.Events.Contains("AfterTheAnswer"); }, TimeSpan.FromSeconds(10)),
            "The pump should get past the answer to the callback after it.");
        lock (sink.Events) Assert.Equal([1], toldAtEachContinue.Where(told => told < 2)); // the answer's Continue alone; the callback's after it may not have come
        Assert.Equal(0, Volatile.Read(ref pauseCalls));
        Assert.Null(pump.WaitForStop(TimeSpan.Zero, TestContext.Current.CancellationToken));
    }

    // A pause asked while the target runs can lose the race to a breakpoint: the breakpoint's stop reaches the caller,
    // and the pause queues behind it. That stop answers the pause, since the target is stopped as the pause asked, so the
    // pause is dropped when the stop is resumed. Until 2026-12-15 it was served then: the next step or continue ended at
    // a Pause stop (DrHook audit, item 3). The informational event after it shows the pump got past the request.
    [Fact]
    public void APauseQueuedBehindAStopThatReachedTheCaller_IsDropped_NotServedAtTheResume()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);

        int pauseCalls = 0;
        int continues = 0;
        pump.Start((_, _) => { Interlocked.Increment(ref continues); return 0; }, () => Interlocked.Increment(ref pauseCalls));

        pump.OnCallback(CallbackKind.Informational, "CreateProcess", 0, 0, 0); // the attach is answered
        pump.OnCallback(CallbackKind.BreakpointHit, "Breakpoint", 0, 0xABCD, 0);
        pump.RequestPause();
        StopInfo? stop = pump.WaitForStop(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.NotNull(stop);
        Assert.Equal(StopReason.Breakpoint, stop!.Reason);
        pump.AnswerPauses(); // DebugSession.WaitForStop does this for every stop it returns

        pump.Resume();
        pump.OnCallback(CallbackKind.Informational, "AfterThePause", 0, 0, 0);
        Assert.True(SpinWait.SpinUntil(() => { lock (sink.Events) return sink.Events.Contains("AfterThePause"); }, TimeSpan.FromSeconds(2)),
            "The pump should get past the pause request to the event after it.");
        Assert.Equal(0, Volatile.Read(ref pauseCalls));
        Assert.Null(pump.WaitForStop(TimeSpan.Zero, TestContext.Current.CancellationToken)); // a pause served would have held the worker before that event
    }

    // A Pause stop names no thread: every thread is halted, and no thread stopped the process. A step there is refused
    // before anything resumes, and the worker stays parked at the stop. Until 2026-12-15 the step reached the resume
    // handler with thread 0, and DebugSession's handler asked thread 0 for a stepper through a null pointer: a
    // NullReferenceException that ended the worker (seen through drhook-mcp as a WorkerException anomaly).
    [Fact]
    public void AStepAtAPauseStop_IsRefused_AndTheWorkerStaysAtTheStop()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);

        pump.Start((kind, _) => { lock (sink.Events) sink.Events.Add($"continued as {kind}"); return 0; }, () => { });

        pump.OnCallback(CallbackKind.Informational, "CreateProcess", 0, 0, 0); // the attach is answered
        pump.RequestPause();
        StopInfo? stop = pump.WaitForStop(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.NotNull(stop);
        Assert.Equal(StopReason.Pause, stop!.Reason);

        Assert.Throws<InvalidOperationException>(() => pump.StepOver());
        Assert.Throws<InvalidOperationException>(() => pump.StepInto());
        Assert.Throws<InvalidOperationException>(() => pump.StepOut());
        Assert.True(pump.IsParked, "The refused steps leave the worker parked at the Pause stop.");

        pump.Resume();
        pump.OnCallback(CallbackKind.Informational, "AfterTheResume", 0, 0, 0);
        Assert.True(SpinWait.SpinUntil(() => { lock (sink.Events) return sink.Events.Contains("AfterTheResume"); }, TimeSpan.FromSeconds(10)),
            "The pump should get past the Resume to the callback after it.");
        // CreateProcess's own Continue, and the Pause stop's: none of the refused steps reached the handler.
        lock (sink.Events) Assert.Equal(new[] { "CreateProcess", "continued as Continue", "continued as Continue" }, sink.Events.TakeWhile(told => told != "AfterTheResume").ToArray());
        lock (sink.Anomalies) Assert.Empty(sink.Anomalies);
    }

    // ADR-016 6.3: Abandon kills a target held at a stop without asking for a pause, which would queue behind that stop.
    // It reads IsParked: true from the moment a stop is published until the command that resumes it, at every kind of
    // stop, and false while the debuggee runs.
    [Fact]
    public void IsParked_HoldsFromAStopsPublicationUntilItsResume()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);
        int continues = 0;
        pump.Start((_, _) => { Interlocked.Increment(ref continues); return 0; }, () => { });

        Assert.False(pump.IsParked); // running: nothing published

        pump.OnCallback(CallbackKind.Informational, "CreateProcess", 0, 0, 0);
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref continues) == 1, TimeSpan.FromSeconds(2)));
        Assert.False(pump.IsParked); // an informational callback is continued, never held

        pump.OnCallback(CallbackKind.BreakpointHit, "Breakpoint", 0, 0xABCD, 0);
        Assert.NotNull(pump.WaitForStop(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
        Assert.True(pump.IsParked); // a caller that has taken the stop reads it held

        pump.Resume();
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref continues) == 2, TimeSpan.FromSeconds(2)));
        Assert.False(pump.IsParked);

        pump.RequestPause();
        Assert.Equal(StopReason.Pause, pump.WaitForStop(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken)?.Reason);
        Assert.True(pump.IsParked); // a Pause stop holds it the same way

        pump.Resume();
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref continues) == 3, TimeSpan.FromSeconds(2)));
        Assert.False(pump.IsParked);
    }

    [Fact]
    public void IsParked_IsFalse_OnceDisposeReleasesAParkedWorker()
    {
        var sink = new RecordingSink();
        var pump = new CallbackPump(sink);
        pump.Start((_, _) => 0, () => { });
        pump.OnCallback(CallbackKind.BreakpointHit, "Breakpoint", 0, 0, 0);
        Assert.NotNull(pump.WaitForStop(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
        Assert.True(pump.IsParked);

        // Dispose completes the resume queue: the parked Take throws, and the worker ends. Dispose waits for that only up
        // to its own bound (2 s), and on a loaded runner the worker woke later (macOS x64 CI, 2026-11-21, run
        // 44918126706: the test took 2.25 s and IsParked was still true), so the release is waited for here.
        pump.Dispose();
        Assert.True(SpinWait.SpinUntil(() => !pump.IsParked, TimeSpan.FromSeconds(10)), "The parked worker was not released.");
    }

    // ADR-016 6.6: at a detach the session synchronizes the target with its own Stop, then asks the pump to continue
    // until the detach. The worker continues the stop it is parked at, and every callback that still comes, stopping
    // ones included, without publishing a stop. Until 2026-11-24 the pump was disposed before the Stop, and a callback in
    // between was dropped without a Continue (finding 102).
    [Fact]
    public void ContinueUntilDetached_ContinuesTheParkedStop_AndEveryLaterCallback_PublishingNoStop()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);
        pump.Start((_, _) => { lock (sink.Events) sink.Events.Add("continued"); return 0; }, () => { });

        pump.OnCallback(CallbackKind.BreakpointHit, "Breakpoint", 0, 0xABCD, 0);
        Assert.Equal(StopReason.Breakpoint, pump.WaitForStop(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken)?.Reason);
        Assert.True(pump.IsParked);
        lock (sink.Events) Assert.Empty(sink.Events);

        // A callback that comes before the detach: continued, counted with the events, and no stop is published for it. The last of the three shows that
        // the worker got past the two before it. Only the request can release a parked worker, so the first Continue is the parked stop's.
        pump.ContinueUntilDetached();
        pump.OnCallback(CallbackKind.BreakpointHit, "Breakpoint", 0, 0xABCD, 0);
        pump.OnCallback(CallbackKind.Informational, "CreateThread", 0, 0, 0);
        pump.OnCallback(CallbackKind.Informational, "AfterThem", 0, 0, 0);
        Assert.True(SpinWait.SpinUntil(() => { lock (sink.Events) return sink.Events.Contains("AfterThem"); }, TimeSpan.FromSeconds(10)),
            "The pump should get past the callbacks to the one after them.");
        lock (sink.Events) Assert.Equal(new[] { "continued", "Breakpoint", "continued", "CreateThread", "continued" }, sink.Events.TakeWhile(told => told != "AfterThem").ToArray());
        Assert.Null(pump.WaitForStop(TimeSpan.Zero, TestContext.Current.CancellationToken));
        Assert.False(pump.IsParked);
        Assert.Empty(sink.Anomalies);
    }

    // ADR-016 6.6: while the session removes its breakpoints and detaches, the worker binds no pending breakpoint at a
    // module load, holds at none, and serves no pause request; it only continues.
    [Fact]
    public void ContinueUntilDetached_BindsNoBreakpoint_HoldsAtNoModuleLoad_AndServesNoPause()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);
        pump.Start(
            (_, _) => { lock (sink.Events) sink.Events.Add("continued"); return 0; },
            () => { lock (sink.Events) sink.Events.Add("pause sent"); },
            moduleHold: _ => { lock (sink.Events) sink.Events.Add("hold asked"); return true; },
            moduleLoad: _ => { lock (sink.Events) sink.Events.Add("breakpoints bound"); });

        pump.ContinueUntilDetached();
        pump.OnCallback(CallbackKind.Informational, "CreateProcess", 0, 0, 0); // the attach is answered
        pump.OnCallback(CallbackKind.Informational, "LoadModule", 0, 0, 0);
        pump.RequestPause();
        pump.OnCallback(CallbackKind.Informational, "ExitThread", 0, 0, 0);
        pump.OnCallback(CallbackKind.Informational, "AfterThem", 0, 0, 0);

        Assert.True(SpinWait.SpinUntil(() => { lock (sink.Events) return sink.Events.Contains("AfterThem"); }, TimeSpan.FromSeconds(10)),
            "The pump should get past the callbacks and the pause request to the callback after them.");
        // The process's creation, the module load and the thread's exit are each continued, once: nothing is bound, no hold is asked, no pause is sent.
        lock (sink.Events) Assert.Equal(new[] { "CreateProcess", "continued", "LoadModule", "continued", "ExitThread", "continued" }, sink.Events.TakeWhile(told => told != "AfterThem").ToArray());
        Assert.Null(pump.WaitForStop(TimeSpan.Zero, TestContext.Current.CancellationToken));
    }

    // ADR-016 6.4: a CTRL+C or CTRL+BREAK that reaches a debugged Windows target is passed on to it (ControlCTrap is
    // answered S_FALSE), and the operator is told with a ConsoleControlEvent anomaly. The event is continued like any
    // other informational one, and no other event draws the anomaly.
    [Fact]
    public void ControlCTrap_IsReportedAsAConsoleControlEvent_AndContinued()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);

        int continues = 0;
        pump.OnCallback(CallbackKind.Informational, "CreateThread", 0, 0, 0);
        pump.OnCallback(CallbackKind.Informational, "ControlCTrap", 0, 0, 0);
        pump.OnCallback(CallbackKind.Informational, "ExitThread", 0, 0, 0);

        pump.Start((_, _) => { Interlocked.Increment(ref continues); return 0; }, () => { });
        pump.Dispose();

        Assert.Equal(3, continues);
        Assert.Equal(new[] { "CreateThread", "ControlCTrap", "ExitThread" }, sink.Events.ToArray());
        EngineAnomaly reported = Assert.Single(sink.Anomalies);
        Assert.Equal(AnomalyKind.ConsoleControlEvent, reported.Kind);
        Assert.Equal("ControlCTrap", reported.Operation);
    }

    [Fact]
    public void ExitProcess_WakesAWaiter_WithProcessExited()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);

        pump.Start((_, _) => 0, () => { });
        pump.OnCallback(CallbackKind.Informational, "ExitProcess", 0, 0, 0);

        StopInfo? stop = pump.WaitForStop(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.NotNull(stop);
        Assert.Equal(StopReason.ProcessExited, stop!.Reason);
    }

    [Fact]
    public void WaitForStop_ReturnsNull_WhenNothingStops()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);
        pump.Start((_, _) => 0, () => { });

        // Only informational traffic: no stop comes of it. The second callback shows that the worker is done with the first.
        pump.OnCallback(CallbackKind.Informational, "LoadModule", 0, 0, 0);
        pump.OnCallback(CallbackKind.Informational, "AfterIt", 0, 0, 0);
        Assert.True(SpinWait.SpinUntil(() => { lock (sink.Events) return sink.Events.Contains("AfterIt"); }, TimeSpan.FromSeconds(10)),
            "The pump should get past the module load to the callback after it.");

        Assert.Null(pump.WaitForStop(TimeSpan.Zero, TestContext.Current.CancellationToken));
    }

    // A debugger worker cancels the wait of the request it runs when its end is asked for (ADR-016 6.7, finding 116).
    // A wait that ignored the token would return null after its minute instead of throwing, so the throw is the evidence;
    // no elapsed time is asserted.
    [Fact]
    public void ACancelledWait_ThrowsOperationCanceled_AndIsNoLongerMarkedWaiting()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);
        pump.Start((_, _) => 0, () => { });
        using var ending = new CancellationTokenSource();
        ending.CancelAfter(TimeSpan.FromMilliseconds(200));

        Assert.Throws<OperationCanceledException>(() => pump.WaitForStop(TimeSpan.FromMinutes(1), ending.Token));
        Assert.False(pump.IsWaiting);
    }

    [Fact]
    public void AStopThatHasCome_IsReturned_ThoughTheWaitIsCancelled()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);
        pump.Start((_, _) => 0, () => { });
        pump.OnCallback(CallbackKind.BreakpointHit, "Breakpoint", 0, 0x1234, 0);
        // The stop has come once the worker holds the target at it. IsParked is raised one statement before the stop can be taken, and a cancelled
        // wait still waits one slice of its own (100 ms) for a stop before it throws, which covers that statement. Until 2026-12-30 the test asked at once: a worker that had
        // not yet read the callback had the wait throw, though nothing was wrong (seen with a worker made 500 ms late).
        Assert.True(SpinWait.SpinUntil(() => pump.IsParked, TimeSpan.FromSeconds(10)), "The worker should come to the breakpoint's stop.");
        using var ending = new CancellationTokenSource();
        ending.Cancel();

        StopInfo? stop = pump.WaitForStop(TimeSpan.FromMinutes(1), ending.Token);
        Assert.Equal(StopReason.Breakpoint, stop?.Reason);
    }

    [Fact]
    public void ALossThatHasCome_IsReturned_ThoughTheWaitIsCancelled()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);
        pump.Start((_, _) => 0, () => { });
        pump.OnCallback(CallbackKind.DebuggerError, "DebuggerError", 0, 0, unchecked((int)0x8013FFFF), 0, 42);
        Assert.True(SpinWait.SpinUntil(() => pump.LostStop is not null, TimeSpan.FromSeconds(2)), "the loss should be recorded");
        using var ending = new CancellationTokenSource();
        ending.Cancel();

        StopInfo? stop = pump.WaitForStop(TimeSpan.FromMinutes(1), ending.Token);
        Assert.Equal(StopReason.DebuggerLost, stop?.Reason);
    }

    // DebuggerError (ICorDebugManagedCallback.DebuggerError): "debugging services have been disabled due to an error";
    // only ICorDebugProcess::GetID may be called afterwards, "all other methods, including ICorDebug::Terminate, should
    // not be called". The resume and pause handlers stand in for the native calls (Continue, Stop): once the loss
    // arrives neither may run again. The error values below are the test's own, not a real CLR error.

    [Fact]
    public void DebuggerError_IsNotContinued_AndNoLaterCallbackIsContinued()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);

        int continues = 0;
        pump.Start((_, _) => { Interlocked.Increment(ref continues); return 0; }, () => { });

        pump.OnCallback(CallbackKind.DebuggerError, "DebuggerError", 0, 0, unchecked((int)0x8013FFFF), 0, 42);
        StopInfo? stop = pump.WaitForStop(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        pump.OnCallback(CallbackKind.Informational, "CreateThread", 0, 0, 0);
        pump.Dispose(); // joins the worker: everything it was going to do is done

        Assert.NotNull(stop);
        Assert.Equal(StopReason.DebuggerLost, stop!.Reason);
        Assert.Equal(0, Volatile.Read(ref continues));        // neither the DebuggerError nor the later callback was continued
        Assert.Contains("DebuggerError", sink.Events);
        Assert.DoesNotContain("CreateThread", sink.Events);   // a later callback is not handled at all
    }

    [Fact]
    public void DebuggerError_CarriesBothCodes_InTheStopAndTheAnomaly()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);
        pump.Start((_, _) => 0, () => { });

        pump.OnCallback(CallbackKind.DebuggerError, "DebuggerError", 0, 0, unchecked((int)0x8013FFFF), 0, 42);
        StopInfo? stop = pump.WaitForStop(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        Assert.NotNull(stop);
        Assert.Equal(new DebuggerErrorInfo(unchecked((int)0x8013FFFF), 42u), stop!.DebuggerError);
        Assert.True(stop.EndsSession);
        EngineAnomaly anomaly = Assert.Single(sink.Anomalies);
        Assert.Equal(AnomalyKind.DebuggerError, anomaly.Kind);
        Assert.Equal("0x8013FFFF", anomaly.Context!["errorHR"]);
        Assert.Equal("42", anomaly.Context["errorCode"]);
    }

    [Fact]
    public void DebuggerError_WhileParkedAtAStop_TheCallersResumeDoesNotContinue()
    {
        // A command at a stop is what times out into DebuggerError, so the worker is parked at that stop when it comes.
        // The caller's Resume would otherwise be a Continue.
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);

        int continues = 0;
        pump.Start((_, _) => { Interlocked.Increment(ref continues); return 0; }, () => { });
        pump.OnCallback(CallbackKind.BreakpointHit, "Breakpoint", 0, 0x1234, 0);
        StopInfo? atBreakpoint = pump.WaitForStop(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        pump.OnCallback(CallbackKind.DebuggerError, "DebuggerError", 0, 0, unchecked((int)0x8013FFFF), 0, 42);
        StopInfo? lost = pump.WaitForStop(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        pump.Resume();
        pump.Dispose(); // joins the worker

        Assert.Equal(StopReason.Breakpoint, atBreakpoint?.Reason);
        Assert.Equal(StopReason.DebuggerLost, lost?.Reason);
        Assert.Equal(0, Volatile.Read(ref continues));
    }

    [Fact]
    public void DebuggerLost_IsReturnedAtOnce_ByEveryLaterWait()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);
        pump.Start((_, _) => 0, () => { });

        pump.OnCallback(CallbackKind.DebuggerError, "DebuggerError", 0, 0, unchecked((int)0x8013FFFF), 0, 42);
        StopInfo? first = pump.WaitForStop(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        StopInfo? second = pump.WaitForStop(TimeSpan.Zero, TestContext.Current.CancellationToken);
        StopInfo? third = pump.WaitForStop(TimeSpan.Zero, TestContext.Current.CancellationToken);

        Assert.Equal(StopReason.DebuggerLost, first?.Reason);
        Assert.Same(first, second);
        Assert.Same(first, third);
        Assert.Same(first, pump.LostStop);
    }

    [Fact]
    public void DebuggerError_ThenPauseRequest_ThePauseHandlerIsNotCalled()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);

        int pauses = 0;
        pump.Start((_, _) => 0, () => Interlocked.Increment(ref pauses));

        pump.OnCallback(CallbackKind.Informational, "CreateProcess", 0, 0, 0); // the attach is answered
        pump.OnCallback(CallbackKind.DebuggerError, "DebuggerError", 0, 0, unchecked((int)0x8013FFFF), 0, 42);
        StopInfo? lost = pump.WaitForStop(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        pump.RequestPause();
        pump.Dispose(); // joins the worker

        Assert.Equal(StopReason.DebuggerLost, lost?.Reason);
        Assert.Equal(0, Volatile.Read(ref pauses)); // Stop is a native call too
    }

    [Fact]
    public void A_SecondDebuggerError_IsNotRecordedAgain()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);
        pump.Start((_, _) => 0, () => { });

        pump.OnCallback(CallbackKind.DebuggerError, "DebuggerError", 0, 0, unchecked((int)0x8013FFFF), 0, 42);
        pump.OnCallback(CallbackKind.DebuggerError, "DebuggerError", 0, 0, unchecked((int)0x8013FFFE), 0, 43);
        StopInfo? stop = pump.WaitForStop(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        Assert.Equal(42u, stop?.DebuggerError?.ErrorCode); // the first error is the one kept
        Assert.Single(sink.Anomalies);
    }

    // The session's own verdict (ADR-016 6.8): the target has ended, as the operating system shows it, and mscordbi has
    // delivered no ExitProcess within 2 s while the pump dispatches. targetEnded stands in for the OS read
    // (DebugSession.TargetHasExited). The bound is the real one, so these tests wait it out.

    [Fact]
    public void ExitNotDelivered_WithinTheBound_TheWaitsCallTheDebuggerLost_AndNothingIsContinuedAfter()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);
        int continues = 0;
        pump.Start((_, _) => { Interlocked.Increment(ref continues); return 0; }, () => { }, targetEnded: () => true);

        // Short waits, as a driver that shows the target running after 250 ms makes them: the bound runs across them.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        StopInfo? stop = null;
        while (stop is null && clock.Elapsed < TimeSpan.FromSeconds(30))
            stop = pump.WaitForStop(TimeSpan.FromMilliseconds(300), TestContext.Current.CancellationToken);
        TimeSpan calledAt = clock.Elapsed;
        pump.OnCallback(CallbackKind.Informational, "CreateThread", 0, 0, 0);
        pump.OnCallback(CallbackKind.DebuggerError, "DebuggerError", 0, 0, unchecked((int)0x8013FFFF), 0, 42);
        StopInfo? later = pump.WaitForStop(TimeSpan.Zero, TestContext.Current.CancellationToken);
        pump.Dispose(); // joins the worker

        Assert.Equal(StopReason.DebuggerLost, stop?.Reason);
        Assert.True(stop!.ExitNotDelivered);
        Assert.Null(stop.DebuggerError);
        Assert.True(stop.EndsSession);
        // Never before the bound. How soon after it depends on the machine's load: 2.0 to 2.1 s on omega, 5.2 s on a loaded
        // macOS x64 runner (CI 44923993832, 2026-11-21), so the test waits up to 30 s for the verdict and bounds only the
        // early side.
        Assert.True(calledAt >= CallbackPump.ExitDeliveryBound, $"the debugger was called lost after {calledAt}, before the bound");
        Assert.Same(stop, later);                        // the first loss is the one kept: a later DebuggerError does not replace it
        Assert.Same(stop, pump.LostStop);
        Assert.Equal(0, Volatile.Read(ref continues));   // the later callback was not continued
        EngineAnomaly anomaly = Assert.Single(sink.Anomalies);
        Assert.Equal(AnomalyKind.ExitNotDelivered, anomaly.Kind);
        Assert.Equal("2000", anomaly.Context!["boundMs"]);
    }

    // The teardown calls this when the target has not answered a detach (finding 146), while the worker is parked at a stop.
    [Fact]
    public void DetachNotAnswered_IsALossOfItsOwn_AndTheStopTheWorkerIsParkedAtIsNotContinued()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);
        int continues = 0;
        pump.Start((_, _) => { Interlocked.Increment(ref continues); return 0; }, () => { });
        pump.OnCallback(CallbackKind.BreakpointHit, "Breakpoint", 0, 0, 0);
        Assert.Equal(StopReason.Breakpoint, pump.WaitForStop(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)?.Reason);

        pump.LoseByUnansweredDetach(4711, TimeSpan.FromSeconds(15));
        pump.LoseByUnansweredDetach(4711, TimeSpan.FromSeconds(15)); // the first loss is the one kept, and told once
        StopInfo? lost = pump.LostStop;
        pump.Dispose(); // joins the worker

        Assert.Equal(StopReason.DebuggerLost, lost?.Reason);
        Assert.True(lost!.DetachNotAnswered);
        Assert.False(lost.ExitNotDelivered);
        Assert.Null(lost.DebuggerError);
        Assert.Equal(0, Volatile.Read(ref continues));
        EngineAnomaly anomaly = Assert.Single(sink.Anomalies);
        Assert.Equal(AnomalyKind.DetachNotAnswered, anomaly.Kind);
        Assert.Equal("4711", anomaly.Context!["pid"]);
        Assert.Equal("15000", anomaly.Context!["boundMs"]);
    }

    // The session calls this when the target has not halted for an evaluation (ADR-023). The worker stands inside the pause handler, .NET's Stop, which has not returned.
    [Fact]
    public void HaltNotAnswered_IsALossOfItsOwn_AndNothingIsContinuedWhenTheHaltComesTooLate()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);
        using var insideStop = new ManualResetEventSlim();
        using var halted = new ManualResetEventSlim();
        int continues = 0;
        pump.Start((_, _) => { Interlocked.Increment(ref continues); return 0; }, () => { insideStop.Set(); halted.Wait(); });
        pump.OnCallback(CallbackKind.Informational, "CreateProcess", 0, 0, 0); // the attach is answered, and continued: the one Continue
        Assert.Null(pump.InsideStopFor);
        pump.RequestPause();
        Assert.True(insideStop.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken), "The worker should call the pause handler.");
        Assert.NotNull(pump.InsideStopFor);

        pump.LoseByUnansweredHalt(4711, TimeSpan.FromSeconds(15), thread: null);
        pump.LoseByUnansweredHalt(4711, TimeSpan.FromSeconds(15), thread: null); // the first loss is the one kept, and told once
        StopInfo? lost = pump.WaitForStop(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        halted.Set(); // the halt comes, too late
        Assert.True(SpinWait.SpinUntil(() => pump.InsideStopFor is null, TimeSpan.FromSeconds(30)), "The pause handler should return.");
        StopInfo? after = pump.WaitForStop(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        pump.Dispose(); // joins the worker

        Assert.Equal(StopReason.DebuggerLost, lost?.Reason);
        Assert.True(lost!.HaltNotAnswered);
        Assert.False(lost.DetachNotAnswered);
        Assert.False(lost.ExitNotDelivered);
        Assert.Null(lost.DebuggerError);
        Assert.Null(lost.ThreadAtNoInstruction);
        Assert.Same(lost, after);                        // the late halt's Pause stop is told to nobody: the loss is what every wait returns
        Assert.Equal(1, Volatile.Read(ref continues));   // CreateProcess's own; nothing after the loss
        EngineAnomaly anomaly = Assert.Single(sink.Anomalies);
        Assert.Equal(AnomalyKind.HaltNotAnswered, anomaly.Kind);
        Assert.Contains("stands inside ICorDebugController::Stop", anomaly.Observed);
        Assert.Equal("4711", anomaly.Context!["pid"]);
        Assert.Equal("15000", anomaly.Context!["boundMs"]);
        Assert.NotEqual("none", anomaly.Context!["insideStopMs"]);
        Assert.False(anomaly.Context!.ContainsKey("osThreadId"));
    }

    // The same loss when the worker had not come to the request: the anomaly says which of the two it was.
    [Fact]
    public void HaltNotAnswered_BeforeTheWorkerCameToTheRequest_SaysSo()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);
        pump.Start((_, _) => 0, () => { });

        pump.LoseByUnansweredHalt(4711, TimeSpan.FromSeconds(15), thread: null);
        StopInfo? lost = pump.WaitForStop(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        pump.Dispose();

        Assert.True(lost is { Reason: StopReason.DebuggerLost, HaltNotAnswered: true });
        EngineAnomaly anomaly = Assert.Single(sink.Anomalies);
        Assert.Contains("had not come to the request", anomaly.Observed);
        Assert.Equal("none", anomaly.Context!["insideStopMs"]);
    }

    // Where the session read which thread keeps the target from halting (finding 180), the loss carries it, and the anomaly names it.
    [Fact]
    public void HaltNotAnswered_WithTheThreadThatKeepsTheTargetFromHalting_CarriesIt()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);
        pump.Start((_, _) => 0, () => { });
        var thread = new ThreadAtNoInstruction(4348, 0x1FB69C020A4);

        pump.LoseByUnansweredHalt(4711, TimeSpan.FromSeconds(15), thread);
        StopInfo? lost = pump.WaitForStop(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        pump.Dispose();

        Assert.True(lost is { Reason: StopReason.DebuggerLost, HaltNotAnswered: true });
        Assert.Same(thread, lost!.ThreadAtNoInstruction);
        EngineAnomaly anomaly = Assert.Single(sink.Anomalies);
        Assert.Equal(AnomalyKind.HaltNotAnswered, anomaly.Kind);
        Assert.Contains("its thread 4348 runs at 0x1FB69C020A4, where there is no instruction", anomaly.Observed);
        Assert.Equal("4348", anomaly.Context!["osThreadId"]);
        Assert.Equal("0x1FB69C020A4", anomaly.Context!["address"]);
    }

    // The session calls this when a wait for a stop ended with none and it read such a thread: no halt was asked for, and none is from here on.
    [Fact]
    public void ThreadAtNoInstruction_IsALossOfItsOwn_ToldOnce_AndNothingIsAskedOfDotNet()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);
        int continues = 0, pauses = 0;
        pump.Start((_, _) => { Interlocked.Increment(ref continues); return 0; }, () => Interlocked.Increment(ref pauses));
        var thread = new ThreadAtNoInstruction(4348, 0x1FB69C020A4);

        pump.LoseByThreadAtNoInstruction(4711, thread);
        pump.LoseByThreadAtNoInstruction(4711, new ThreadAtNoInstruction(1, 2)); // the first loss is the one kept, and told once
        StopInfo? lost = pump.WaitForStop(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        StopInfo? after = pump.WaitForStop(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        pump.Dispose(); // joins the worker

        Assert.Equal(StopReason.DebuggerLost, lost?.Reason);
        Assert.Same(thread, lost!.ThreadAtNoInstruction);
        Assert.False(lost.HaltNotAnswered);
        Assert.False(lost.DetachNotAnswered);
        Assert.False(lost.ExitNotDelivered);
        Assert.Null(lost.DebuggerError);
        Assert.Same(lost, after);
        Assert.Equal(0, Volatile.Read(ref continues));   // nothing is asked of .NET by the loss: no Continue,
        Assert.Equal(0, Volatile.Read(ref pauses));      // and no halt
        EngineAnomaly anomaly = Assert.Single(sink.Anomalies);
        Assert.Equal(AnomalyKind.ThreadAtNoInstruction, anomaly.Kind);
        Assert.Contains("its thread 4348 runs at 0x1FB69C020A4, where there is no instruction", anomaly.Observed);
        Assert.Equal("4711", anomaly.Context!["pid"]);
        Assert.Equal("4348", anomaly.Context!["osThreadId"]);
        Assert.Equal("0x1FB69C020A4", anomaly.Context!["address"]);
    }

    // What a reply says of such a thread, and that it is what a refused operation says too.
    [Fact]
    public void ThreadAtNoInstruction_SaysWhereItStands_AndARefusedOperationSaysIt()
    {
        var thread = new ThreadAtNoInstruction(4348, 0x1FB69C020A4);
        Assert.Contains("Its thread 4348 runs at 0x1FB69C020A4, where there is no instruction", thread.Says);
        Assert.Contains("finding 180", thread.Says);

        var refused = new DebuggerLostException("Pause", new StopInfo(StopReason.DebuggerLost, ThreadAtNoInstruction: thread));
        Assert.Contains("Pause refused: the debugger lost the process. Its thread 4348 runs at 0x1FB69C020A4", refused.Message);
        var halt = new DebuggerLostException("Pause", new StopInfo(StopReason.DebuggerLost, HaltNotAnswered: true, ThreadAtNoInstruction: thread));
        Assert.Contains("did not halt within 15 s", halt.Message);
        Assert.Contains("Its thread 4348 runs at 0x1FB69C020A4", halt.Message);
        Assert.DoesNotContain("Why is not known", halt.Message);
        Assert.Contains("Why is not known", new DebuggerLostException("Pause", new StopInfo(StopReason.DebuggerLost, HaltNotAnswered: true)).Message);
    }

    [Fact]
    public void ExitProcess_WithinTheBound_IsProcessExited_AndNoLossIsCalledAfterIt()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);
        pump.Start((_, _) => 0, () => { }, targetEnded: () => true);

        Assert.Null(pump.WaitForStop(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken)); // the end is seen; the exit has not come yet
        pump.OnCallback(CallbackKind.Informational, "ExitProcess", 0, 0, 0);
        StopInfo? exited = pump.WaitForStop(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        var asked = System.Diagnostics.Stopwatch.StartNew();
        StopInfo? again = pump.WaitForStop(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        TimeSpan answered = asked.Elapsed;
        Thread.Sleep(CallbackPump.ExitDeliveryBound + TimeSpan.FromMilliseconds(500)); // time: is tested, a wait after the bound has passed
        StopInfo? pastTheBound = pump.WaitForStop(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);

        Assert.Equal(StopReason.ProcessExited, exited?.Reason);
        Assert.Equal(StopReason.ProcessExited, again?.Reason);   // the end stays told (finding 140), and at once: nothing else can come
        Assert.True(answered < TimeSpan.FromSeconds(10), $"a wait after the exit took {answered}");
        Assert.Equal(StopReason.ProcessExited, pastTheBound?.Reason); // the exit was delivered, so a wait after it is not a loss
        Assert.Null(pump.LostStop);
        Assert.Empty(sink.Anomalies);
    }

    // The teardown of a session whose target has ended closes the queue and then gives mscordbi time to tell the end, so an
    // ExitProcess that comes then is awaited, and no anomaly (CI 51166988440). A callback of a target that lives is one: it
    // is dropped without a Continue.
    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public void ACallbackAfterTheQueueHasClosed_IsAnAnomalyOnlyWhileTheTargetLives(bool targetEnded, int anomalies)
    {
        var sink = new RecordingSink();
        var pump = new CallbackPump(sink);
        pump.Start((_, _) => 0, () => { }, targetEnded: () => targetEnded);
        pump.Dispose();

        pump.OnCallback(CallbackKind.Informational, "ExitProcess", 0, 0, 0);

        Assert.Equal(anomalies, sink.Anomalies.Count(a => a.Kind == AnomalyKind.LateCallback));
    }

    [Fact]
    public void AStallOfTheWaitingThread_IsNotCountedTowardTheBound()
    {
        // CI 46166330861 (macOS x64): the thread that waited did not run for about 2 s within a 500 ms wait, and the wait
        // called the debugger lost before the exit it was then given could come. The stall is made here in the second
        // read of the operating system, which runs on the waiting thread, and the exit is given at the third, the first
        // read after the stall, as mscordbi's thread gives ExitProcess. The wait has time for every read and ends only
        // with the exit or a loss, so nothing depends on how soon the waiting thread runs. (A 500 ms wait did: on a
        // loaded elite, 2026-11-29, it was used up before the stall and ended without a read after it.)
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);
        int reads = 0;
        pump.Start((_, _) => 0, () => { }, targetEnded: () =>
        {
            int read = Interlocked.Increment(ref reads);
            if (read == 2) Thread.Sleep(CallbackPump.ExitDeliveryBound + TimeSpan.FromMilliseconds(500)); // time: is tested, a stall longer than the bound
            if (read == 3) pump.OnCallback(CallbackKind.Informational, "ExitProcess", 0, 0, 0);
            return true;
        });

        StopInfo? stop = pump.WaitForStop(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        // Neither the stalled read nor the read after it called the debugger lost: the stall was not counted, so the
        // end had been seen for less than the bound when the exit came.
        Assert.Equal(StopReason.ProcessExited, stop?.Reason);
        Assert.True(Volatile.Read(ref reads) >= 3, $"the wait read the operating system {reads} times");
        Assert.Null(pump.LostStop);
        Assert.Empty(sink.Anomalies);
    }

    [Fact]
    public void AWaitThatIsLateOnEverySlice_StillCallsTheDebuggerLost()
    {
        // CI 49281575417 and 49297393811 (macOS x64, 2026-12-14): the verdict did not come within 30 s. On a machine
        // that is only slow, every 100 ms slice of the wait ends late, and when a late slice was not counted at all the
        // bound was never reached: on omega under 108 busy processes, 75% of the slices ended more than 100 ms late, and
        // the verdict test failed. Here every read of the operating system takes 250 ms, so every slice ends about
        // 150 ms past its length and one EndPoll. A late slice counts toward the bound up to that, and no further, so the
        // verdict comes after about ten slices, however late each one is. How long ten slices take still depends on the
        // machine: CI 49307818300 (macOS x64) needed about 3 s a slice, and the 30 s wait ran out.
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);
        pump.Start((_, _) => 0, () => { }, targetEnded: () => { Thread.Sleep(250); return true; }); // time: is tested, every slice ends late

        var clock = System.Diagnostics.Stopwatch.StartNew();
        StopInfo? stop = pump.WaitForStop(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        TimeSpan calledAt = clock.Elapsed;

        Assert.Equal(StopReason.DebuggerLost, stop?.Reason);
        Assert.True(stop!.ExitNotDelivered);
        Assert.True(calledAt >= CallbackPump.ExitDeliveryBound, $"the debugger was called lost after {calledAt}, before the bound");
        EngineAnomaly anomaly = Assert.Single(sink.Anomalies);
        Assert.Equal(AnomalyKind.ExitNotDelivered, anomaly.Kind);
    }

    [Fact]
    public void ATargetHeldAtAStop_IsNotCalledLost_ThoughItHasEnded()
    {
        // mscordbi delivers the exit of a target held at a stop only after the stop's Continue, so a wait meanwhile
        // proves nothing about the debugger.
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);
        bool ended = false;
        pump.Start((_, _) => 0, () => { }, targetEnded: () => Volatile.Read(ref ended));
        pump.OnCallback(CallbackKind.BreakpointHit, "Breakpoint", 0, 0x1234, 0);
        Assert.Equal(StopReason.Breakpoint, pump.WaitForStop(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken)?.Reason);

        Volatile.Write(ref ended, true);
        StopInfo? held = pump.WaitForStop(CallbackPump.ExitDeliveryBound + TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);

        Assert.Null(held);
        Assert.Null(pump.LostStop);
        Assert.Empty(sink.Anomalies);
    }

    [Fact]
    public void ARunningTarget_IsNotCalledLost()
    {
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);
        pump.Start((_, _) => 0, () => { }, targetEnded: () => false);

        Assert.Null(pump.WaitForStop(CallbackPump.ExitDeliveryBound + TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken));
        Assert.Null(pump.LostStop);
        Assert.Empty(sink.Anomalies);
    }

    [Fact]
    public void OnCallback_AfterDispose_IsDroppedWithoutThrowing()
    {
        var sink = new RecordingSink();
        var pump = new CallbackPump(sink);

        pump.Start((_, _) => 0, () => { });
        pump.Dispose();

        pump.OnCallback(CallbackKind.Informational, "ExitProcess", 0, 0, 0);

        Assert.DoesNotContain("ExitProcess", sink.Events);
    }

    [Fact]
    public void AStopParkedWhenItsTargetHasEnded_IsNotReportedLost_AtDispose()
    {
        // Finding 122: Abandon kills a target held at a stop, and the session then disposes the pump without continuing
        // that stop, since a Continue would send the gone target a request that waits for an answer (finding 105). The
        // parked worker's wait for a command then ends with the queue's completion. Nothing was lost, so nothing is
        // reported; every drhook_kill reported a WorkerSilentBreak before.
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);
        bool ended = false;
        pump.Start((_, _) => 0, () => { }, targetEnded: () => Volatile.Read(ref ended));

        pump.OnCallback(CallbackKind.BreakpointHit, "Breakpoint", 0, 0x1234, 0);
        StopInfo? stop = pump.WaitForStop(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Volatile.Write(ref ended, true); // the target is killed while it is held at the stop
        pump.Dispose();

        // Dispose may return before the worker answers it (2 s bound; macOS x64 CI, run 49004367525), and nothing reported
        // then would say nothing. So the worker's release is waited for first.
        Assert.Equal(StopReason.Breakpoint, stop?.Reason);
        Assert.True(SpinWait.SpinUntil(() => !pump.IsParked, TimeSpan.FromSeconds(10)), "The parked worker was not released.");
        Assert.Empty(sink.Anomalies);
    }

    [Fact]
    public void APauseStopParkedWhenItsTargetHasEnded_IsNotReportedLost_AtDispose()
    {
        // The same for the Pause stop that Abandon asks for when the target is running (finding 122, kill-running).
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);
        bool ended = false;
        pump.Start((_, _) => 0, () => { }, targetEnded: () => Volatile.Read(ref ended));

        pump.OnCallback(CallbackKind.Informational, "CreateProcess", 0, 0, 0); // the attach is answered
        pump.RequestPause();
        StopInfo? stop = pump.WaitForStop(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Volatile.Write(ref ended, true); // the target is killed while it is held at the Pause stop
        pump.Dispose();

        // As above: the worker's release is waited for before reading that nothing was reported.
        Assert.Equal(StopReason.Pause, stop?.Reason);
        Assert.True(SpinWait.SpinUntil(() => !pump.IsParked, TimeSpan.FromSeconds(10)), "The parked worker was not released.");
        Assert.Empty(sink.Anomalies);
    }

    [Fact]
    public void AStopParkedWhileItsTargetLives_IsReportedLost_AtDispose()
    {
        // The pump closed under a stop whose target is alive: the stop is lost, and the pump says so.
        var sink = new RecordingSink();
        using var pump = new CallbackPump(sink);
        pump.Start((_, _) => 0, () => { }, targetEnded: () => false);

        pump.OnCallback(CallbackKind.BreakpointHit, "Breakpoint", 0, 0x1234, 0);
        StopInfo? stop = pump.WaitForStop(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        pump.Dispose();

        // Dispose waits for the worker only up to its own bound (2 s). On a loaded runner the worker answered later (macOS
        // x64 CI, 2026-12-12, run 49004367525: the test took 2.2 s and nothing was reported yet), so the report is
        // waited for here, as IsParked_IsFalse_OnceDisposeReleasesAParkedWorker waits for the release.
        Assert.Equal(StopReason.Breakpoint, stop?.Reason);
        Assert.True(SpinWait.SpinUntil(() => { lock (sink.Anomalies) return sink.Anomalies.Count > 0; }, TimeSpan.FromSeconds(10)),
            "The lost stop was not reported.");
        EngineAnomaly anomaly = Assert.Single(sink.Anomalies);
        Assert.Equal(AnomalyKind.WorkerSilentBreak, anomaly.Kind);
    }
}
