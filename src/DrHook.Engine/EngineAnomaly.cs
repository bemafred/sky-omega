// EngineAnomaly — typed-record substrate-anomaly capture, the loop-closing mechanism for
// unknown unknowns (per ADR-007 Phase 1 + feedback_surprises_are_substrate_grade.md).
//
// An EngineAnomaly is structured evidence about a substrate-correctness invariant that wasn't
// upheld. NOT a logger message; NOT a generic exception wrapper. Each Kind is a named substrate
// concept whose appearance in the wild is promotable to probe → finding → fix (the discipline
// loop). The seed sites were identified by findings 53 + 54 + 55:
//
//   - LateCallback             — CallbackPump.OnCallback catch after CompleteAdding/Dispose
//   - WorkerSilentBreak        — CallbackPump.Pump _resume.Take catch (worker exits w/o resume completion)
//   - WorkerException          — CallbackPump.Pump worker died with an unhandled exception
//   - HostRecoveryFailed       — ManagedCallbackHost.HostOf returned null (MCH-1 silent failure)
//   - StartupContextLost       — DbgShim.StartupCallbackThunk null parameter / wrong handle target
//   - UnexpectedHResult        — Quiesce / Detach / Terminate / Marshal.Release non-success HR
//   - DepthClamped             — DebugSession.GetLocals/GetArguments clamped to MaxInspectionDepth
//   - UnexpectedCleanupException — EngineSteppingSession.CleanupSession swallowed an exception
//   - TargetLeftRunning        — an owned target still ran when its exit request's bound expired; left running (ADR-016 6.2)
//   - TargetIsHostChild        — Attach/AttachAndOwn target is a direct OS child of the debugger host (finding 87)
//   - UiThreadUnresponsive     — after a visual capture + detach, the target's UI thread did not drain a queued job
//   - GoneTargetAlive          — Detach said the target is gone (terminated / neutered), but it is still running
//   - DebuggerError            — mscordbi disabled debugging services for the process (ICorDebugManagedCallback.DebuggerError)
//   - ConsoleControlEvent      — CTRL+C or CTRL+BREAK reached a debugged Windows target and was passed on to it (ADR-016 6.4)
//   - HitAwayFromItsBreakpoint — a breakpoint's hit was told for a thread whose newest frame does not run the breakpoint's method
//
// New kinds are added as new substrate surprises surface. The discipline rule: each kind is a
// named concept, not "Generic / Other" — and each emission site documents what would have to be
// true for the anomaly to NOT fire (the "expected" delta).

using System.Collections.Generic;

namespace SkyOmega.DrHook.Engine;

/// <summary>The taxonomy of substrate-correctness invariants that EngineAnomaly captures.
/// Extensible — each new in-the-wild surprise becomes a new kind via probe + finding (per
/// ADR-007 Phase 1 discipline). Avoid catch-all "Other" entries; if a condition doesn't fit
/// an existing kind, the discipline is to add a named kind for it.</summary>
public enum AnomalyKind
{
    /// <summary>An mscordbi callback arrived after the pump's queue was CompleteAdding'd or
    /// Disposed — caught by <c>CallbackPump.OnCallback</c>'s ObjectDisposedException /
    /// InvalidOperationException catch. Expected when teardown races a late callback; surfaced
    /// so the rate / kind of late callbacks is visible (a high rate suggests detach contract
    /// violation — C-DRAIN-CB / C-DRAIN-EXIT per finding 54). Not raised once the target has ended: its end is told then,
    /// and there is nothing to continue.</summary>
    LateCallback,

    /// <summary>The pump worker exited via the <c>_resume.Take()</c> catch — the queue was
    /// completed while the worker was parked at a stop. Expected at clean teardown; anomalous
    /// if it happens with stops pending that the caller never consumed (suggests the caller
    /// disposed without resuming).</summary>
    WorkerSilentBreak,

    /// <summary>The pump worker's <c>_resumeHandler</c> threw an unhandled exception. Probe 45
    /// target. Worker dies and future WaitForStop blocks indefinitely; the anomaly is the
    /// substrate's signal that the session is non-recoverable.</summary>
    WorkerException,

    /// <summary>ManagedCallbackHost.HostOf returned null — GCHandle dereference failed,
    /// indicating MCH-1 (Dispose racing in-flight callback) is active. The callback is dropped.
    /// Capture site requires a static fallback sink (deferred — the substrate state is
    /// compromised when this fires; can't go back through a session-tied sink).</summary>
    HostRecoveryFailed,

    /// <summary>DbgShim.StartupCallbackThunk fired with a null parameter or a GCHandle whose
    /// target was not a StartupContext. DBG-1 territory (Unregister synchronization
    /// undocumented). Capture site requires a static fallback sink (deferred for the same
    /// reason as HostRecoveryFailed).</summary>
    StartupContextLost,

    /// <summary>An ICorDebug call (Stop / Detach / Terminate / Marshal.Release on a refcounted
    /// pointer) returned a non-success HRESULT. Today the engine discards these; with the
    /// anomaly surface, the HRESULT + operation become structured evidence. Caller can decide
    /// whether to escalate or proceed; substrate doesn't suppress the underlying side effects.</summary>
    UnexpectedHResult,

    /// <summary>A caller-supplied inspection depth exceeded <see cref="DebugSession.MaxInspectionDepth"/>
    /// (ENG-STK-1 from finding 55). The depth was clamped to MaxInspectionDepth; the inspection
    /// proceeds with the clamped value. Indicates the caller has incorrect expectations or
    /// pathological input.</summary>
    DepthClamped,

    /// <summary>An exception escaped a substrate cleanup path that swallows-by-design today
    /// (EngineSteppingSession.CleanupSession's <c>try { } catch { }</c> around Kill or Dispose).
    /// With the anomaly surface, the cleanup-suppressed exception becomes diagnostic evidence
    /// rather than silent loss.</summary>
    UnexpectedCleanupException,

    /// <summary>An owned target that Dispose had detached from and asked to exit (SIGTERM, on Windows CTRL+BREAK) was still running when
    /// <c>NaturalExitTimeout</c> expired. It is left running, un-debugged, and reported
    /// (<c>DebugSession.TargetLeftRunning</c>) for the client to end with a deliberate kill: Dispose never kills as
    /// cleanup (ADR-016 6.2; until then ADR-008's Decision 1 escalated to SIGKILL here). Known is only that it had not ended
    /// by then: it may still be ending, or finish its work first, or refuse (a handler that cancels the signal, an eternal
    /// loop, deadlocked async work). A signal about the target, not a fault of the debugger. Named
    /// <c>TargetStuckAtDispose</c> until 1.14.0, which claimed more than that.</summary>
    TargetLeftRunning,

    /// <summary>Attach / AttachAndOwn was handed a target whose OS parent is the debugger host itself
    /// (finding 87). The CoreCLR PAL inside the in-process debug components polls
    /// <c>wait4(pid, WNOHANG)</c> for exit detection and REAPS the target when it is our child; if the
    /// host also started it via <see cref="System.Diagnostics.Process.Start()"/>, the BCL's own child
    /// reaper then finds it gone — <c>Process.WaitForExit</c> never observes the exit, and at the next
    /// SIGCHLD the runtime calls <c>Environment.FailFast("Error while reaping child. errno = 10")</c>,
    /// terminating the host. Two reapers on one pid; whichever polls first wins. Not fatal by itself
    /// (a child spawned via posix_spawn is untracked by the BCL and safe), so it is surfaced, not
    /// refused: a host must not debug a target it started via System.Diagnostics.Process.</summary>
    TargetIsHostChild,

    /// <summary>After a <c>drhook_capture_visual</c> session, the target was left running (detach) but its UI
    /// thread did not execute a job queued on its dispatcher within the drain window. It hangs, as once in 41 captures
    /// (managed or native, ADR-012 Q8), or is busy for longer than that; which is not known. Detected by
    /// <see cref="DispatcherDrainSentinel"/> (probe 88: an idle app drains within the first 50 ms poll; managed
    /// and native hangs never drain). Actionable: if the app still does not answer, sample it (<c>sample &lt;pid&gt; 3</c>)
    /// BEFORE killing it; the stuck stack is the only path to the root cause.</summary>
    UiThreadUnresponsive,

    /// <summary><c>ICorDebugController.Detach</c> returned CORDBG_E_PROCESS_TERMINATED or CORDBG_E_OBJECT_NEUTERED,
    /// both meaning the target is gone, but the target was still running when the OS was asked, after a short
    /// confirmation wait (finding 102: once on zbook, Linux x64, a borrowed detach of a live target drew
    /// TERMINATED and the target ran on). The debugger is disconnected; the target's state is not known to be
    /// right. Actionable: check that the target is running normally, not held.</summary>
    GoneTargetAlive,

    /// <summary>mscordbi sent <c>ICorDebugManagedCallback.DebuggerError</c>: "debugging services have been disabled
    /// due to an error". Documented: only <c>ICorDebugProcess::GetID</c> may be called afterwards, "all other methods,
    /// including ICorDebug::Terminate, should not be called", and the process is ended with operating-system
    /// facilities. The session is lost (<see cref="StopReason.DebuggerLost"/>): it makes no further native call, and
    /// its teardown keeps every reference mscordbi handed it (no <c>Release</c>) and the callback object mscordbi
    /// holds, for the rest of this process. Context: <c>errorHR</c>, <c>errorCode</c>. Actionable: the error codes
    /// name the CLR's reason; an owned target is killed at teardown, a borrowed one is left as it is.</summary>
    DebuggerError,

    /// <summary>A session was detached before mscordbi had dispatched its <c>CreateProcess</c> callback (finding 110):
    /// the teardown waited its bound for it and went on. For an attach, mscordbi queues the "fake attach events" on its
    /// event thread with the process lock released, and a Detach that neuters the process meanwhile crashed the host
    /// once (SIGSEGV in <c>ShimProcess::QueueFakeAssemblyAndModuleEvent</c>). Context: <c>pid</c>, <c>waitMs</c>.
    /// Actionable: the session ended before its target ever synchronized with the debugger; if the host crashes after
    /// this anomaly, the crash is that race.</summary>
    DetachBeforeAttachEvents,

    /// <summary>The target has ended, as the operating system shows it, and mscordbi delivered no <c>ExitProcess</c>
    /// within <see cref="DebugSession.ExitDeliveryBound"/> (2 s) while the debugger was dispatching callbacks (ADR-016
    /// 6.8). Once a target was gone, <c>ProcessExited</c> came within 175 ms or not within 30 s (findings 104, 105): a
    /// request mscordbi made while the target was alive had no answer then, and nothing notices the death. The session
    /// calls its debugger lost (<see cref="StopReason.DebuggerLost"/>, <see cref="StopInfo.ExitNotDelivered"/>) and
    /// makes no further native call, as after <see cref="DebuggerError"/>. Context: <c>waitedMs</c>, <c>boundMs</c>.
    /// Actionable: the debugger process cannot debug again safely; drhook-mcp discards its worker.</summary>
    ExitNotDelivered,

    /// <summary>The target did not answer the requests of a detach, to stop and to let go, within
    /// <see cref="DebugSession.DetachAnswerBound"/>. mscordbi waits for each answer without a bound of its own. Why there was none is
    /// not known: something may hold the process (a signal, a frozen container), its debugger transport may have lost a message at a
    /// launch, which then never gives a first stop (finding 125), or a stall that ends by itself takes longer (finding 129: up to 37 s). The session calls its debugger lost
    /// (<see cref="StopReason.DebuggerLost"/>, <see cref="StopInfo.DetachNotAnswered"/>), as after <see cref="DebuggerError"/>: an owned
    /// target is ended through the operating system, a borrowed one is left as it is. Context: <c>pid</c>, <c>boundMs</c>.
    /// Actionable: the debugger process cannot debug again safely; drhook-mcp discards its worker.</summary>
    DetachNotAnswered,

    /// <summary>The target did not halt within <see cref="DebugSession.HaltAnswerBound"/> when the session asked it to while an evaluation ran
    /// (ADR-023: to let the other threads run, or to abort it). The request is .NET's <c>ICorDebugController::Stop</c>, which waits for the
    /// target's answer without a bound of its own, and every later request waits behind it. Until 2026-12-31 the session went on after 5 s and asked
    /// for the evaluation's abort, which never returned (Build and test 52989088502 and probe 183 on GitHub's Windows arm64 runner). Why there
    /// was no answer is told where it can be read: on Windows arm64 the session looks for a thread that runs where there is no instruction
    /// (<see cref="ThreadAtNoInstruction"/>, finding 180). The session calls its debugger lost (<see cref="StopReason.DebuggerLost"/>,
    /// <see cref="StopInfo.HaltNotAnswered"/>): an owned target is ended through the operating system, a borrowed one is left as it is.
    /// Context: <c>pid</c>, <c>boundMs</c>, and <c>insideStopMs</c>: how long the pump's worker had stood inside that request, or <c>none</c>
    /// when it had not come to it; <c>osThreadId</c> and <c>address</c> of the thread at no instruction, where one was read. Actionable: the
    /// debugger process cannot debug again safely; drhook-mcp discards its worker.</summary>
    HaltNotAnswered,

    /// <summary>A wait for a stop ended with none, and a thread of the target runs where there is no instruction and has raised "illegal
    /// instruction" there already (<see cref="SkyOmega.DrHook.Engine.ThreadAtNoInstruction"/>; Windows arm64). The target can neither halt nor
    /// end while the thread is there, and .NET's <c>ICorDebugController::Stop</c> would wait for it without a bound: on GitHub's Windows arm64
    /// runner .NET's own pass over a breakpoint left a thread so (finding 180, in Build and test 53097458895 a test then had no stop and no end
    /// in 30 s and nothing said why). The session calls its debugger lost (<see cref="StopReason.DebuggerLost"/>,
    /// <see cref="StopInfo.ThreadAtNoInstruction"/>) without asking .NET for anything more: an owned target is ended through the operating
    /// system, a borrowed one is left as it is. Context: <c>pid</c>, <c>osThreadId</c>, <c>address</c>. Actionable: the debugger process
    /// cannot debug again safely; drhook-mcp discards its worker.</summary>
    ThreadAtNoInstruction,

    /// <summary>A launched target's runtime started and did not answer the debugger, neither its attach nor with its first module within <see cref="DebugSession.LaunchAnswerBound"/> after it. The runtime is known to do so, rarely,
    /// at the start of a debugged process (findings 125 and 171); one that something holds, or that is only slow, looks the same. None of the program's code had run. The process was ended, and the program launched once more;
    /// <see cref="DebugSession.UnansweredLaunch"/> names the first process. Context: <c>pid</c>, <c>step</c> (attach, first message, or first module). Actionable: nothing, if the second launch went well.</summary>
    LaunchRepeated,

    /// <summary>On Windows, the launched target's runtime was let go before the debugger had attached: dbgshim's startup callback holds it for at most
    /// 15 s, and the attach, with the monitor opened before it, took longer. The program may have run by then, so a breakpoint early in it may
    /// have been passed (<see cref="DebugSession.StartupHoldRanOut"/>). Context: <c>pid</c>, <c>boundMs</c>. Actionable: launch again when a stop early in the program is missing.</summary>
    StartupHoldRanOut,

    /// <summary>drhook-mcp suspects a debugger worker (ADR-016 6.8): it did not answer a health request within its
    /// bound, its debugger work ran past its bound, or it was not ready, or did not end, in time. Raised by drhook-mcp,
    /// not the worker. Context: <c>workerPid</c>, <c>tool</c>, <c>reason</c>. Actionable: the worker is discarded at
    /// once (<see cref="WorkerDiscarded"/>); a worker that was only slow is lost with its session.</summary>
    WorkerSuspected,

    /// <summary>drhook-mcp discarded a debugger worker (ADR-016 6.7, 6.8): killed it, ended an owned target still alive
    /// under the same identity through the operating system, and left a borrowed one as it was. Context:
    /// <c>workerPid</c>, <c>reason</c>, <c>cause</c> (lost, DebuggerError, ExitNotDelivered or unknown), and the
    /// target's <c>pid</c>, <c>owned</c> and <c>targetState</c> as the operating system shows it afterwards.
    /// Actionable: the session is over; the next drhook_launch or drhook_attach starts a fresh worker.</summary>
    WorkerDiscarded,

    /// <summary>A borrowed target was held at a stop when its worker was discarded. On Linux and macOS it stays held,
    /// alive and frozen, and cannot be debugged again until it restarts (finding 106); on Windows it ended with the
    /// worker. Context: <c>pid</c>, <c>lastState</c>. Actionable: restart the target, or end it.
    ///
    /// <para>Also raised when a session with a held evaluation (ADR-020) is disposed with its borrowed target alive:
    /// ICorDebug cannot detach while the evaluation is outstanding, so the target is left as it is, still attached, and
    /// the session's objects are kept for the process's life (releasing them while the target lives crashed the
    /// debugger in probe 138). When the debugger's process ends, the target dies on Windows and is held at its next
    /// debug event on Linux and macOS. Context: <c>pid</c>, <c>heldEvaluation</c>.</para></summary>
    TargetLeftHeld,

    /// <summary>CTRL+C or CTRL+BREAK reached the target while it was debugged (Windows; mscordbi's <c>ControlCTrap</c>).
    /// DrHook answered <c>S_FALSE</c>, so the event went on to the target as it would without a debugger (ADR-016 6.4):
    /// to its own console handlers (.NET reports CTRL+BREAK as SIGQUIT, CTRL+C as SIGINT), and when none handles it, to
    /// Windows' default, which ends the target with exit code <c>0xC000013A</c> (finding 112). A signal about the
    /// target, not a fault of the debugger. Actionable: what follows is the target's answer to the event: a shutdown
    /// of its own, or that abrupt end.</summary>
    ConsoleControlEvent,

    /// <summary>The session of GC events beside a debug session (<see cref="Monitoring.GcMonitor"/>, ADR-019) could not be
    /// opened, or its events ended while the session went on. The debug session is not affected, but its replies have no
    /// numbers of collections, and a target that starts threads as it collects can stall for longer (finding 129).</summary>
    MonitorNotRunning,

    /// <summary>A breakpoint's hit was told for a thread whose newest frame does not run the breakpoint's method (<see cref="HitThread"/>).
    /// The runtime tells a hit when a thread reaches the breakpoint and holds the program with the thread there, so this should not be.
    /// Seen twice before it was looked for, without the thread's frames: a condition read in a frame of no method (Windows arm64, .NET
    /// 10.0.16, 2026-12-29) and a step that ended at a place with no line (Linux x64, .NET 11, 2026-12-30). Why is not known. The stop is
    /// told, with what the frames show, and a breakpoint's condition, hit count and message are not evaluated at it: they read the newest
    /// frame. Context: <c>thread</c>, <c>stands</c> (<see cref="HitThreadStands"/>), <c>method</c>, <c>module</c>, <c>token</c> and
    /// <c>offset</c> of the breakpoint, <c>newestOffset</c> (the IL offset of the thread's newest frame), <c>framesAbove</c>,
    /// <c>lastSteppedThread</c> (0 if the session has made no step). Actionable: the anomaly's frames are the evidence; report them.</summary>
    HitAwayFromItsBreakpoint,
}

/// <summary>A structured record of a substrate-correctness anomaly. Surfaced through
/// <see cref="IDebugEventSink.OnAnomaly"/> alongside the existing <c>OnEvent</c> / <c>OnLog</c>
/// channels — same drain pattern, separate concern. Consumers (typically the MCP layer or a
/// test harness) drain anomalies via a buffered sink (see <see cref="BoundedAnomalySink"/>).
///
/// The discipline rule (per <c>feedback_surprises_are_substrate_grade.md</c>): anomalies are NOT
/// generic exception wrappers — each <see cref="AnomalyKind"/> is a named substrate concept with
/// a documented observed-vs-expected delta. New kinds are added when new surprises appear.</summary>
/// <param name="CapturedAt">Wall-clock time of the anomaly's detection (UTC).</param>
/// <param name="Kind">The taxonomic <see cref="AnomalyKind"/>.</param>
/// <param name="Thread">Logical thread of detection: <c>"mscordbi"</c>, <c>"pump-worker"</c>,
/// <c>"mcp-request"</c>, <c>"dbgshim-startup"</c>, <c>"eventpipe"</c>, or another logical name.
/// Critical because finding 53's contracts are cross-thread; an anomaly's meaning depends on
/// which thread observed it.</param>
/// <param name="Operation">What the substrate was trying to do — e.g. <c>"Stop"</c>,
/// <c>"_resumeHandler"</c>, <c>"GetLocals"</c>, <c>"CleanupSession.Kill"</c>.</param>
/// <param name="Observed">What actually happened — the surprise. E.g. <c>"HRESULT 0x80131c12"</c>,
/// <c>"depth=1000 requested"</c>, <c>"exception: InvalidCastException"</c>.</param>
/// <param name="Expected">What should have happened, if known. Empty string if the substrate
/// cannot articulate the expectation (in which case the anomaly is a candidate for promoting
/// to a probe that characterises the expectation).</param>
/// <param name="Context">Kind-specific fields (e.g. for UnexpectedHResult: <c>{"hresult":"0x..."}</c>;
/// for DepthClamped: <c>{"requested":"1000","clamped":"10"}</c>). Null if no extra fields apply.</param>
public sealed record EngineAnomaly(
    DateTimeOffset CapturedAt,
    AnomalyKind Kind,
    string Thread,
    string Operation,
    string Observed,
    string Expected,
    IReadOnlyDictionary<string, string>? Context = null);
