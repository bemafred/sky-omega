namespace SkyOmega.DrHook.Engine;

/// <summary>Why the debuggee stopped. On a stop the engine suppresses the auto-Continue and
/// holds the process synchronized (frozen for inspection) until the caller resumes or steps.</summary>
public enum StopReason
{
    /// <summary>A breakpoint was hit (<c>ICorDebugManagedCallback.Breakpoint</c>).</summary>
    Breakpoint,
    /// <summary>A step operation completed (<c>ICorDebugManagedCallback.StepComplete</c>).</summary>
    Step,
    /// <summary>The debuggee executed <c>Debugger.Break()</c> (<c>ICorDebugManagedCallback.Break</c>).</summary>
    Break,
    /// <summary>A function evaluation completed (<c>ICorDebugManagedCallback.EvalComplete</c>) — the
    /// result is available via the eval that initiated it.</summary>
    EvalComplete,
    /// <summary>A function evaluation threw (<c>ICorDebugManagedCallback.EvalException</c>).</summary>
    EvalException,
    /// <summary>A managed exception was raised (<c>ICorDebugManagedCallback2.Exception</c>). The
    /// phase (first-chance / unhandled / …) is in <see cref="StopInfo.ExceptionKind"/>.</summary>
    Exception,
    /// <summary>A <see cref="BreakpointPolicy"/>'s condition delegate threw — the engine could not
    /// evaluate the condition. Surfaced as a distinct stop (finding 35): a broken condition must
    /// never silently behave like a never-true condition. The diagnostic is emitted to the sink as a
    /// <see cref="LogRecord"/> with <see cref="LogRecord.IsFault"/> = <c>true</c>.</summary>
    ConditionError,
    /// <summary>The runtime has compiled a method, and its code has no place for a breakpoint that is set in it
    /// (<c>ICorDebugManagedCallback.BreakpointSetError</c>): it will not be hit there. In a Debug build each statement has a place, in a Release
    /// build not all. The code just compiled has not run yet, so a breakpoint set now is in time; <see cref="StopInfo.Detail"/> names lines
    /// that have a place. Once for each breakpoint. Until 2026-12-27 nothing was told, and the target ran past (finding 174).</summary>
    BreakpointWithoutPlace,
    /// <summary>The caller invoked <see cref="DebugSession.Pause"/> — an async-break that
    /// synchronized the running debuggee. There is no specific thread associated with the stop.</summary>
    Pause,
    /// <summary>The launch held the process synchronized at its entry assembly's load (ADR-011
    /// Layer 2 hold-gate) — modules are loaded but main has not run: the window in which a launch
    /// breakpoint can be armed against the entry module. Launch-only, one-shot, opt-in via the
    /// launch's entry-module hold; an attach or a hold-less launch never surfaces it.</summary>
    EntryModuleLoaded,
    /// <summary>The attach holds the target (<see cref="DebugSession.AttachHeld"/>): the debugger has synchronized it and
    /// told its first event, and the target runs no code until the session resumes it. The place to set breakpoints, so
    /// that nothing it does after the attach is missed (finding 135). No thread is associated with the stop.</summary>
    Attached,
    /// <summary>The debuggee exited; no further stops will occur.</summary>
    ProcessExited,
    /// <summary>The debugger is unusable for the process, for one of five causes (ADR-016 6.8):
    /// <list type="bullet">
    /// <item>mscordbi sent <c>ICorDebugManagedCallback.DebuggerError</c>: debugging services for the process are
    /// disabled. Documented: only <c>ICorDebugProcess::GetID</c> may be called afterwards.
    /// <see cref="StopInfo.DebuggerError"/> carries the error.</item>
    /// <item>The target has ended, as the operating system shows it, and mscordbi delivered no <c>ExitProcess</c>
    /// within <see cref="DebugSession.ExitDeliveryBound"/> (finding 105: a request in flight at the death had no
    /// answer within 30 s). <see cref="StopInfo.ExitNotDelivered"/> is true.</item>
    /// <item>The target did not answer the requests of a detach, to stop and to let go, within
    /// <see cref="DebugSession.DetachAnswerBound"/>. It comes only while the session ends.
    /// <see cref="StopInfo.DetachNotAnswered"/> is true.</item>
    /// <item>The target did not halt within <see cref="DebugSession.HaltAnswerBound"/> when the session asked it to for an evaluation (ADR-023):
    /// nothing more can be asked of it, for the next request would wait behind that one. <see cref="StopInfo.HaltNotAnswered"/> is true, and
    /// <see cref="StopInfo.ThreadAtNoInstruction"/> is the thread that keeps it from halting, where one was read.</item>
    /// <item>A wait for a stop ended with none, and a thread of the target runs where there is no instruction (finding 180): the target can
    /// neither halt nor end, and any request that needs a halt would wait for ever. <see cref="StopInfo.ThreadAtNoInstruction"/> is that thread,
    /// and no other cause is set.</item>
    /// </list>
    /// Either way the session makes no further native call (it refuses every operation that would), and its
    /// teardown calls nothing on mscordbi's objects, not even <c>Release</c>. Every later
    /// <see cref="DebugSession.WaitForStop"/> returns this same stop.</summary>
    DebuggerLost,
}

/// <summary>The two values <c>ICorDebugManagedCallback.DebuggerError</c> reports: <paramref name="ErrorHResult"/>
/// ("the HRESULT value that was returned from the event handler") and <paramref name="ErrorCode"/> ("an integer that
/// specifies the CLR error").</summary>
public sealed record DebuggerErrorInfo(int ErrorHResult, uint ErrorCode);

/// <summary>The phase at which an exception stop was raised — the
/// <c>CorDebugExceptionCallbackType</c> from <c>ICorDebugManagedCallback2.Exception</c> (values
/// per cordebug.idl). <see cref="None"/> for non-exception stops.</summary>
public enum ExceptionStopKind
{
    /// <summary>Not an exception stop.</summary>
    None = 0,
    /// <summary><c>DEBUG_EXCEPTION_FIRST_CHANCE</c> — fired when the exception is thrown.</summary>
    FirstChance = 1,
    /// <summary><c>DEBUG_EXCEPTION_USER_FIRST_CHANCE</c> — fired when the search reaches first user code.</summary>
    UserFirstChance = 2,
    /// <summary><c>DEBUG_EXCEPTION_CATCH_HANDLER_FOUND</c> — fired if & when the search finds a handler.</summary>
    CatchHandlerFound = 3,
    /// <summary><c>DEBUG_EXCEPTION_UNHANDLED</c> — fired if the search doesn't find a handler.</summary>
    Unhandled = 4,
}

/// <summary>A synchronized stop surfaced to the caller. While stopped, the debuggee is frozen;
/// call <see cref="DebugSession.Resume"/> to continue it. <see cref="ExceptionKind"/> is meaningful
/// only when <see cref="Reason"/> is <see cref="StopReason.Exception"/>. A <see cref="StopReason.DebuggerLost"/> stop
/// carries its cause: <see cref="DebuggerError"/>'s codes, <see cref="ExitNotDelivered"/>, <see cref="DetachNotAnswered"/>, <see cref="HaltNotAnswered"/> or
/// <see cref="ThreadAtNoInstruction"/> alone; exactly one is set, and an unanswered halt carries the thread beside it where one was read.
/// <see cref="Detail"/> says what the session found at a stop it made itself (ADR-020): at a
/// <see cref="StopReason.ConditionError"/> why the condition could not be evaluated or the log message not rendered, such as a getter that did not return
/// and where it was; at an <see cref="StopReason.EvalComplete"/> or <see cref="StopReason.EvalException"/> that a held
/// evaluation has ended; at a <see cref="StopReason.ProcessExited"/> that the target ended while a condition was
/// evaluated; at a <see cref="StopReason.BreakpointWithoutPlace"/> which breakpoint, and the lines near it that have a place; at a
/// <see cref="StopReason.Breakpoint"/> or a <see cref="StopReason.Step"/> whose thread does not stand at the breakpoint that was hit, where it stands
/// (<see cref="HitThread"/>), and which parts of the breakpoint's policy were not asked there. A logpoint does not stop at such a hit: its log says that
/// the message was not rendered.</summary>
public sealed record StopInfo(StopReason Reason, ExceptionStopKind ExceptionKind = ExceptionStopKind.None, DebuggerErrorInfo? DebuggerError = null, bool ExitNotDelivered = false, string? Detail = null, bool DetachNotAnswered = false, bool HaltNotAnswered = false, ThreadAtNoInstruction? ThreadAtNoInstruction = null)
{
    /// <summary>True when no further stop can come and the session is over: the debuggee exited
    /// (<see cref="StopReason.ProcessExited"/>), or the debugger lost it (<see cref="StopReason.DebuggerLost"/>).</summary>
    public bool EndsSession => Reason is StopReason.ProcessExited or StopReason.DebuggerLost;
}
