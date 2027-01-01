// The continue-loop with stopping-event control (ADR-006 Phase 2; netcoredbg CallbacksQueue
// pattern, finding 12).
//
// ICorDebug callbacks arrive one at a time on mscordbi's event thread, and each synchronizes
// (stops) the debuggee until the debugger calls Continue. The callback thunks enqueue + return
// S_OK; a dedicated worker thread drains the queue:
//
//   - INFORMATIONAL callbacks (CreateThread, LoadModule, …) are surfaced to the user sink and
//     auto-continued — the firehose the continue-loop validated in increment 1.
//   - STOPPING callbacks (breakpoint hit, step complete, Debugger.Break) are NOT auto-continued.
//     The worker publishes a StopInfo, leaves the debuggee SYNCHRONIZED (frozen for inspection),
//     and blocks until the caller resumes. Resume carries a ResumeKind: plain Continue, or a
//     step — for which the resume handler creates an ICorDebugStepper on _stopThread (captured
//     here) before the Continue, and the step's completion arrives as a StepComplete stop.
//
// CallbackPump is the IManagedCallbackSink the host enqueues into; the user's IDebugEventSink
// receives the informational stream from the worker thread. Stop/resume form a rendezvous over
// two blocking queues so the single worker remains the only caller of Continue.

using System.Collections.Concurrent;

using SkyOmega.DrHook.Engine.Interop;

namespace SkyOmega.DrHook.Engine;

/// <summary>How the caller resumes a stopped debuggee: a plain continue, or a step (whose
/// completion arrives as a <see cref="StopReason.Step"/> stop).</summary>
/// <summary>How a stopped target goes on. <see cref="RunOn"/> is a continue from a stop that was not for the caller: a step that is
/// under way goes on. <see cref="Evaluate"/> lets an evaluation run, and <see cref="Keep"/> does so from another thread's stop, which has
/// its turn when the evaluation is over (ADR-023).</summary>
internal enum ResumeKind { Continue, RunOn, StepInto, StepOver, StepOut, Evaluate, Keep }

internal sealed class CallbackPump : IManagedCallbackSink, IDisposable
{
    private readonly BlockingCollection<CallbackEvent> _events = new();
    private readonly BlockingCollection<ResumeKind> _resume = new();
    private readonly BlockingCollection<StopInfo> _stops = new();
    private readonly IDebugEventSink _userSink;
    private Func<ResumeKind, nint, int>? _resumeHandler;
    private Func<nint, bool>? _isCurrentStep; // is this ICorDebugStepper the session's last step, not given up? Null: every step is
    private Func<CallbackEvent, StopInfo, StopInfo?>? _judge; // the session's say on a stop, before it is one (ADR-024). Null: it is one
    private Action? _pauseHandler;
    private Func<nint, bool>? _moduleHoldHandler; // ADR-011 Layer 2: one-shot entry-module hold on launch (null = no hold)
    private Action<nint, ResumeKind>? _arm;       // a step, without a Continue
    private Action? _othersNeeded;                // an evaluation is about to wait for a thread that stands still
    private Action<nint>? _moduleLoadHandler;     // full pending-breakpoints: bind pending breakpoints on each LoadModule (null = none)
    private Thread? _worker;
    private nint _stopThread;            // ICorDebugThread at the current stop — handed to the resume handler (for stepping)
    private nint _lastBreakpointPointer; // ICorDebugBreakpoint at the most recent BreakpointHit (0 otherwise) — for caller-thread policy lookup
    private int _disposed;               // 0 = live, 1 = disposed; atomic via Interlocked.Exchange (ENG-CP-1)
    private StopInfo? _lostStop;         // set once, when DebuggerError arrives or the session calls its debugger lost; never cleared
    private int _parked;                 // 1 while the worker holds the debuggee at a published stop (TakeResume)
    private int _detaching;              // 1 once the session's teardown has begun (ContinueUntilDetached); never cleared
    private int _pausesAsked;            // RequestPause's count; each PauseRequest carries its number in Detail
    private int _pausesAnswered;         // the pauses a stop that reached the caller has answered (AnswerPauses)

    /// <summary>True while the worker holds the debuggee at a stop it has published and waits for the command that
    /// resumes it: the process is synchronized, and no callback is being dispatched. A pause requested meanwhile queues
    /// behind the stop and is not served until the stop is resumed, so a caller that must know whether the debuggee
    /// is stopped now (Abandon, ADR-016 6.3) reads this instead of asking for a pause.</summary>
    public bool IsParked => Volatile.Read(ref _parked) == 1;

    // Publish a stop and park at it until the caller's command arrives. The debuggee is held from the moment its callback
    // came, so the flag is raised before the stop is visible: a caller that has taken the stop never reads the worker as
    // not parked. Take throws InvalidOperationException once Dispose completes the queue; the callers handle that as
    // before. They report the stop as lost (WorkerSilentBreak) only while the target lives: a dead target's session
    // disposes the pump without continuing the stop it is parked at, on purpose (finding 105; Abandon kills a target at
    // such a stop), and nothing is lost then (finding 122).
    private ResumeKind ParkAt(StopInfo stop)
    {
        Volatile.Write(ref _parked, 1);
        try
        {
            _stops.Add(stop);
            ResumeKind kind = _resume.Take();
            _evaluating = kind is ResumeKind.Evaluate or ResumeKind.Keep;
            return kind;
        }
        finally { Volatile.Write(ref _parked, 0); }
    }

    // The stops of other threads that came while an evaluation ran, and stand where they came: .NET would tell each at the next Continue, had it queued them still.
    // Each with the stop it was judged to be when it came: the judgment is made once. A step made of breakpoints is over when its end is judged, and judged again
    // the same hit is none of any step's (probe 170 on omega-windows, 2026-12-30: the step's end kept, and lost at its turn).
    private readonly Queue<(CallbackEvent Event, StopInfo Stop)> _kept = new();
    private bool _evaluating;

    /// <summary>The threads that stand at a kept stop. Only while the worker is parked at a stop.</summary>
    public IEnumerable<nint> ThreadsKept => _kept.Select(kept => kept.Event.Thread);

    /// <summary>The kept stops will not have their turn: each is told to <paramref name="tell"/>. Only while the worker is parked at a stop.</summary>
    public void GiveUpKept(Action<StopInfo, nint, nint> tell)
    {
        while (_kept.TryDequeue(out (CallbackEvent Event, StopInfo Stop) kept))
        {
            tell(kept.Stop, kept.Event.Thread, kept.Event.Breakpoint);
            Release(kept.Event);
        }
    }

    private static StopInfo AsStop(in CallbackEvent e) => e.Kind == CallbackKind.Exception ? new StopInfo(StopReason.Exception, (ExceptionStopKind)e.Detail) : new StopInfo(MapReason(e.Kind));

    /// <summary>The step under way is given up: its end, if kept, is no stop when its turn comes. The end of .NET's step is known by its stepper at its turn (the worker); the
    /// end of a step made of breakpoints is a breakpoint's hit judged when it came, and is taken out here. On the worker's thread, or while it is parked at a stop.</summary>
    public void ForgetKeptStepEnd()
    {
        for (int left = _kept.Count; left > 0; left--)
        {
            (CallbackEvent Event, StopInfo Stop) kept = _kept.Dequeue();
            if (kept is { Event.Kind: CallbackKind.BreakpointHit, Stop.Reason: StopReason.Step }) Release(kept.Event);
            else _kept.Enqueue(kept);
        }
    }

    private static void Release(in CallbackEvent e)
    {
        foreach (nint held in (nint[])[e.Thread, e.Breakpoint, e.Stepper])
            if (held != 0) RuntimeNavigation.Release(held);
    }

    private IEnumerable<(CallbackEvent Event, StopInfo? KeptAs)> Events()
    {
        while (true)
        {
            if (!_evaluating && _kept.TryDequeue(out (CallbackEvent Event, StopInfo Stop) kept))
            {
                yield return (kept.Event, kept.Stop);
                Release(kept.Event);
                continue;
            }
            if (!_events.TryTake(out CallbackEvent next, Timeout.Infinite)) yield break;
            yield return (next, null);
        }
    }

    // Every way on from an event: the target is continued, unless a kept stop is next at this same halt. A step is then armed, and that stop interrupts it.
    private void GoOn(ResumeKind kind, nint thread)
    {
        if (_evaluating || _kept.Count == 0) _resumeHandler!(kind is ResumeKind.Evaluate or ResumeKind.Keep ? ResumeKind.Continue : kind, thread);
        else if (kind is ResumeKind.StepInto or ResumeKind.StepOver or ResumeKind.StepOut) _arm!(thread, kind);
    }

    // Hold the debuggee at an informational callback, as a stop that names no thread, until the caller arms its breakpoints
    // and resumes it. False when the worker ends instead: the session was disposed at the hold, or its debugger is lost.
    private bool HoldUntilResumed(StopReason reason, string operation)
    {
        _stopThread = 0;
        ResumeKind kind;
        try { kind = ParkAt(new StopInfo(reason)); }
        catch (InvalidOperationException)
        {
            if (_targetEnded?.Invoke() != true) // a stop parked when its target ended is not lost (ParkAt)
                _userSink.OnAnomaly(new EngineAnomaly(
                    DateTimeOffset.UtcNow, AnomalyKind.WorkerSilentBreak, "pump-worker", operation,
                    Observed: $"_resume.Take threw with an {reason} hold pending",
                    Expected: "caller arms its breakpoint and resumes"));
            return false;
        }
        if (Volatile.Read(ref _lostStop) is not null) return false;
        GoOn(kind, 0);
        return true;
    }

    public CallbackPump(IDebugEventSink userSink) => _userSink = userSink;

    /// <summary>The ICorDebugThread at the current stop (0 if never stopped). Set by the worker
    /// before it publishes the stop; visible to a caller after <see cref="WaitForStop"/> returns
    /// (the stop-queue hand-off establishes the happens-before). For inspection (frames/vars).</summary>
    public nint StopThread => _stopThread;

    /// <summary>The ICorDebugBreakpoint pointer for the most recent <see cref="CallbackKind.BreakpointHit"/>
    /// stop (0 if the most recent stop was not a breakpoint hit). Set by the worker on each BreakpointHit
    /// before the stop is published; visible to a caller after <see cref="WaitForStop"/> returns. Used by
    /// the caller-thread breakpoint-policy evaluation in <see cref="DebugSession.WaitForStop"/> to look up
    /// the entry that fired (ADR-010 Increment 2c, refactored to caller-thread evaluation so policy
    /// conditions can themselves trigger func-eval without deadlocking the pump worker).</summary>
    public nint LastBreakpointPointer => _lastBreakpointPointer;

    /// <summary>The <see cref="StopReason.DebuggerLost"/> stop once mscordbi has sent <c>DebuggerError</c>, else null.
    /// Set once by the worker and never cleared: from then on the debugger is unusable for this process, and no native
    /// call may be made on it (only <c>ICorDebugProcess::GetID</c> is documented as safe).</summary>
    public StopInfo? LostStop => Volatile.Read(ref _lostStop);

    /// <summary>The session's end once the pump has it, else null: <see cref="LostStop"/>, or
    /// <see cref="StopReason.ProcessExited"/> once mscordbi has delivered <c>ExitProcess</c>. Never cleared: nothing else
    /// can come.</summary>
    public StopInfo? End => LostStop ?? (Volatile.Read(ref _exitPublished) == 1 ? new StopInfo(StopReason.ProcessExited) : null);

    // Set when mscordbi dispatches the session's CreateProcess callback. Never disposed: a ManualResetEventSlim that
    // was never waited on with a timeout long enough to allocate its kernel handle needs no disposal, and a wait after
    // the pump's Dispose must still work.
    private readonly ManualResetEventSlim _processCreated = new(false);

    /// <summary>Waits until mscordbi has dispatched this session's <c>CreateProcess</c> callback, up to
    /// <paramref name="timeout"/>; true once it has (finding 110). For an attach that callback is the first of the
    /// "fake attach events", and mscordbi dispatches it only after it has finished queueing them all, on its event
    /// thread with the process lock released; a <c>Detach</c> before then can neuter the process under that thread.
    /// A launch gets a real CreateProcess at startup.</summary>
    public bool WaitForProcessCreated(TimeSpan timeout) => _processCreated.Wait(timeout);

    private readonly ManualResetEventSlim _firstModule = new(false); // never disposed, as _processCreated

    /// <summary>Waits until mscordbi has told of the target's first module, .NET's own library, up to <paramref name="timeout"/>; true once it has. None of the
    /// program's code has run before that.</summary>
    public bool WaitForFirstModule(TimeSpan timeout) => _firstModule.Wait(timeout);

    /// <summary>Enqueue side — invoked by the callback thunks on mscordbi's event thread.
    /// Returns immediately so the event thread is never blocked.</summary>
    public void OnCallback(CallbackKind kind, string name, nint appDomain, nint thread, int detail, nint breakpoint = 0, uint errorCode = 0, nint stepper = 0)
    {
        // First, before any disposed check: the teardown waits on this whether or not the pump still runs.
        if (name == "CreateProcess") _processCreated.Set();
        else if (name == "LoadModule") _firstModule.Set();

        if (kind == CallbackKind.DebuggerError)
        {
            // ICorDebugManagedCallback.DebuggerError: "debugging services have been disabled due to an error". Only
            // ICorDebugProcess::GetID may be called afterwards; "all other methods, including ICorDebug::Terminate,
            // should not be called". That overrides the general rule that each callback must Continue.
            // Published here, on mscordbi's thread, not by the worker: the worker may be parked at a stop (a command at
            // a stop is what times out into DebuggerError) and would not read the queue until the caller resumes, and
            // its resume is a Continue. Managed work only, O(1): no native call.
            var error = new DebuggerErrorInfo(detail, errorCode);
            if (Interlocked.CompareExchange(ref _lostStop, new StopInfo(StopReason.DebuggerLost, DebuggerError: error), null) is not null)
                return; // only the first loss is kept; nothing more is done
            _userSink.OnEvent(name);
            _userSink.OnAnomaly(new EngineAnomaly(
                DateTimeOffset.UtcNow, AnomalyKind.DebuggerError, "mscordbi", "OnCallback (DebuggerError)",
                Observed: $"DebuggerError errorHR 0x{detail:X8}, errorCode {errorCode}: debugging services for the process are disabled",
                Expected: "no DebuggerError (mscordbi keeps debugging services enabled)",
                Context: new Dictionary<string, string>
                {
                    ["errorHR"] = $"0x{detail:X8}",
                    ["errorCode"] = errorCode.ToString(System.Globalization.CultureInfo.InvariantCulture),
                }));
            WakeOnLoss(new CallbackEvent(kind, name, appDomain, thread, detail, breakpoint, errorCode));
            return;
        }
        try
        {
            _events.Add(new CallbackEvent(kind, name, appDomain, thread, detail, breakpoint, errorCode, stepper));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // Shutdown race: the queue stopped accepting or was disposed while a late callback
            // was still arriving. Drop it — the session is tearing down.
            // EA capture (LateCallback): surface the rate/kind so detach-contract violations
            // (C-DRAIN-CB / C-DRAIN-EXIT per finding 54) become visible rather than silent.
            // A target that has ended is no such violation: mscordbi tells its end (ExitProcess), and the session's
            // teardown closes the queue first and then gives it time to do so (ExitWorkSettleMs). There is no target left
            // to continue. On a slow machine it comes after the queue has closed (CI 51166988440, macOS x64, after a kill).
            if (_targetEnded?.Invoke() == true) return;
            _userSink.OnAnomaly(new EngineAnomaly(
                DateTimeOffset.UtcNow, AnomalyKind.LateCallback, "mscordbi", "OnCallback",
                Observed: $"{ex.GetType().Name} after queue {(ex is ObjectDisposedException ? "disposed" : "completed")}",
                Expected: "queue accepting Adds (session live)",
                Context: new Dictionary<string, string> { ["callbackKind"] = kind.ToString(), ["callbackName"] = name }));
        }
    }

    // Once the loss is recorded in _lostStop, wake everything that could otherwise make a native call or wait for one: a
    // caller blocked in WaitForStop, a worker parked at a stop (whose resume would be a Continue; it sees the loss and
    // ends without continuing), and an idle worker (wake is the event that ends its wait). Managed work only, O(1).
    private void WakeOnLoss(CallbackEvent wake)
    {
        try
        {
            _stops.Add(Volatile.Read(ref _lostStop)!);
            _resume.Add(ResumeKind.Continue);
            _events.Add(wake);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // Pump already torn down: the loss is still recorded in _lostStop, which is all a later caller reads.
        }
    }

    /// <summary>Record the debugger as lost for a launched target whose runtime never answered it. The session was not handed out, and the launch that is made
    /// again tells of it (<see cref="AnomalyKind.LaunchRepeated"/>), so nothing is told here.</summary>
    public void LoseUnheard()
    {
        if (Interlocked.CompareExchange(ref _lostStop, new StopInfo(StopReason.DebuggerLost, DetachNotAnswered: true), null) is null)
            WakeOnLoss(new CallbackEvent(CallbackKind.Informational, "LaunchNotAnswered", 0, 0, 0));
    }

    /// <summary>Record the debugger as lost because the target did not answer the requests of a detach. Called by the session's
    /// teardown, whose request is still waiting inside mscordbi: from here on neither it nor this pump makes a native call.</summary>
    public void LoseByUnansweredDetach(int processId, TimeSpan waited)
    {
        if (Interlocked.CompareExchange(ref _lostStop, new StopInfo(StopReason.DebuggerLost, DetachNotAnswered: true), null) is not null)
            return; // another loss came first; it is the one kept
        _userSink.OnAnomaly(new EngineAnomaly(
            DateTimeOffset.UtcNow, AnomalyKind.DetachNotAnswered, "mcp-request", "DetachSynchronized",
            Observed: $"target {processId} did not answer the requests of a detach within {waited.TotalSeconds:0} s",
            Expected: "the target's runtime answers the requests to stop and to let go, and the debugger detaches",
            Context: new Dictionary<string, string>
            {
                ["pid"] = processId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["boundMs"] = waited.TotalMilliseconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture),
            }));
        WakeOnLoss(new CallbackEvent(CallbackKind.Informational, "DetachNotAnswered", 0, 0, 0));
    }

    private long _insideStopSince; // Stopwatch timestamp at which the worker called the pause handler (.NET's Stop), 0 once it has returned

    /// <summary>How long the worker has stood inside the pause handler, .NET's <c>ICorDebugController::Stop</c>, which returns when the target
    /// has halted; null while it is not there. Every native call of the session's waits behind such a request.</summary>
    public TimeSpan? InsideStopFor => Volatile.Read(ref _insideStopSince) is var since and not 0 ? System.Diagnostics.Stopwatch.GetElapsedTime(since) : null;

    /// <summary>Record the debugger as lost because the target did not halt when the session asked it to, while an evaluation ran. The
    /// worker may stand inside the request still (<see cref="InsideStopFor"/>): from here on neither it nor the session makes a native
    /// call, and a halt that comes later is told to nobody. <paramref name="thread"/> is the thread that keeps the target from halting,
    /// where one was read.</summary>
    public void LoseByUnansweredHalt(int processId, TimeSpan waited, ThreadAtNoInstruction? thread)
    {
        TimeSpan? insideStop = InsideStopFor;
        if (Interlocked.CompareExchange(ref _lostStop, new StopInfo(StopReason.DebuggerLost, HaltNotAnswered: true, ThreadAtNoInstruction: thread), null) is not null)
            return; // another loss came first; it is the one kept
        var context = new Dictionary<string, string>
        {
            ["pid"] = processId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["boundMs"] = waited.TotalMilliseconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture),
            ["insideStopMs"] = insideStop?.TotalMilliseconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture) ?? "none",
        };
        if (thread is not null)
        {
            context["osThreadId"] = thread.OsThreadId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            context["address"] = "0x" + thread.Address.ToString("X", System.Globalization.CultureInfo.InvariantCulture);
        }
        _userSink.OnAnomaly(new EngineAnomaly(
            DateTimeOffset.UtcNow, AnomalyKind.HaltNotAnswered, "mcp-request", "Halt",
            Observed: $"target {processId} did not halt within {waited.TotalSeconds:0} s of the session's request, made while an evaluation ran; "
                + (insideStop is null ? "the pump's worker had not come to the request" : "the pump's worker stands inside ICorDebugController::Stop, which has not returned")
                + (thread is null ? "" : $"; its thread {thread.OsThreadId} runs at 0x{thread.Address:X}, where there is no instruction"),
            Expected: "the target's runtime brings its threads to a halt and answers (within milliseconds in probe 138)",
            Context: context));
        WakeOnLoss(new CallbackEvent(CallbackKind.Informational, "HaltNotAnswered", 0, 0, 0));
    }

    /// <summary>Record the debugger as lost because a thread of the target runs where there is no instruction: the target can neither halt
    /// nor end, and a request that needs its halt would never return. Nothing was asked of .NET to find it, and nothing is asked from here on.</summary>
    public void LoseByThreadAtNoInstruction(int processId, ThreadAtNoInstruction thread)
    {
        if (Interlocked.CompareExchange(ref _lostStop, new StopInfo(StopReason.DebuggerLost, ThreadAtNoInstruction: thread), null) is not null)
            return; // another loss came first; it is the one kept
        _userSink.OnAnomaly(new EngineAnomaly(
            DateTimeOffset.UtcNow, AnomalyKind.ThreadAtNoInstruction, "mcp-request", "WaitForStop",
            Observed: $"a wait for a stop of target {processId} ended with none, and its thread {thread.OsThreadId} runs at 0x{thread.Address:X}, "
                + "where there is no instruction, and has raised \"illegal instruction\" there already",
            Expected: "every thread of the target runs instructions, and comes to a place where the runtime can halt it",
            Context: new Dictionary<string, string>
            {
                ["pid"] = processId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["osThreadId"] = thread.OsThreadId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["address"] = "0x" + thread.Address.ToString("X", System.Globalization.CultureInfo.InvariantCulture),
            }));
        WakeOnLoss(new CallbackEvent(CallbackKind.Informational, "ThreadAtNoInstruction", 0, 0, 0));
    }

    /// <summary>How long mscordbi is given to deliver <c>ExitProcess</c> once the target has ended, as the operating
    /// system shows it, while the pump dispatches callbacks (ADR-016 6.8). Once the target was gone, <c>ProcessExited</c>
    /// came within 175 ms or not within 30 s (findings 104, 105); within 0 to 138 ms in finding 106, whose worker called
    /// every loss at 2 s and no false one. It is counted in the time the wait ran: a stall of the waiting thread is not
    /// counted (<see cref="LossByUndeliveredExit"/>).</summary>
    internal static readonly TimeSpan ExitDeliveryBound = TimeSpan.FromSeconds(2);

    // How often a wait reads the operating system for the target's end.
    private static readonly TimeSpan EndPoll = TimeSpan.FromMilliseconds(100);

    private bool _holdAtCreateProcess; // an attach that holds its target (DebugSession.AttachHeld)
    private Func<bool>? _targetEnded; // reads the operating system: has the target ended? Null: the session has no way to know
    private int _exitPublished;       // 1 once the worker has published ProcessExited
    private long _endSeenAt;          // Stopwatch timestamp of the first wait that saw the target ended and nothing delivered; 0 = none

    // The session's own verdict, ADR-016 6.8: the target has ended, as the operating system shows it, and mscordbi has
    // delivered no ExitProcess within ExitDeliveryBound while the pump was dispatching. Finding 105: a request mscordbi
    // started while the target was alive waits for a reply that never comes, and nothing in its PAL notices the death.
    // The debugger is then lost as surely as after DebuggerError, and its teardown would wait in the same request
    // (finding 103), so the loss is recorded the same way and the session makes no further native call. A worker held at
    // a stop is not dispatching: mscordbi waits for its Continue before it delivers the exit, so no verdict is made then.
    // Read on the caller's thread, between waits, after the slice of the wait that began at sliceStarted.
    // A check that comes more than EndPoll after its slice should have ended says that this thread did not run for the
    // time past that, and the process it is in may not have either, mscordbi's threads with it. That time is not counted
    // toward the bound, so the pump has time to publish an exit that was on its way before a verdict. CI 46166330861
    // (macOS x64): a stall of about 2 s within a 500 ms wait called the debugger lost before the exit it was then given
    // could come. The slice itself, up to its length and one EndPoll, is counted: on a machine that is only slow every
    // slice is late, and when a late slice was not counted at all the bound was never reached. CI 49281575417 and
    // 49297393811 (macOS x64, 2026-12-14) came to no verdict within 30 s; on omega under 108 busy processes 75% of the
    // slices ended more than EndPoll late, and 1.5 s of 20 s was counted.
    private StopInfo? LossByUndeliveredExit(long sliceStarted, TimeSpan slice)
    {
        if (_targetEnded is not { } ended || IsParked || Volatile.Read(ref _exitPublished) == 1 || !ended())
        {
            _endSeenAt = 0;
            return null;
        }
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_endSeenAt == 0) { _endSeenAt = now; return null; }
        TimeSpan pastTheSlice = System.Diagnostics.Stopwatch.GetElapsedTime(sliceStarted, now) - (slice + EndPoll);
        if (pastTheSlice > TimeSpan.Zero)
            _endSeenAt += (long)(pastTheSlice.TotalSeconds * System.Diagnostics.Stopwatch.Frequency); // the stall is not counted
        TimeSpan waited = System.Diagnostics.Stopwatch.GetElapsedTime(_endSeenAt, now);
        if (waited < ExitDeliveryBound) return null;

        if (Interlocked.CompareExchange(ref _lostStop, new StopInfo(StopReason.DebuggerLost, ExitNotDelivered: true), null) is not null)
            return Volatile.Read(ref _lostStop); // a DebuggerError came first; it is the loss kept
        _userSink.OnAnomaly(new EngineAnomaly(
            DateTimeOffset.UtcNow, AnomalyKind.ExitNotDelivered, "mcp-request", "WaitForStop",
            Observed: $"the target has ended, as the operating system shows it, and mscordbi delivered no ExitProcess within {waited.TotalMilliseconds:0} ms",
            Expected: $"ProcessExited within {ExitDeliveryBound.TotalSeconds:0} s of the target's end (findings 104, 106: within 175 ms)",
            Context: new Dictionary<string, string>
            {
                ["waitedMs"] = waited.TotalMilliseconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture),
                ["boundMs"] = ExitDeliveryBound.TotalMilliseconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture),
            }));
        WakeOnLoss(new CallbackEvent(CallbackKind.Informational, "ExitNotDelivered", 0, 0, 0));
        return Volatile.Read(ref _lostStop);
    }

    /// <summary>Begin draining. Call once the process controller exists (after
    /// DebugActiveProcess). <paramref name="resume"/> resumes the debuggee for a given
    /// <see cref="ResumeKind"/> and stop thread — for a step it sets up the stepper, then
    /// Continues — and returns the Continue HRESULT. <paramref name="pause"/> synchronizes the
    /// running debuggee (calls <c>ICorDebugController.Stop(0)</c>) when the worker receives a
    /// <see cref="CallbackKind.PauseRequest"/>; both controller operations are owned by this
    /// single worker thread.
    /// <paramref name="targetEnded"/> reads the operating system for the target's end, for the session's own verdict
    /// on a lost debugger (<see cref="ExitDeliveryBound"/>); null when the session has no way to know.
    /// <paramref name="holdAtCreateProcess"/> holds the debuggee at mscordbi's first callback, as a
    /// <see cref="StopReason.Attached"/> stop, until the caller resumes it.
    /// <paramref name="isCurrentStep"/> tells the session's last step from one it has given up, whose end is no stop.
    /// <paramref name="judge"/> is asked at every other stopping callback for the stop it is, or null for none.</summary>
    public void Start(Func<ResumeKind, nint, int> resume, Action pause, Func<nint, bool>? moduleHold = null, Action<nint>? moduleLoad = null, Func<bool>? targetEnded = null, bool holdAtCreateProcess = false, Func<nint, bool>? isCurrentStep = null, Func<CallbackEvent, StopInfo, StopInfo?>? judge = null, Action? othersNeeded = null, Action<nint, ResumeKind>? arm = null)
    {
        _resumeHandler = resume;
        _isCurrentStep = isCurrentStep;
        _judge = judge;
        _othersNeeded = othersNeeded;
        _arm = arm;
        _pauseHandler = pause;
        _moduleHoldHandler = moduleHold;
        _moduleLoadHandler = moduleLoad;
        _targetEnded = targetEnded;
        _holdAtCreateProcess = holdAtCreateProcess;
        // Explicit 1 MB maxStackSize — cross-platform substrate consistency (ENG-STK-2).
        // Defends against platform-default variance (Windows 1 MB / macOS secondary 512 KB /
        // Linux 8 MB) and future JIT/inlining variance across CoreCLR releases. Pump work is
        // ~5 KB worst case; the headroom is for user-sink growth.
        _worker = new Thread(Pump, maxStackSize: 1024 * 1024) { IsBackground = true, Name = "DrHook.CallbackPump" };
        _worker.Start();
    }

    /// <summary>Block until the next stop (or process exit), up to <paramref name="timeout"/>.
    /// Returns null on timeout (the debuggee is still running). A <see cref="StopReason.ProcessExited"/>
    /// result means the session is over. Once it has come, or the debugger is lost (<see cref="End"/>), returns that stop
    /// at once, every time: nothing else can come. The debugger is lost when mscordbi sends <c>DebuggerError</c>, or when
    /// the target has ended and mscordbi has delivered no <c>ExitProcess</c> within <see cref="ExitDeliveryBound"/>,
    /// which the wait reads from the operating system every <see cref="EndPoll"/>.</summary>
    public StopInfo? WaitForStop(TimeSpan timeout) => WaitForStop(timeout, CancellationToken.None);

    /// <summary>As <see cref="WaitForStop(TimeSpan)"/>, and <paramref name="cancel"/> ends the wait: once it is
    /// cancelled, a wait that finds no stop within its next <see cref="EndPoll"/> throws
    /// <see cref="OperationCanceledException"/>. A stop or a loss that has come is returned first. A debugger worker
    /// cancels the wait of the request it runs when its end is asked for, so that its session ends as drhook_stop ends
    /// it (ADR-016 6.7, finding 116).</summary>
    public StopInfo? WaitForStop(TimeSpan timeout, CancellationToken cancel)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        Volatile.Write(ref _waitingChangedAt, started);
        Volatile.Write(ref _waiting, 1);
        try
        {
            return WaitForStopMarked(timeout, started, cancel);
        }
        finally
        {
            Volatile.Write(ref _waiting, 0);
            Volatile.Write(ref _waitingChangedAt, System.Diagnostics.Stopwatch.GetTimestamp());
        }
    }

    private int _waiting;            // 1 while a caller waits in WaitForStop
    private long _waitingChangedAt;  // Stopwatch timestamp of the last start or end of such a wait

    /// <summary>True while a caller waits for the target: for a stop, or for an evaluation's end, each bounded by its
    /// own timeout. Everything else a session does is debugger work. Read from any thread, for drhook-mcp's health
    /// requests (ADR-016 6.8).</summary>
    public bool IsWaiting => Volatile.Read(ref _waiting) == 1;

    /// <summary>The <see cref="System.Diagnostics.Stopwatch"/> timestamp at which the last wait for the target started or
    /// ended; 0 before the first.</summary>
    public long WaitingChangedAt => Volatile.Read(ref _waitingChangedAt);

    private StopInfo? WaitForStopMarked(TimeSpan timeout, long started, CancellationToken cancel)
    {
        while (true)
        {
            if (End is { } end) return end;
            TimeSpan remaining = timeout - System.Diagnostics.Stopwatch.GetElapsedTime(started);
            if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
            TimeSpan slice = remaining < EndPoll ? remaining : EndPoll;
            long sliceStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                if (_stops.TryTake(out StopInfo? stop, (int)slice.TotalMilliseconds))
                    return Volatile.Read(ref _lostStop) ?? stop; // a stop taken just as the loss was published yields to it
            }
            catch (ObjectDisposedException)
            {
                return Volatile.Read(ref _lostStop); // session torn down; null unless the debugger was lost
            }
            if (LossByUndeliveredExit(sliceStarted, slice) is { } undelivered) return undelivered;
            if (cancel.IsCancellationRequested) throw new OperationCanceledException("The wait for a stop was cancelled before one came.", cancel);
            if (remaining == TimeSpan.Zero) return null;
        }
    }

    /// <summary>Resume a stopped debuggee. The command is consumed by the worker parked at the
    /// current stop; harmless if called when not stopped (it queues for the next park).</summary>
    public void Resume() => Enqueue(ResumeKind.Continue);

    /// <summary>Let an evaluation run, from the stop it was set up at or one that came while it ran.</summary>
    public void Evaluate() => Enqueue(ResumeKind.Evaluate);

    /// <summary>As <see cref="Evaluate"/>, from another thread's stop, which has its turn when the evaluation is over. That thread must stand still until then.</summary>
    public void Keep() => Enqueue(ResumeKind.Keep);

    /// <summary>As <see cref="Resume"/>, from a stop that was not for the caller: a step under way goes on.</summary>
    public void RunOn() => Enqueue(ResumeKind.RunOn);

    /// <summary>Make <paramref name="thread"/> the thread of the current stop: a stop of its own came while an evaluation ran, and is
    /// told now. 0 for a stop that came on a thread of the runtime's own, which runs none of the program's code. Only while the worker is
    /// parked at a stop.</summary>
    public void StopAt(nint thread) => _stopThread = thread;

    /// <summary>Step into calls; completion surfaces as a <see cref="StopReason.Step"/> stop.</summary>
    public void StepInto() => EnqueueStep(ResumeKind.StepInto);

    /// <summary>Step over calls; completion surfaces as a <see cref="StopReason.Step"/> stop.</summary>
    public void StepOver() => EnqueueStep(ResumeKind.StepOver);

    /// <summary>Step out of the current frame; completion surfaces as a <see cref="StopReason.Step"/> stop.</summary>
    public void StepOut() => EnqueueStep(ResumeKind.StepOut);

    /// <summary>A step runs on one thread, the one the stop names. A Pause stop, the entry-module hold and a stop on a thread of the runtime's
    /// own (finding 174) name none: every thread is halted, and none of the program's stopped the process. A step there is refused, and the target stays at the
    /// stop. Until 2026-12-15 it went on to the resume handler, which asked thread 0 for a stepper: a
    /// <see cref="NullReferenceException"/> on this worker, which ended it.</summary>
    private void EnqueueStep(ResumeKind kind)
    {
        if (_stopThread == 0)
            throw new InvalidOperationException(
                "This stop names no thread to step: every thread is halted, and none of the program's own stopped it. "
                + "Continue, or set a breakpoint and continue to it, to stop on a thread.");
        Enqueue(kind);
    }

    /// <summary>Request a caller-initiated synchronization (AsyncBreak). The worker calls the
    /// pause handler (<c>ICorDebugController.Stop</c>) and publishes a <see cref="StopReason.Pause"/>
    /// stop; the caller pulls it via <see cref="WaitForStop"/> and resumes via <see cref="Resume"/>
    /// like any other stop. Asked before the target has answered the attach, it holds the target at that answer.</summary>
    public void RequestPause()
    {
        try
        {
            _events.Add(new CallbackEvent(CallbackKind.PauseRequest, "Pause", 0, 0, Interlocked.Increment(ref _pausesAsked)));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // Shutdown race — pause request dropped.
            _userSink.OnAnomaly(new EngineAnomaly(
                DateTimeOffset.UtcNow, AnomalyKind.LateCallback, "mcp-request", "RequestPause",
                Observed: $"{ex.GetType().Name} after queue {(ex is ObjectDisposedException ? "disposed" : "completed")}",
                Expected: "queue accepting Adds (session live)"));
        }
    }

    /// <summary>A stop has reached the caller: it answers every pause asked before it, since the target is stopped, as
    /// they asked. A pause still queued behind that stop is then dropped, not served when the stop is resumed. Until
    /// 2026-12-15 it was served: the next step or continue ended at a Pause stop, and a step's stepper stayed armed
    /// for a later continue (DrHook audit, item 3).</summary>
    public void AnswerPauses() => Volatile.Write(ref _pausesAnswered, Volatile.Read(ref _pausesAsked));

    /// <summary>ADR-016 6.6: the session's teardown has begun. From now on the worker continues the stop it is parked at,
    /// if any, and every callback it receives, and publishes no stop. It binds no pending breakpoint, holds at no module
    /// load and serves no pause, since the session is removing its breakpoints and detaching.
    ///
    /// The session calls this once it has synchronized a live target with its own <c>Stop</c>, and disposes the pump
    /// only after it has detached. Until the detach mscordbi can still dispatch a callback, and every callback holds the
    /// target until it is continued. With the session's <c>Stop</c> outstanding, a <c>Continue</c> returns at once and
    /// leaves the target synchronized, sending it nothing ("Every stop or event must be matched by a corresponding
    /// Continue. m_stopCount counts outstanding stopping events along with calls to Stop",
    /// <c>CordbProcess::ContinueInternal</c>, release/10.0). And the detach needs the target synchronized. Not for a
    /// target that has gone: there is no <c>Stop</c> of the session's own then, and a <c>Continue</c> would send the
    /// gone target a request that waits for its answer (finding 105). Until 2026-11-24 the session disposed the pump
    /// first, so a callback that came before the session's <c>Stop</c> was neither queued nor continued: one in almost
    /// every detach of a busy target (finding 102).</summary>
    public void ContinueUntilDetached()
    {
        Volatile.Write(ref _detaching, 1);
        // A worker parked at a stop takes this and continues it. Otherwise nothing takes it: the worker parks no more.
        Enqueue(ResumeKind.Continue);
    }

    private bool Detaching => Volatile.Read(ref _detaching) == 1;

    private void Enqueue(ResumeKind kind)
    {
        try
        {
            _resume.Add(kind);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // Disposed — nothing to resume.
        }
    }

    private void Pump()
    {
        // EA capture (WorkerException, Probe 45 target): wrap the entire pump loop so an
        // exception out of _resumeHandler / _pauseHandler doesn't kill the worker silently.
        // Worker still exits on unhandled exception (session is non-recoverable per finding 53)
        // but the substrate's signal goes out first.
        int pauseBeforeTheAnswer = 0; // the number of a pause asked before the target had answered the attach
        try
        {
            foreach ((CallbackEvent e, StopInfo? keptAs) in Events())
            {
                // The debugger is lost (DebuggerError, published by OnCallback): end without another native call.
                // Checked before every event and again before every handler call below, since the loss can be
                // published on mscordbi's thread at any moment.
                if (Volatile.Read(ref _lostStop) is not null) break;
                if (e.Kind == CallbackKind.Informational)
                {
                    _userSink.OnEvent(e.Name);
                    // ADR-016 6.4: the event was passed on to the target (ManagedCallbackHost answers S_FALSE), and the
                    // operator is told, since what the target does next is its answer to it. Continued below like any
                    // other informational event.
                    if (e.Name == "ControlCTrap")
                        _userSink.OnAnomaly(new EngineAnomaly(
                            DateTimeOffset.UtcNow, AnomalyKind.ConsoleControlEvent, "pump-worker", "ControlCTrap",
                            Observed: "CTRL+C or CTRL+BREAK reached the target while it was debugged; DrHook passed it on to the target",
                            Expected: "the target's own console handlers answer it, or none does and Windows ends the target with exit code 0xC000013A"));
                    if (e.Name == "ExitProcess")
                    {
                        // The debuggee is gone — clear the stale stop-thread pointer. Otherwise
                        // StopThread keeps returning the last stop's now-dead ICorDebugThread, and a
                        // post-exit GetStackFrames walks it past WalkManagedFrames' (pThread == 0)
                        // guard, dereferencing a released thread → NRE (finding 77).
                        _stopThread = 0;
                        Volatile.Write(ref _exitPublished, 1); // before the stop is visible: a waiter that reads none yet makes no verdict
                        _stops.TryAdd(new StopInfo(StopReason.ProcessExited)); // wake any waiter
                        if (Volatile.Read(ref _lostStop) is not null) break;
                        GoOn(ResumeKind.Continue, 0);
                    }
                    else if (e.Name == "CreateProcess" && !Detaching && (_holdAtCreateProcess || pauseBeforeTheAnswer > Volatile.Read(ref _pausesAnswered)))
                    {
                        // Finding 135: mscordbi tells an attach's events one by one, each after the Continue of the one
                        // before, with the target synchronized; it runs only after the last. Held at the first, it runs no
                        // code before the caller has set its breakpoints. A pause asked for after the attach came too late
                        // on a loaded machine: the target had done its only work and ended (CI 51172818917, Linux arm64).
                        if (!HoldUntilResumed(_holdAtCreateProcess ? StopReason.Attached : StopReason.Pause, "Pump (attach hold)")) break;
                    }
                    else if (e.Name == "LoadModule")
                    {
                        // Full pending-breakpoints: bind any pending breakpoint whose module just
                        // loaded, before auto-continuing — so a breakpoint in a lazily-loaded module is
                        // armed the instant its module appears, before the process runs past the code.
                        if (Volatile.Read(ref _lostStop) is not null) break;
                        // Detaching (ADR-016 6.6): the session is removing its breakpoints, so none is bound, and
                        // nothing is held.
                        if (!Detaching) _moduleLoadHandler?.Invoke(e.Breakpoint);
                        // ADR-011 Layer 2 hold-gate: one-shot hold at the launch entry assembly's load
                        // — modules loaded, before main — so the caller can arm breakpoints (bound or
                        // pending) before the process runs. Park like a STOPPING event until resumed.
                        if (!Detaching && _moduleHoldHandler is { } hold && hold(e.Breakpoint))
                        {
                            if (!HoldUntilResumed(StopReason.EntryModuleLoaded, "Pump (entry-module hold)")) break;
                        }
                        else
                        {
                            if (Volatile.Read(ref _lostStop) is not null) break;
                            GoOn(ResumeKind.Continue, 0);
                        }
                    }
                    else
                    {
                        if (Volatile.Read(ref _lostStop) is not null) break;
                        if (e.Name == "CustomNotification") _othersNeeded?.Invoke();
                        GoOn(ResumeKind.Continue, 0);
                    }
                }
                else if (e.Kind == CallbackKind.PauseRequest)
                {
                    // Caller-initiated synchronization. We synchronize the running debuggee here
                    // (the controller's Stop is the sole counterpart of Continue, both owned by this
                    // worker), then surface a Pause stop and park at _resume.Take like any other stop.
                    if (Volatile.Read(ref _lostStop) is not null) break;
                    // Read before Detaching, so that a pause is served only if the attach was answered before the teardown began. Read after
                    // it, a teardown and an answer that both came between the two reads had the pause served, and a Pause stop published,
                    // after ContinueUntilDetached had returned (CI 52680369503, macOS arm64; 4 of 690,426 rounds on omega, 2026-12-30).
                    bool answered = _processCreated.IsSet;
                    // Detaching (ADR-016 6.6): the session has synchronized the target itself, and a request is not a
                    // callback, so there is nothing to continue.
                    if (Detaching) continue;
                    // A stop that reached the caller after this pause was asked has answered it (AnswerPauses): the
                    // target was stopped, and has been resumed since on purpose. Nothing to continue: a request.
                    if (e.Detail <= Volatile.Read(ref _pausesAnswered)) continue;
                    // Finding 172: mscordbi sends its attach message without waiting until the target has read it, and on Windows the next request is written over it.
                    // The target can then read the pause twice, and the session's first breakpoint is never hit. So no pause is sent before the attach is answered:
                    // the answer halts the target, and the pause holds it there (CreateProcess, above).
                    if (!answered) { pauseBeforeTheAnswer = e.Detail; continue; }
                    Volatile.Write(ref _insideStopSince, System.Diagnostics.Stopwatch.GetTimestamp());
                    try { _pauseHandler!(); }
                    finally { Volatile.Write(ref _insideStopSince, 0); }
                    _stopThread = 0;
                    ResumeKind kind;
                    try { kind = ParkAt(new StopInfo(StopReason.Pause)); }
                    catch (InvalidOperationException)
                    {
                        // EA capture (WorkerSilentBreak): a Pause stop was published but the
                        // caller disposed before consuming it. The stop is lost.
                        if (_targetEnded?.Invoke() != true) // a stop parked when its target ended is not lost (ParkAt)
                            _userSink.OnAnomaly(new EngineAnomaly(
                                DateTimeOffset.UtcNow, AnomalyKind.WorkerSilentBreak, "pump-worker",
                                "Pump (PauseRequest branch)",
                                Observed: "_resume.Take threw InvalidOperationException with Pause stop pending",
                                Expected: "caller consumes Pause stop and Resumes"));
                        break;
                    }
                    if (Volatile.Read(ref _lostStop) is not null) break;
                    GoOn(kind, _stopThread);
                }
                else
                {
                    // STOPPING: leave the debuggee synchronized, surface the stop, and block until
                    // the caller resumes. The process produces no new callbacks while stopped, so
                    // the queue behind this event is empty until we resume. Capture the breakpoint
                    // pointer on BreakpointHit so caller-thread policy lookup (ADR-010 Increment 2c,
                    // caller-thread refactor) can map back to the entry.
                    // ADR-021: the end of a step that was given up, queued behind the stop it was given up at. A step that ends on
                    // the user's breakpoint queues both, the breakpoint's first, and the caller's next step or continue gives
                    // the old one up. Its end is then no stop: until 2026-12-25 it was, and that step did not move.
                    if (e.Kind == CallbackKind.StepComplete && _isCurrentStep?.Invoke(e.Stepper) == false)
                    {
                        _userSink.OnEvent(e.Name);
                        if (Volatile.Read(ref _lostStop) is not null) break;
                        GoOn(ResumeKind.Continue, 0);
                        continue;
                    }
                    if (Detaching)
                    {
                        // ADR-016 6.6: nobody waits for a stop now. The callback is counted with the others and
                        // continued; the session's own Stop keeps the target synchronized for the detach.
                        _userSink.OnEvent(e.Name);
                        if (Volatile.Read(ref _lostStop) is not null) break;
                        GoOn(ResumeKind.Continue, 0);
                        continue;
                    }
                    StopInfo asIs = AsStop(e);
                    if ((keptAs ?? (_judge is null ? asIs : _judge(e, asIs))) is not { } toPublish)
                    {
                        if (Volatile.Read(ref _lostStop) is not null) break;
                        GoOn(ResumeKind.Continue, 0);
                        continue;
                    }
                    _stopThread = e.Thread;
                    _lastBreakpointPointer = toPublish.Reason is StopReason.Breakpoint or StopReason.BreakpointWithoutPlace ? e.Breakpoint : 0;

                    ResumeKind kind;
                    try { kind = ParkAt(toPublish); }
                    catch (InvalidOperationException)
                    {
                        // EA capture (WorkerSilentBreak): a STOPPING stop was published but the
                        // caller disposed before consuming it. The stop is lost.
                        if (_targetEnded?.Invoke() != true) // a stop parked when its target ended is not lost (ParkAt)
                            _userSink.OnAnomaly(new EngineAnomaly(
                                DateTimeOffset.UtcNow, AnomalyKind.WorkerSilentBreak, "pump-worker",
                                "Pump (STOPPING branch)",
                                Observed: "_resume.Take threw InvalidOperationException with stop pending",
                                Expected: "caller consumes stop and Resumes",
                                Context: new Dictionary<string, string> { ["stopReason"] = toPublish.Reason.ToString() }));
                        break;
                    }
                    // For a step, the handler creates the stepper on _stopThread before Continuing;
                    // its completion arrives as a StepComplete stop.
                    if (Volatile.Read(ref _lostStop) is not null) break;
                    if (kind == ResumeKind.Keep)
                    {
                        foreach (nint held in (nint[])[e.Thread, e.Breakpoint, e.Stepper])
                            if (held != 0) RuntimeNavigation.AddRef(held);
                        _kept.Enqueue((e, toPublish));
                    }
                    GoOn(kind, _stopThread);
                }
            }
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _disposed) != 0 && Volatile.Read(ref _lostStop) is not null)
        {
            // The debugger was lost while this thread was inside a Continue that the target held up, so Dispose went on without it (its Join is bounded).
            // The call came back when the target was ended. The loss is told already, and this is the loop's end as at the check above.
            // Seen on Windows with a frozen target (finding 171).
        }
        catch (Exception ex)
        {
            _userSink.OnAnomaly(new EngineAnomaly(
                DateTimeOffset.UtcNow, AnomalyKind.WorkerException, "pump-worker", "Pump",
                Observed: $"{ex.GetType().Name}: {ex.Message}",
                Expected: "loop exits cleanly via CompleteAdding or break",
                Context: new Dictionary<string, string> { ["exceptionType"] = ex.GetType().FullName ?? ex.GetType().Name }));
            // Worker dies; future WaitForStop will time out. Session is non-recoverable.
        }
    }

    private static StopReason MapReason(CallbackKind kind) => kind switch
    {
        CallbackKind.BreakpointHit => StopReason.Breakpoint,
        CallbackKind.StepComplete => StopReason.Step,
        CallbackKind.Break => StopReason.Break,
        CallbackKind.EvalComplete => StopReason.EvalComplete,
        CallbackKind.EvalException => StopReason.EvalException,
        CallbackKind.BreakpointWithoutPlace => StopReason.BreakpointWithoutPlace,
        _ => StopReason.Break,
    };

    public void Dispose()
    {
        // Atomic idempotence gate (ENG-CP-1) — concurrent Dispose calls return without
        // racing BlockingCollection.Dispose to an ObjectDisposedException.
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _events.CompleteAdding();
        _resume.CompleteAdding(); // unblock a worker parked at a stop (Take throws → loop breaks)
        _worker?.Join(TimeSpan.FromSeconds(2));
        _events.Dispose();
        _resume.Dispose();
        _stops.Dispose();
    }
}
