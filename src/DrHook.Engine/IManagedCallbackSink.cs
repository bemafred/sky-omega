namespace SkyOmega.DrHook.Engine;

/// <summary>How a delivered ICorDebug callback is classified for the continue-loop.
/// <see cref="Informational"/> events are surfaced and auto-continued; the rest are STOPPING —
/// each synchronizes the debuggee and must surface a stop the caller controls, never an
/// auto-Continue.</summary>
internal enum CallbackKind
{
    Informational,
    BreakpointHit,
    StepComplete,
    Break,
    EvalComplete,
    EvalException,
    Exception,
    /// <summary>Synthetic — added by <see cref="CallbackPump.RequestPause"/>, not delivered by
    /// ICorDebug. The pump worker calls <c>ICorDebugController.Stop</c> to synchronize the process,
    /// then publishes a <see cref="StopReason.Pause"/> stop and parks like any other stop.</summary>
    PauseRequest,
    /// <summary><c>ICorDebugManagedCallback.BreakpointSetError</c>: the runtime has compiled a method, and its code has no place for a
    /// breakpoint that is set in it, <see cref="CallbackEvent.Breakpoint"/>. That code has not run yet (finding 174).</summary>
    BreakpointWithoutPlace,
    /// <summary><c>ICorDebugManagedCallback.DebuggerError</c>: mscordbi has disabled debugging services for the
    /// process. Documented: only <c>ICorDebugProcess::GetID</c> may be called afterwards, "all other methods,
    /// including ICorDebug::Terminate, should not be called", and the process is ended with operating-system
    /// facilities. Never continued, never informational: the pump makes no native call from then on.
    /// <see cref="CallbackEvent.Detail"/> carries <c>errorHR</c>, <see cref="CallbackEvent.ErrorCode"/>
    /// <c>errorCode</c>.</summary>
    DebuggerError,
}

/// <summary>The RECEIVE-direction contract from <see cref="Interop.ManagedCallbackHost"/> (the
/// hand-rolled native vtable) to the continue-loop. Invoked on mscordbi's event thread, so the
/// implementation must enqueue and return promptly — it must never block that thread.</summary>
internal interface IManagedCallbackSink
{
    void OnCallback(CallbackKind kind, string name, nint appDomain, nint thread, int detail, nint breakpoint = 0, uint errorCode = 0, nint stepper = 0);
}

/// <summary>A delivered callback queued for the worker. <paramref name="Thread"/> /
/// <paramref name="AppDomain"/> are raw <c>ICorDebugThread</c>/<c>ICorDebugAppDomain</c>
/// pointers, captured for stopping events (used by stepping in a later increment).
/// <paramref name="Detail"/> carries a callback-specific scalar — the
/// <c>CorDebugExceptionCallbackType</c> for <see cref="CallbackKind.Exception"/>, the <c>errorHR</c> for
/// <see cref="CallbackKind.DebuggerError"/>, else 0.
/// <paramref name="Breakpoint"/> is the raw <c>ICorDebugBreakpoint</c> pointer for
/// <see cref="CallbackKind.BreakpointHit"/> (the specific breakpoint that fired) and
/// <see cref="CallbackKind.BreakpointWithoutPlace"/>; <c>0</c> for all other callback kinds. Captured so the substrate can resolve hits back to their
/// stored <see cref="BreakpointPolicy"/> for evaluation (finding 34 + ADR-010 Increment 2).
/// <paramref name="ErrorCode"/> is <c>DebuggerError</c>'s <c>errorCode</c> (the CLR error), else 0.
/// <paramref name="Stepper"/> is the raw <c>ICorDebugStepper</c> pointer for <see cref="CallbackKind.StepComplete"/>, else 0:
/// it tells the step that ended from one that was given up.</summary>
internal readonly record struct CallbackEvent(CallbackKind Kind, string Name, nint AppDomain, nint Thread, int Detail, nint Breakpoint = 0, uint ErrorCode = 0, nint Stepper = 0);
