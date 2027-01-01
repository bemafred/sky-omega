// Attach/detach lifecycle, ported from PoC probes 05/06 as engine code. Composes the
// validated pieces: DbgShim (native attach flow) -> ICorDebug RCW (consume, source-gen COM)
// -> ManagedCallbackHost (receive, [UnmanagedCallersOnly] vtable) -> DebugActiveProcess ->
// ICorDebugController (Continue/Detach). The StrategyBasedComWrappers is held as a substrate
// singleton (finding 13). Phase 1 validates attach + callback delivery + clean teardown;
// the continue-loop and stepping are Phase 2 (ADR-006).

using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using SkyOmega.DrHook.Engine.Interop;

namespace SkyOmega.DrHook.Engine;

/// <summary>An attached managed-debugging session over a target .NET process. Dispose detaches
/// and releases all native resources.</summary>
public sealed partial class DebugSession : IDisposable, IMemberResolver
{
    /// <summary>Maximum recursion depth for object/array inspection (ENG-STK-1).
    /// Mercury-aligned with <c>SparqlParser.DefaultMaxDepth</c>. At ~2 KB per level across
    /// mutually-recursive <c>FieldEnumerator</c> / <c>ArrayInspector</c> / <c>Variables.GetChildren</c>,
    /// 10 levels = ~20 KB stack — well under macOS-secondary 512 KB and Windows 1 MB defaults.
    /// Callers requesting deeper are clamped to this value. (Future: emit <c>EngineAnomaly</c>
    /// when clamping — pending the anomaly-capture infrastructure landing in Phase 1.)
    /// Inheritance-chain walking (<c>GetBase</c> within one level) is iterative and does NOT
    /// count against this budget. See finding 55.</summary>
    public const int MaxInspectionDepth = 10;

    private static readonly ComWrappers Wrappers = new StrategyBasedComWrappers();

    // Sessions whose debugger was lost (DebuggerError), kept reachable for the rest of this process. Their ICorDebug
    // and controller wrappers each hold a reference to an mscordbi object and call Release when the GC collects them;
    // after DebuggerError only ICorDebugProcess::GetID may be called, so they must never be collected. The session's
    // callback object stays alive too, since mscordbi still holds it and we may not Detach or Terminate to take it back.
    // Never cleared: only ending the process (a debugger worker process, ADR-016 Step 5) frees them.
    private static readonly List<DebugSession> s_lostSessions = new();

    private readonly DbgShim _dbgShim;
    private readonly CallbackPump _pump;
    private readonly ManagedCallbackHost _callback;
    private readonly ICorDebug _cordbg;
    private readonly ICorDebugController _controller;
    private readonly IDebugEventSink _sink;
    private nint _pUnknown;
    private nint _pProcess;
    private int _detached;  // 0 = attached, 1 = detached; atomic via Interlocked.Exchange (ENG-DS-1)
    private int _disposed;  // 0 = live, 1 = disposed; atomic via Interlocked.Exchange (ENG-DS-1)
    private readonly bool _ownsTarget;  // true = Owned (substrate kills target on Dispose); false = Borrowed (detach-leave-running). Probe 44 + finding 64.
    private bool _unoptimized;         // Launched with the environment of Unoptimized (finding 174).
    private readonly long? _targetStart;       // Unix: the target's start time (ProcessLifetime), with its PID its identity; null on Windows or when unreadable.
    private readonly bool _targetIsProcessGroupRoot;  // Windows: Launch made the target the root of a process group of its own (CREATE_NEW_PROCESS_GROUP), which its exit request needs (ADR-016 6.4). Not known for an attached target.
    private readonly Process? _targetProcess;  // Owned: the handle the substrate kills through on Dispose (closes MCH-RE-2, finding 63). Borrowed (Attach): death detection only, never killed. Null only for an owned launch whose target was already gone.
    private readonly string? _imageBaseDir;    // directory of the launched/attached executable — where a single-file app's sidecar <module>.pdb lives when the bundled module has no on-disk PE.

    // The .NET runtime MAJOR this debugger PROCESS is locked to — the first target it debugged. dbgshim
    // loads that version's mscordbi/DAC process-globally and they never unload (persist across Dispose),
    // so a later target on a different major fails inside dbgshim with 0x80131C3C. Set once after the
    // first successful attach; GuardRuntimeLock refuses mismatches up front. Finding 86.
    private static int? _processRuntimeMajor;

    /// <summary>Settle window between Process.Kill and Quiesce/Detach. Empirically ~50–100 ms
    /// on macOS-arm64 lets mscordbi's RC event thread notice the exit before substrate teardown.</summary>
    private const int KillSettleMs = 100;

    /// <summary>Settle window when target died externally — between death detection and Detach.
    /// Empirically ~200 ms on macOS-arm64 lets mscordbi's RC event thread complete exit-work-item
    /// processing (ExitProcess delivery, RC state teardown) so Detach unwinds against a fully-
    /// quiesced mscordbi rather than racing it. Finding 66 / Probe 47.</summary>
    private const int ExitWorkSettleMs = 200;

    /// <summary>Settle window for Borrowed sessions before HasExited death check. The target
    /// may have been killed externally microseconds before Dispose ran (Probe 44 phase C kill-
    /// coincident scenario); Process.HasExited can lag the actual exit by tens of milliseconds
    /// (OS reaping / waitpid). 50 ms gives HasExited time to propagate before the death-detection
    /// routing decision. Finding 66 / Probe 47.</summary>
    private const int BorrowedDeathCheckSettleMs = 50;

    /// <summary>How long Detach waits for the OS to confirm a target mscordbi reported gone (terminated or
    /// neutered). The target may still be exiting when Detach returns. Basis, finding 102: exit-at-detach
    /// targets ended 0 to 109 ms after Dispose returned (the three that drew TERMINATED: 0, 20, 20 ms); the
    /// one live target that drew TERMINATED ran on 1,024 ms; detach-then-end targets ran 0.9 s or more.</summary>
    private const int GoneTargetExitConfirmMs = 500;

    /// <summary>How long an attach waits for the target's runtime debugger to start (finding 99). A starting
    /// runtime gets there within milliseconds of loading; 10 s is the bound mscordbi itself gives the transport
    /// session of the same attach (DbgTransportPipeline::DebugActiveProcess, WaitForSessionToOpen(10000)).</summary>
    private static readonly TimeSpan DebuggerStartTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Default natural-exit wait for Owned-path Dispose (ADR-008 / finding 68 Stage 1).
    /// 2000 ms is ~50× the empirically-observed worst case for well-behaved SIGTERM response on
    /// macOS-arm64 (probes 49/50/52/53: 12-45 ms). Generous enough to absorb host-load variance
    /// and longer-cleanup targets, tight enough that misbehaving targets surface quickly via the
    /// TargetLeftRunning anomaly. Configurable per-session via AttachAndOwn / Launch
    /// overload; this is the fallback when caller doesn't specify.</summary>
    public static readonly TimeSpan DefaultNaturalExitTimeout = TimeSpan.FromMilliseconds(2000);

    /// <summary>How long <see cref="Abandon"/> waits for a running target to stop before it kills it (ADR-016 6.3).
    /// A stop needs the target's runtime to answer, as a detach does; a target that does not answer within the bound is
    /// killed while running. The value is a first bound, not a measured one: ADR-016 sets it from measurement. It
    /// replaces the 200 ms SIGTERM grace of ADR-008's Decision 3.</summary>
    public static readonly TimeSpan DefaultAbandonStopBound = TimeSpan.FromMilliseconds(2000);

    // A target an owned Dispose detached from and asked to exit, which was still running after the bound (ADR-016 6.2):
    // left running for the client to end (KillLeftRunningTarget). The gate orders that kill against the reap of the
    // target's end, so the kill cannot reach a process that has taken the target's PID.
    private volatile bool _targetLeftRunning;
    private readonly object _leftRunningGate = new();
    // Set when an owned Dispose detached before the target ended (finding 110): the child is then this session's to reap.
    private bool _detachedFromOwnedTarget;

    /// <summary>Per-session natural-exit timeout for Owned Dispose. Defaults to
    /// <see cref="DefaultNaturalExitTimeout"/>. Configurable via the AttachAndOwn / Launch
    /// overload that accepts a TimeSpan.</summary>
    private readonly TimeSpan _naturalExitTimeout;

    /// <summary>How long an owned <see cref="Dispose"/> waits for the target to exit after its exit request, before it
    /// leaves the target running (ADR-016 6.2).</summary>
    public TimeSpan NaturalExitTimeout => _naturalExitTimeout;

    // Active breakpoints: owned (module, function, breakpoint) ICorDebug pointers kept alive so
    // the breakpoint stays bound, alongside a public BreakpointInfo carrying the assigned id and
    // descriptor for listing/removal. Released on Dispose or via Remove/ClearBreakpoints. A function breakpoint stands at
    // every method its name fits, so an entry has one place or more.
    private readonly record struct Place(nint Module, nint Function, nint Breakpoint)
    {
        public void Release()
        {
            RuntimeNavigation.Release(Breakpoint);
            RuntimeNavigation.Release(Function);
            RuntimeNavigation.Release(Module);
        }
    }

    private sealed record BreakpointEntry(
        BreakpointInfo Info, IReadOnlyList<Place> Places,
        BreakpointPolicy? Policy = null)
    {
        /// <summary>Running hit count, incremented on each stop at this breakpoint (policy or not) by
        /// <see cref="WaitForStop"/> on the caller thread — the caller/pump alternation keeps it single-writer.</summary>
        public int HitCount { get; set; }

        /// <summary>The hits at which the policy's condition held: what its hit count gate counts.</summary>
        public int Matches { get; set; }

        /// <summary>The caller has been told that compiled code has no place for it (<see cref="JudgeStop"/>).</summary>
        public bool WithoutPlace { get; set; }
    }
    private readonly List<BreakpointEntry> _breakpoints = new();
    // One id sequence for every breakpoint the session arms: line, function, pending, and exception filter. Until
    // 2026-12-15 exception filters had a sequence of their own, so the launch's breakpoint and the first exception
    // breakpoint were both id 1, and drhook-mcp, which keys its records by id, mixed them (DrHook audit, item 4).
    private int _nextBreakpointId;

    // Pending line breakpoints whose module is not yet loaded — bound by TryBindPending when the
    // module loads (full pending-breakpoints, ADR-011 Layer 2 follow-on). The caller and the pump take turns with this list
    // and _breakpoints: the caller changes them only while the pump is parked at a stop (RefuseUnlessStopped); the pump
    // changes them (TryBindPending) only while the target runs. Listing them is for any time, a running target's too, so
    // the pump's change and the caller's reading of the lists hold _listsGate.
    private readonly List<(int Id, string FileHint, int Line, BreakpointPolicy? Policy)> _pending = new();
    private readonly object _listsGate = new();

    // Armed exception filters: consulted by WaitForStop on Exception stops. No native resources to
    // release; purely consumer-side state.
    private readonly List<ExceptionFilterInfo> _exceptionFilters = new();

    // Substrate-internal per-filter state — Policy + HitCount. Kept parallel to _exceptionFilters
    // (rather than extending the public ExceptionFilterInfo record) because Policy/HitCount are
    // implementation details consumers of ListExceptionFilters shouldn't see.
    // ADR-010 Increment 2c (exception-filter side).
    private sealed class ExceptionFilterState
    {
        public BreakpointPolicy? Policy { get; init; }
        public int HitCount { get; set; }
        public int Matches { get; set; } // as BreakpointEntry's
    }
    private readonly Dictionary<int, ExceptionFilterState> _exceptionFilterState = new();

    // Per-module Portable PDB readers, opened on demand for source mapping; disposed on Dispose.
    private readonly Dictionary<string, SymbolReader?> _symbols = new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _symbolsOfAnotherBuild = new(StringComparer.Ordinal);

    // ADR-011 D2 / finding 75 / probe 64: for an Owned launch the debuggee's stdout/stderr are redirected
    // to these DrHook-owned pipe read ends; background threads drain them so a verbose debuggee can't
    // fill the pipe and block on write, and its console output never reaches the host's (under an MCP
    // stdio server, JSON-RPC) streams. POSIX holds file descriptors (-1 when absent), Windows pipe
    // handles (null when absent); neither is set for Attach. D3 routes the drained text to the sink.
    private int _consoleStdoutFd = -1, _consoleStderrFd = -1;
    private Microsoft.Win32.SafeHandles.SafeFileHandle? _consoleStdoutPipe, _consoleStderrPipe;
    private Thread? _consoleStdoutDrain, _consoleStderrDrain;

    // The stepper of the last step, kept so that a step which has not completed can be cancelled: another stop came first,
    // or the target still runs. ICorDebug refuses to detach while one is outstanding (finding 137). The gate keeps the
    // pump's worker, which arms a step, apart from the caller's thread, which cancels one; once a detach has begun no step
    // is armed.
    private readonly object _stepGate = new();
    private nint _stepper;
    private bool _stepsEnded;

    // The breakpoints of DrHook's own for a step: what a step is made of on Windows arm64 (ADR-024), and nothing elsewhere, where the step
    // is .NET's. Used under _stepGate.
    private IStepBreakpoints _stepBreakpoints;

    // The modules the runtime refused to mark as the user's code because they are optimized (MarkUserCode). Only the pump's
    // worker reads and writes it.
    private readonly HashSet<string> _optimizedModules = new(StringComparer.Ordinal);

    private DebugSession(int processId, DbgShim dbgShim, CallbackPump pump, ManagedCallbackHost callback,
                         ICorDebug cordbg, ICorDebugController controller, IDebugEventSink sink,
                         nint pUnknown, nint pProcess, bool ownsTarget, Process? targetProcess,
                         TimeSpan naturalExitTimeout, string? imageBaseDir, Task<TargetExit> targetExit, bool targetIsProcessGroupRoot)
    {
        ProcessId = processId;
        _dbgShim = dbgShim;
        _pump = pump;
        _callback = callback;
        _cordbg = cordbg;
        _controller = controller;
        _sink = sink;
        _pUnknown = pUnknown;
        _pProcess = pProcess;
        _ownsTarget = ownsTarget;
        _targetIsProcessGroupRoot = targetIsProcessGroupRoot;
        _targetProcess = targetProcess;
        _targetStart = targetProcess is null ? null : Interop.ProcessLifetime.StartOf(processId);
        _naturalExitTimeout = naturalExitTimeout;
        _imageBaseDir = imageBaseDir;
        _stepBreakpoints = OperatingSystem.IsWindows() && System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64
            ? BreakpointStepOfThis() : new NoStepBreakpoints();
        // The files an owned target's runtime left go once its end is read, before anyone who waits for that end goes on (finding 147).
        _targetExit = ownsTarget && _targetStart is long start
            ? targetExit.ContinueWith(ended =>
            {
                Interop.ProcessLifetime.DeleteRuntimeFilesOf(processId, start);
                return ended.Result;
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default)
            : targetExit;
    }

    // How the target ended, read from the OS on a thread started before the debugger attached (ProcessLifetime.ObserveEnd).
    private readonly Task<TargetExit> _targetExit;

    /// <summary>How the target ended, as the operating system records it: its exit code, or the signal that ended it.
    /// Waits up to <paramref name="timeout"/> for the end and returns null when the target is still running then.
    /// Calls nothing on mscordbi, so it may be read after <c>DebuggerError</c> and after <see cref="Dispose"/>.
    /// Unknown, with the reason, for a POSIX target that is not this process's child (only its parent can read how
    /// it ended).</summary>
    public TargetExit? TargetExitWithin(TimeSpan timeout) =>
        _targetExit.Wait(timeout) ? _targetExit.Result.OrTheKillDrHookSent(SignalSentByDrHook) : null;

    // The signal DrHook sent to end the target (KillThroughOs), 0 for none. When mscordbi's PAL collects the OS record of
    // a target DrHook killed before DrHook's wait reads it, the end is reported as that kill (TargetExit.SentByDrHook).
    private int _killSignalSent;
    private int? SignalSentByDrHook => Volatile.Read(ref _killSignalSent) is int s and > 0 ? s : null;

    /// <summary>Kill the target through the operating system, the one way this session does it (Abandon, a target left
    /// running, a lost debugger), and remember the signal: Process.Kill is SIGKILL on Unix. Windows reads every end
    /// through DrHook's own handle, so nothing is remembered there.</summary>
    private void KillThroughOs()
    {
        _targetProcess!.Kill(entireProcessTree: true);
        if (!OperatingSystem.IsWindows()) Volatile.Write(ref _killSignalSent, 9);
    }


    /// <summary>OS process id of the attached target.</summary>
    public int ProcessId { get; }

    /// <summary>The target's start time, in the operating system's own unit, read once when the session began
    /// (ProcessLifetime): with <see cref="ProcessId"/>, the target's identity. Null on Windows, where the process handle
    /// identifies it, or when it could not be read.</summary>
    public long? TargetStart => _targetStart;

    /// <summary>True while the session waits for the target: for a stop, or for an evaluation's end, each bounded by its
    /// own timeout. Everything else it does is debugger work (ADR-016 6.8). Read from any thread.</summary>
    public bool IsWaitingForTarget => _pump.IsWaiting;

    /// <summary>The <see cref="Stopwatch"/> timestamp at which the session last started or ended a wait for the target; 0
    /// before the first.</summary>
    public long WaitingChangedAt => _pump.WaitingChangedAt;

    /// <summary>True when the substrate launched the target (Owned — caller handles kill-first
    /// before Dispose); false when the substrate attached to an existing target (Attached —
    /// Dispose does detach-leave-running). Probe 44 design.</summary>
    public bool OwnsTarget => _ownsTarget;

    /// <summary>True once the debugger is unusable for the process (<see cref="StopReason.DebuggerLost"/>): mscordbi has
    /// sent <c>ICorDebugManagedCallback.DebuggerError</c>, or the target has ended and mscordbi delivered no
    /// <c>ExitProcess</c> within <see cref="ExitDeliveryBound"/>. From then on every operation that would call
    /// ICorDebug throws <see cref="DebuggerLostException"/>, <see cref="WaitForStop"/> returns
    /// <see cref="StopReason.DebuggerLost"/>, and <see cref="Dispose"/> calls nothing on mscordbi's objects.</summary>
    public bool IsDebuggerLost => _pump.LostStop is not null;

    /// <summary>How long mscordbi is given to deliver <c>ExitProcess</c> once the target has ended, as the operating
    /// system shows it, before the session calls its debugger lost (ADR-016 6.8; findings 104 to 106).</summary>
    public static TimeSpan ExitDeliveryBound => CallbackPump.ExitDeliveryBound;

    /// <summary>True once the target has exited, whether or not it has been reaped, read from the OS and not from
    /// mscordbi. A dead target that nobody has reaped is a zombie, which <see cref="Process.HasExited"/> reports as
    /// running for a process this one did not <c>Process.Start</c>; in a session stuck as in finding 105 nothing
    /// reaps it (observed 2026-11-07, probe 106). Unix: PID and start time (<c>ProcessLifetime</c>), so a reused PID
    /// is not mistaken for the target. Windows: the process handle, which <see cref="Dispose"/> releases, so read it
    /// before Dispose; after it, <see cref="TargetExitWithin"/> says how the target ended.</summary>
    [System.Diagnostics.CodeAnalysis.MemberNotNullWhen(false, nameof(_targetProcess))]
    public bool TargetHasExited
    {
        get
        {
            if (_targetProcess is null) return true;
            if (_targetStart is long start && Interop.ProcessLifetime.HasEnded(ProcessId, start) is bool ended) return ended;
            return _targetProcess.HasExited;
        }
    }

    /// <summary>Waits up to <paramref name="timeoutMs"/> for <see cref="TargetHasExited"/>. Windows waits on the process
    /// handle. Unix polls every 10 ms: a process this one did not <c>Process.Start</c> gives it no exit notification,
    /// and <see cref="Process.WaitForExit(int)"/> on it would wait past a zombie's death.</summary>
    private bool WaitForTargetExit(int timeoutMs)
    {
        if (_targetProcess is null) return true;
        if (OperatingSystem.IsWindows()) return _targetProcess.WaitForExit(timeoutMs);
        var waited = Stopwatch.StartNew();
        while (!TargetHasExited)
        {
            if (waited.ElapsedMilliseconds >= timeoutMs) return false;
            Thread.Sleep(10);
        }
        return true;
    }

    /// <summary>The error <c>DebuggerError</c> reported, or null while the debugger is usable.</summary>
    public DebuggerErrorInfo? DebuggerError => _pump.LostStop?.DebuggerError;

    /// <summary>How the session has ended, as <see cref="WaitForStop(TimeSpan)"/> tells it, or null while it goes on:
    /// <see cref="StopReason.DebuggerLost"/>, or <see cref="StopReason.ProcessExited"/> once mscordbi has delivered the
    /// target's exit, or once the target has ended while it stood at a stop, where mscordbi delivers no exit before a
    /// resume. A target that has ended while it ran, with its exit still to be delivered, gives null: a wait tells which
    /// of the two it is, within <see cref="ExitDeliveryBound"/>.</summary>
    public StopInfo? End => _pump.End ?? (_pump.IsParked && TargetHasExited ? new StopInfo(StopReason.ProcessExited) : null);

    /// <summary>Refuse an operation that would call ICorDebug once the target or the debugger is gone.
    /// <para>The target has ended, as the operating system shows it: mscordbi gives up its process object at the exit, and
    /// a call on it is not always refused; <c>EnumerateAppDomains</c> crashed the debugger (finding 140).</para>
    /// <para>The debugger is lost: see <see cref="RefuseIfDebuggerLost"/>.</para>
    /// An end that comes after this check, while the operation is already inside mscordbi, cannot be stopped from here
    /// (ADR-016's worker process contains that case).</summary>
    private void RefuseIfOver(string operation)
    {
        RefuseIfDebuggerLost(operation);
        if (TargetHasExited) throw new TargetEndedException(operation);
    }

    /// <summary>Refuse an operation that reads the target, or walks its modules, unless the target is at a stop. mscordbi ends
    /// every enumeration at the next Continue, and the pump continues a running target after each of its callbacks, on a thread
    /// of its own: a walk through the modules crashed the debugger there, and a breakpoint set as its module loaded was
    /// left pending for good (finding 141). <see cref="WhileHalted"/> halts a running target for such an operation.</summary>
    private void RefuseUnlessStopped(string operation)
    {
        RefuseIfOver(operation);
        if (!_pump.IsParked)
            throw new InvalidOperationException($"{operation} refused: the target is running, and it is read at a stop.");
    }

    /// <summary>Refuse an operation that would call ICorDebug once the debugger is lost. Documented for
    /// <c>DebuggerError</c>: only <c>ICorDebugProcess::GetID</c> may be called afterwards; after an undelivered exit a
    /// request would wait as the one in flight does. Alone, without the target's end, for the teardown: a detach from a
    /// target that has ended is what makes mscordbi release the callback (finding 66).</summary>
    private void RefuseIfDebuggerLost(string operation)
    {
        if (_pump.LostStop is { } lost)
            throw new DebuggerLostException(operation, lost);
    }

    /// <summary>Attach the native ICorDebug engine to a running .NET process and register the
    /// managed callback. On macOS/ARM64 this needs no debug entitlement (finding 13).</summary>
    /// <exception cref="DebugEngineException">An ICorDebug step failed.</exception>
    /// <summary>Attach to an existing process as a BORROWED session — substrate does not
    /// own the target's lifecycle (no kill on Dispose). Dispose detaches and leaves the target
    /// running, OR — if the target died externally between Attach and Dispose (OS kill, user
    /// force-quit, OOM, crash, container shutdown) — short-circuits mscordbi protocol
    /// operations to avoid racing exit-work-item processing (Probe 47 / finding 66). Use case:
    /// production observation, attaching to processes spawned by external orchestration
    /// (NCrunch, IDE test runners, user-launched apps). The Process handle is acquired for
    /// death-detection ONLY — substrate never calls Process.Kill on it.</summary>
    /// <exception cref="ArgumentException">No process with that id is running.</exception>
    public static DebugSession Attach(int processId, IDebugEventSink sink) => AttachTo(processId, sink, hold: false);

    /// <summary>As <see cref="Attach"/>, and the target is held from the attach on: the session's first stop is
    /// <see cref="StopReason.Attached"/>, and the target runs no code until <see cref="Resume"/>. Set the breakpoints
    /// there. After <see cref="Attach"/> the target runs on until a pause halts it, and what it does in that time is
    /// missed (finding 135).</summary>
    /// <exception cref="ArgumentException">No process with that id is running.</exception>
    public static DebugSession AttachHeld(int processId, IDebugEventSink sink) => AttachTo(processId, sink, hold: true);

    private static DebugSession AttachTo(int processId, IDebugEventSink sink, bool hold)
    {
        ArgumentNullException.ThrowIfNull(sink);
        // Acquire Process handle for DEATH-DETECTION (Probe 47 / finding 66).
        // Substrate does NOT take ownership of kill for Borrowed — the handle is consulted
        // in Dispose to short-circuit mscordbi protocol ops when the target has died externally.
        Process targetProcess = Process.GetProcessById(processId);
        SurfaceHostChildReapRace(processId, sink, "Attach");
        DbgShim dbgShim = DbgShim.Load();
        nint pUnknown = 0;
        try
        {
            AwaitTargetDebugger(processId);
            // Refuse a runtime-major mismatch before dbgshim attaches (finding 86) — clear error, no leak.
            int? targetRuntimeMajor = RuntimeMajorOf(targetProcess);
            GuardRuntimeLock(targetRuntimeMajor);
            ThrowIfFailed(dbgShim.CreateCordbForProcess(processId, out pUnknown), "CreateDebuggingInterfaceFromVersion");
            // Borrowed sessions don't use naturalExitTimeout (substrate doesn't terminate them).
            // Pass DefaultNaturalExitTimeout for field initialization symmetry only.
            return FromCordbg(dbgShim, sink, processId, pUnknown, ownsTarget: false, targetProcess: targetProcess, naturalExitTimeout: DefaultNaturalExitTimeout, targetExit: Interop.ProcessLifetime.ObserveEnd(processId), imageBaseDir: ImageDirOf(targetProcess), targetRuntimeMajor: targetRuntimeMajor, holdAtAttach: hold);
        }
        catch
        {
            if (pUnknown != 0) Marshal.Release(pUnknown);
            dbgShim.Dispose();
            targetProcess.Dispose();
            throw;
        }
    }

    /// <summary>Finding 99 — attach only to a target whose runtime debugger has started. On Linux and macOS
    /// mscordbi queues its managed attach unconditionally; if the target's debug transport is up but its debugger
    /// is not yet marked initialized, no IPC channel is opened and the queued attach dereferences it, killing THIS
    /// host with SIGSEGV (probe 66: 3 of 3 with the target held in that window). The runtime's debugger helper
    /// thread starts right after the mark, so its name proves the target is past the window. A target that never
    /// gets there (still starting after the bound, or debugging disabled with DOTNET_EnableDiagnostics=0) is
    /// refused with CORDBG_E_TIMEOUT, the error mscordbi gives a target whose transport never opens. Windows does
    /// not queue the attach unconditionally and needs no wait.</summary>
    private static void AwaitTargetDebugger(int processId)
    {
        if (OperatingSystem.IsWindows()) return;
        var waited = Stopwatch.StartNew();
        while (!TargetThreads.HasThreadNamed(processId, TargetThreads.DebuggerHelperThreadName))
        {
            if (waited.Elapsed >= DebuggerStartTimeout)
                throw new DebugEngineException(
                    $"Attach to {processId} (its runtime debugger did not start within {DebuggerStartTimeout.TotalSeconds:0} s: " +
                    $"no \"{TargetThreads.DebuggerHelperThreadName}\" thread, so the runtime is still starting or debugging is " +
                    "disabled with DOTNET_EnableDiagnostics=0)", CORDBG_E_TIMEOUT);
            Thread.Sleep(5);
        }
    }

    /// <summary>Finding 87 — the dual-reaper race. Once attached, the CoreCLR PAL inside the in-process
    /// debug components polls <c>wait4(pid, WNOHANG)</c> to detect target exit, and reaps the target if
    /// it is a child of THIS process. A host that started the target via
    /// <see cref="Process.Start()"/> has a second reaper (the BCL's SIGCHLD child tracking) on the same
    /// pid; when the PAL wins, the BCL never observes the exit and later FailFasts the host
    /// (<c>errno = 10</c>, ECHILD). Observed 2026-10-03 with a waitpid/wait4 interposer: the PAL reaped an
    /// MTP target the integration harness had Process.Start'ed. The substrate cannot tell whether the
    /// BCL tracks the child (a posix_spawn child is untracked and safe), so it surfaces the hazard as
    /// <see cref="AnomalyKind.TargetIsHostChild"/> rather than refusing the attach.</summary>
    private static void SurfaceHostChildReapRace(int processId, IDebugEventSink sink, string operation)
    {
        int? parent = Interop.ProcessParentage.ParentOf(processId);
        if (parent != Environment.ProcessId) return;
        sink.OnAnomaly(new EngineAnomaly(
            DateTimeOffset.UtcNow, AnomalyKind.TargetIsHostChild, "mcp-request", operation,
            Observed: $"target {processId} is a direct OS child of the debugger host {Environment.ProcessId}",
            Expected: "an attached target is not the debugger host's child — the in-process PAL and a Process.Start-tracked BCL child record would both reap it (finding 87)",
            Context: new Dictionary<string, string>
            {
                ["pid"] = processId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["hostPid"] = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            }));
    }

    /// <summary>Attach to an existing process as an OWNED session — substrate takes
    /// lifecycle ownership of the target. Substrate acquires the Process handle via
    /// <see cref="Process.GetProcessById(int)"/> and kills the target before Dispose's
    /// substrate teardown. Use case: integration tests that needed to spawn the target
    /// externally for orchestration reasons (MTP <c>--debug</c> attach handshake, VSTest
    /// VSTEST_HOST_DEBUG stdout parsing) — once they have the PID, they hand ownership
    /// here and the substrate enforces the kill-first protocol on Dispose. The caller's
    /// spawn-time Process handle (if held) can be Disposed immediately after this call
    /// — substrate holds its own. Finding 64.</summary>
    /// <exception cref="ArgumentException">No process with that id is running.</exception>
    /// <param name="naturalExitTimeout">Optional per-session override for the natural-exit
    /// wait in Dispose's Stage 1 SIGTERM (ADR-008 / finding 68). Default: 2000 ms
    /// (<see cref="DefaultNaturalExitTimeout"/>). Set higher for targets with legitimate
    /// long-cleanup needs; setting lower is rarely useful — use <see cref="Abandon"/> with
    /// a custom briefGrace for the fast-escalation case.</param>
    public static DebugSession AttachAndOwn(int processId, IDebugEventSink sink, TimeSpan? naturalExitTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(sink);
        // Acquire Process handle BEFORE dbgshim attach — if the target exited between
        // caller's spawn and now, fail fast with ArgumentException rather than mid-attach.
        Process targetProcess = Process.GetProcessById(processId);
        SurfaceHostChildReapRace(processId, sink, "AttachAndOwn");
        DbgShim dbgShim = DbgShim.Load();
        nint pUnknown = 0;
        try
        {
            AwaitTargetDebugger(processId);
            // Refuse a runtime-major mismatch before dbgshim attaches (finding 86) — clear error, no leak.
            int? targetRuntimeMajor = RuntimeMajorOf(targetProcess);
            GuardRuntimeLock(targetRuntimeMajor);
            ThrowIfFailed(dbgShim.CreateCordbForProcess(processId, out pUnknown), "CreateDebuggingInterfaceFromVersion");
            return FromCordbg(dbgShim, sink, processId, pUnknown, ownsTarget: true, targetProcess: targetProcess,
                naturalExitTimeout: naturalExitTimeout ?? DefaultNaturalExitTimeout, targetExit: Interop.ProcessLifetime.ObserveEnd(processId), imageBaseDir: ImageDirOf(targetProcess), targetRuntimeMajor: targetRuntimeMajor);
        }
        catch
        {
            if (pUnknown != 0) Marshal.Release(pUnknown);
            dbgShim.Dispose();
            targetProcess.Dispose();
            throw;
        }
    }

    /// <summary>Launch a .NET process under debug control via dbgshim's RegisterForRuntimeStartup
    /// flow: spawn suspended → register a startup callback → resume → await the callback. On return,
    /// the debugger is attached BEFORE managed code has run, so a <c>Debugger.Break()</c> at the top
    /// of <c>Main</c> surfaces as the first stop (finding 42). On POSIX the runtime waits for the attach (a 1 s delay
    /// before it changed nothing on Linux or macOS); on Windows it does not, so there the attach is made while dbgshim's
    /// startup callback holds the runtime (finding 111). Backs <c>drhook_launch</c> in the
    /// MCP rewrite. <paramref name="program"/> is typically the <c>dotnet</c> host with the target
    /// DLL as an argument.</summary>
    /// <exception cref="DebugEngineException">The launch failed or the runtime didn't initialize.</exception>
    /// <summary>Launch a .NET process under debug control via dbgshim's RegisterForRuntimeStartup
    /// flow as an OWNED session. Substrate spawns the target, acquires its <see cref="Process"/>
    /// handle, and kills the target before Dispose's substrate teardown. Use case: drhook_launch
    /// MCP tool, file-based probes that launch their target. Finding 64 (substrate-owned
    /// lifecycle); callers no longer manage kill-first themselves.</summary>
    /// <exception cref="DebugEngineException">The launch failed or the runtime didn't initialize.</exception>
    /// <param name="naturalExitTimeout">See <see cref="AttachAndOwn"/>'s parameter doc.</param>
    /// <param name="whileRuntimeHeld">Called on the calling thread with the target's process id, once for each launch (a second is made when the first is
    /// not answered), while dbgshim's startup
    /// callback holds the target's runtime: its diagnostics server answers, no debugger is attached, and no managed code has
    /// run. The one time to open an EventPipe session that sees the target's first collection (ADR-019, probe 131): a
    /// runtime that a debugger holds does not answer. It must return within seconds. If it throws, the launch fails and the
    /// target is ended.</param>
    public static DebugSession Launch(string program, IReadOnlyList<string> args, string? workingDirectory, IDebugEventSink sink, TimeSpan? naturalExitTimeout = null, string? entryModule = null, IReadOnlyDictionary<string, string>? env = null, Action<int>? whileRuntimeHeld = null)
    {
        // Three ways a launch is not answered, all before any of the program's code has run: the runtime does not run managed code until mscordbi has told of the
        // process and is continued. So starting the program again repeats nothing. Once only: what the second launch does is the caller's to see.
        //   the attach gives up: mscordbi opens its connection to the runtime within 10 s or fails with CORDBG_E_TIMEOUT;
        //   the attach succeeds, and the runtime's first message is lost (finding 125: about 1 in 1,200 launches in a process that debugs one session after another);
        //   mscordbi tells of the process and its first thread, and of nothing more, no module either (finding 171).
        int unanswered = 0;
        bool unoptimized = (env?.GetValueOrDefault("DOTNET_JITMinOpts") ?? Environment.GetEnvironmentVariable("DOTNET_JITMinOpts")) == "1"
            && (env?.GetValueOrDefault("DOTNET_ReadyToRun") ?? Environment.GetEnvironmentVariable("DOTNET_ReadyToRun")) == "0";
        DebugSession? session = null;
        try { session = LaunchOnce(program, args, workingDirectory, sink, naturalExitTimeout, entryModule, env, pid => { unanswered = pid; whileRuntimeHeld?.Invoke(pid); }); }
        catch (DebugEngineException ex) when (ex.HResult == CORDBG_E_TIMEOUT && unanswered != 0) { /* its target was ended with it */ }
        if (session is not null)
        {
            session._unoptimized = unoptimized;
            if (session._pump.WaitForFirstModule(LaunchAnswerBound) || session.TargetHasExited) return session;
            // The debugger is as good as lost for that target, so nothing more is asked of it, and the target is ended through the operating system.
            session._pump.LoseUnheard();
            session.Dispose();
        }
        bool told = session is not null && session._pump.WaitForProcessCreated(TimeSpan.Zero);
        sink.OnAnomaly(new EngineAnomaly(
            DateTimeOffset.UtcNow, AnomalyKind.LaunchRepeated, "mcp-request", "Launch",
            Observed: $"the runtime of process {unanswered} {(session is null ? "did not answer the debugger when it attached" : told ? $"answered the debugger, and loaded no module within {LaunchAnswerBound.TotalSeconds:0} s" : $"did not answer the debugger within {LaunchAnswerBound.TotalSeconds:0} s of its start")}; it was ended before any of the program's code ran, and the program launched once more",
            Expected: "the runtime answers, and mscordbi tells of the launched process and its first module at once",
            Context: new Dictionary<string, string>
            {
                ["pid"] = unanswered.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["step"] = session is null ? "attach" : told ? "first module" : "first message",
            }));
        DebugSession again = LaunchOnce(program, args, workingDirectory, sink, naturalExitTimeout, entryModule, env, whileRuntimeHeld);
        again._unoptimized = unoptimized;
        again.UnansweredLaunch = unanswered;
        return again;
    }

    private const int CORDBG_E_TIMEOUT = unchecked((int)0x80131C08); // the attach's connection to the runtime did not open in time

    /// <summary>How long a launched target's runtime has to answer the debugger before it is launched once more. It answers in well under a second;
    /// one that is only slow loses nothing by it, since none of the program's code has run.</summary>
    public static readonly TimeSpan LaunchAnswerBound = TimeSpan.FromSeconds(10);

    /// <summary>The process id of the first launch when that one was never answered, and this session is the second (<see cref="AnomalyKind.LaunchRepeated"/>); null for a
    /// launch that went as it should.</summary>
    public int? UnansweredLaunch { get; private set; }

    /// <summary>How long a launched target's runtime is held at its start for the debugger to attach (Windows, finding 111).</summary>
    public static TimeSpan StartupHold => DbgShim.StartupHold;

    /// <summary>True for a launch on Windows whose runtime was let go before the debugger had attached (<see cref="AnomalyKind.StartupHoldRanOut"/>): the program may have
    /// run by then. Elsewhere the runtime waits for the attach itself.</summary>
    public bool StartupHoldRanOut { get; private set; }

    private static DebugSession LaunchOnce(string program, IReadOnlyList<string> args, string? workingDirectory, IDebugEventSink sink, TimeSpan? naturalExitTimeout, string? entryModule, IReadOnlyDictionary<string, string>? env, Action<int>? whileRuntimeHeld)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(sink);
        DbgShim dbgShim = DbgShim.Load();
        nint pUnknown = 0;
        Process? targetProcess = null;
        int stdoutFd = -1, stderrFd = -1;
        WindowsSpawnedProcess? windowsChild = null;
        int posixPid = 0;
        // For a single-file app the launched program IS the apphost, so its directory holds the
        // sidecar <module>.pdb. (For `dotnet exec X.dll` program is the muxer — but those modules are
        // on disk, so the SymbolsFor sidecar fallback never fires and this value goes unused.)
        string? launchedImageDir = File.Exists(program) ? Path.GetDirectoryName(Path.GetFullPath(program)) : null;
        // Refuse a runtime-major mismatch before dbgshim spawns the target (finding 86) — clear error, no
        // leaked suspended spawn. Detected from the target's runtimeconfig.json (the .dll arg, else the apphost).
        // Unknown here when the target may roll forward; the runtime it loads decides (FromCordbg).
        int? targetRuntimeMajor = RuntimeConfig.MajorOfLaunchTarget(program, args, env);
        GuardRuntimeLock(targetRuntimeMajor);
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                // POSIX (ADR-011 D2 / finding 75): OWN the spawn so the debuggee's stdout/stderr go to
                // DrHook-owned pipes, not the inherited fds — which under an MCP stdio server are the
                // JSON-RPC channel. dbgshim's CreateProcessForLaunch offers no stdio redirection.
                // The launch starts the exit watch at the spawn, while the child is held (before any reaper), and on
                // failure throws LaunchFailedException having ended, read and reaped the child.
                dbgShim.LaunchWithDebuggerPosix(program, args, workingDirectory, env, TimeSpan.FromSeconds(30), whileRuntimeHeld,
                    out uint pidPosix, out pUnknown, out stdoutFd, out stderrFd, out Task<TargetExit> targetExit);
                posixPid = (int)pidPosix;
                try { targetProcess = Process.GetProcessById((int)pidPosix); } catch (ArgumentException) { /* exited already */ }
                DebugSession session = FromCordbg(dbgShim, sink, (int)pidPosix, pUnknown, ownsTarget: true,
                    targetProcess: targetProcess, naturalExitTimeout: naturalExitTimeout ?? DefaultNaturalExitTimeout, targetExit: targetExit,
                    entryModule: entryModule, imageBaseDir: launchedImageDir ?? ImageDirOf(targetProcess), targetRuntimeMajor: targetRuntimeMajor);
                session.BeginConsoleDrain(stdoutFd, stderrFd);
                return session;
            }

            // Windows (ADR-011 D2 on Windows / probe 64): OWN the spawn as on POSIX. dbgshim's
            // CreateProcessForLaunch let the debuggee share the host's stdin/stdout/stderr — probe 64 saw it
            // write to the MCP channel and read the client's request line. WindowsSpawn gives it NUL stdin and
            // DrHook-owned pipes, and applies env overrides in the same CreateProcess call.
            // FINDING 111: the attach runs inside the launch, while dbgshim's startup callback holds the target's runtime.
            // Attached after the launch returned, as on POSIX, Main had sometimes already started on Windows, so the
            // entry-module hold came from the attach's fake LoadModule events and a breakpoint missed the first call.
            DebugSession? windowsSession = null;
            dbgShim.LaunchWithDebuggerWindows(program, args, workingDirectory, env, TimeSpan.FromSeconds(30),
                (pCordb, pid, windowsTargetExit) =>
                {
                    whileRuntimeHeld?.Invoke(pid);
                    try { targetProcess = Process.GetProcessById(pid); } catch (ArgumentException) { /* exited already */ }
                    windowsSession = FromCordbg(dbgShim, sink, pid, pCordb, ownsTarget: true,
                        targetProcess: targetProcess, naturalExitTimeout: naturalExitTimeout ?? DefaultNaturalExitTimeout, targetExit: windowsTargetExit,
                        entryModule: entryModule, imageBaseDir: launchedImageDir ?? ImageDirOf(targetProcess), targetRuntimeMajor: targetRuntimeMajor,
                        targetIsProcessGroupRoot: true);   // WindowsSpawn: CREATE_NEW_PROCESS_GROUP
                },
                out WindowsSpawnedProcess spawned, out pUnknown, out Task<TargetExit> _, out bool holdRanOut);
            windowsChild = spawned;
            windowsSession!.BeginConsoleDrain(windowsChild.StdoutRead, windowsChild.StderrRead);
            windowsChild.Dispose(); // the process and thread handles; the session owns the pipe read ends now
            if (holdRanOut)
            {
                windowsSession.StartupHoldRanOut = true;
                sink.OnAnomaly(new EngineAnomaly(
                    DateTimeOffset.UtcNow, AnomalyKind.StartupHoldRanOut, "mcp-request", "Launch",
                    Observed: $"the runtime of process {windowsSession.ProcessId} was held at its start for {DbgShim.StartupHold.TotalSeconds:0} s and then let go, and the debugger had not attached by then",
                    Expected: "the debugger attaches while the runtime is held, before any of the program's code runs (finding 111)",
                    Context: new Dictionary<string, string>
                    {
                        ["pid"] = windowsSession.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        ["boundMs"] = DbgShim.StartupHold.TotalMilliseconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture),
                    }));
            }
            return windowsSession;
        }
        catch (LaunchFailedException)
        {
            // The launch ended, read and reaped its child, and released its pipes; nothing of it is left here.
            dbgShim.Dispose();
            throw;
        }
        catch
        {
            try { if (targetProcess is { HasExited: false }) targetProcess.Kill(); } catch { /* best effort */ }
            // Launched but not attached: no debugger's PAL will reap the child, and Process.Kill does not (the BCL does
            // not track a posix_spawn child), so reap it here rather than leave a zombie.
            if (posixPid > 0) Interop.PosixSignals.ReapChild(posixPid);
            if (stdoutFd >= 0) Interop.PosixSpawn.Close(stdoutFd);
            if (stderrFd >= 0) Interop.PosixSpawn.Close(stderrFd);
            if (windowsChild is not null)
            {
                windowsChild.StdoutRead.Dispose();
                windowsChild.StderrRead.Dispose();
                windowsChild.Dispose();
            }
            if (pUnknown != 0) Marshal.Release(pUnknown);
            dbgShim.Dispose();
            targetProcess?.Dispose();
            throw;
        }
    }

    /// <summary>Start background drains on a POSIX launch's redirected stdout/stderr read ends
    /// (ADR-011 D2). Draining is mandatory, not cosmetic: an undrained pipe fills (~64 KB) and the
    /// debuggee then blocks on its next write, stalling the session. D3 routes the text to the
    /// IDebugEventSink. No-op when no console pipes were created (fds = -1).</summary>
    internal void BeginConsoleDrain(int stdoutFd, int stderrFd)
    {
        _consoleStdoutFd = stdoutFd;
        _consoleStderrFd = stderrFd;
        if (stdoutFd >= 0) StartConsoleDrain(buffer => ReadFd(stdoutFd, buffer), ConsoleStream.Stdout);
        if (stderrFd >= 0) StartConsoleDrain(buffer => ReadFd(stderrFd, buffer), ConsoleStream.Stderr);
    }

    /// <summary>The Windows counterpart of <see cref="BeginConsoleDrain(int, int)"/>: the session takes
    /// ownership of the two pipe read ends and drains them the same way (probe 64).</summary>
    internal void BeginConsoleDrain(Microsoft.Win32.SafeHandles.SafeFileHandle stdoutPipe, Microsoft.Win32.SafeHandles.SafeFileHandle stderrPipe)
    {
        _consoleStdoutPipe = stdoutPipe;
        _consoleStderrPipe = stderrPipe;
        var stdout = new FileStream(stdoutPipe, FileAccess.Read, bufferSize: 0);
        var stderr = new FileStream(stderrPipe, FileAccess.Read, bufferSize: 0);
        StartConsoleDrain(buffer => ReadPipe(stdout, buffer), ConsoleStream.Stdout);
        StartConsoleDrain(buffer => ReadPipe(stderr, buffer), ConsoleStream.Stderr);
    }

    private void StartConsoleDrain(Func<byte[], int> read, ConsoleStream stream)
    {
        var thread = new Thread(() => DrainToSink(read, stream))
        {
            IsBackground = true,
            Name = stream == ConsoleStream.Stdout ? "drhook-console-out" : "drhook-console-err",
        };
        if (stream == ConsoleStream.Stdout) _consoleStdoutDrain = thread; else _consoleStderrDrain = thread;
        thread.Start();
    }

    private static unsafe int ReadFd(int fd, byte[] buffer)
    {
        fixed (byte* p = buffer) return (int)Interop.PosixSpawn.Read(fd, p, buffer.Length);
    }

    // A pipe whose last write end closed (the target exited) reads as 0; so does a handle closed at Dispose.
    private static int ReadPipe(FileStream pipe, byte[] buffer)
    {
        try { return pipe.Read(buffer, 0, buffer.Length); }
        catch (IOException) { return 0; }
        catch (ObjectDisposedException) { return 0; }
    }

    // ADR-011 D3: route the debuggee's redirected console output to the sink as OnConsoleOutput
    // events — surface-agnostic (the MCP layer buffers them in a BoundedConsoleSink drained by
    // drhook_drain_console; Mira surfaces consume the same events later). One UTF-8 Decoder per
    // stream handles multi-byte chars split across pipe reads. The drain must keep reading
    // regardless (an undrained pipe fills and the debuggee blocks), so a misbehaving sink can't
    // stall it — OnConsoleOutput throws are swallowed (the contract says sinks must not throw;
    // this is defense in depth on the drain thread).
    private void DrainToSink(Func<byte[], int> read, ConsoleStream stream)
    {
        byte[] buf = new byte[4096];
        char[] chars = new char[4096];
        System.Text.Decoder decoder = System.Text.Encoding.UTF8.GetDecoder();
        for (int n; (n = read(buf)) > 0;)
        {
            int charCount = decoder.GetChars(buf, 0, n, chars, 0, flush: false);
            if (charCount == 0) continue;
            var record = new ConsoleOutputRecord(DateTimeOffset.UtcNow, stream, new string(chars, 0, charCount));
            try { _sink.OnConsoleOutput(record); }
            catch { /* sink must not throw; swallow so the drain keeps reading (else the pipe fills and the debuggee blocks) */ }
        }
    }

    /// <summary>Shared post-cordbg setup: cast to <see cref="ICorDebug"/>, build the pump and
    /// callback vtable, register the handler, <c>DebugActiveProcess</c>, start the continue-loop.
    /// Same shape used by Attach and Launch.</summary>
    /// <summary>Best-effort directory of a process's main executable — for locating a single-file
    /// app's sidecar <c>.pdb</c> on Attach. Null if the main module can't be read (permissions/exited).</summary>
    private static string? ImageDirOf(Process? process)
    {
        try { return process?.MainModule?.FileName is { } file ? Path.GetDirectoryName(file) : null; }
        catch { return null; }
    }

    /// <summary>The .NET runtime MAJOR this debugger process is locked to (the first target it
    /// debugged), or null if it hasn't debugged anything yet. Surfaced so the MCP can report which
    /// runtime the live server is bound to. Finding 86.</summary>
    public static int? ProcessRuntimeMajor => _processRuntimeMajor;

    /// <summary>The target's .NET runtime MAJOR for the attach paths (a <see cref="Process"/> but no program/args): the runtime
    /// it has loaded, else what its main module's <c>runtimeconfig.json</c> asks for. Null if undetectable.</summary>
    private static int? RuntimeMajorOf(Process? process)
    {
        try
        {
            if (process is null) return null;
            return DbgShim.RuntimeMajorLoadedBy(process.Id) ?? (process.MainModule?.FileName is { } file ? RuntimeConfig.MajorOfImage(file) : null);
        }
        catch { return null; }
    }

    /// <summary>A debugger PROCESS can host the debug components (mscordbi/DAC) of only ONE .NET runtime
    /// major (finding 86): the first target debugged loads them process-globally and they never unload.
    /// Refuse a mismatched launch/attach UP FRONT — before dbgshim spawns/attaches — so the caller gets
    /// an actionable message instead of a late <c>CORDBG_E_DEBUG_COMPONENT_MISSING</c> (0x80131C3C) plus
    /// a leaked suspended spawn. A null (undetectable) target is permitted — never block on uncertainty.</summary>
    private static void GuardRuntimeLock(int? targetMajor)
    {
        if (_processRuntimeMajor is { } locked && targetMajor is { } target && target != locked)
            throw new InvalidOperationException(
                $"This DrHook debugger process is locked to .NET {locked} — the runtime of the first target it " +
                $"debugged — and cannot also debug a .NET {target} target: a debugger process can host only one " +
                $"runtime version's debug components (ICorDebug/mscordbi, finding 86; the masked failure is " +
                $"CORDBG_E_DEBUG_COMPONENT_MISSING / 0x80131C3C). Reconnect/restart the DrHook server to debug a " +
                $".NET {target} target, or pin this target to net{locked}.0 (for a file-based app: " +
                $"#:property TargetFramework=net{locked}.0).");
    }

    private static DebugSession FromCordbg(DbgShim dbgShim, IDebugEventSink sink, int processId, nint pUnknown, bool ownsTarget, Process? targetProcess, TimeSpan naturalExitTimeout, Task<TargetExit> targetExit, string? entryModule = null, string? imageBaseDir = null, int? targetRuntimeMajor = null, bool targetIsProcessGroupRoot = false, bool holdAtAttach = false)
    {
        CallbackPump? pump = null;
        ManagedCallbackHost? callback = null;
        try
        {
            var cordbg = (ICorDebug)Wrappers.GetOrCreateObjectForComInstance(pUnknown, CreateObjectFlags.None);
            ThrowIfFailed(cordbg.Initialize(), "ICorDebug.Initialize");

            pump = new CallbackPump(sink);
            callback = new ManagedCallbackHost(pump);
            ThrowIfFailed(cordbg.SetManagedHandler(callback.NativePointer), "ICorDebug.SetManagedHandler");

            ThrowIfFailed(cordbg.DebugActiveProcess((uint)processId, 0, out nint pProcess), "ICorDebug.DebugActiveProcess");
            var controller = (ICorDebugController)Wrappers.GetOrCreateObjectForComInstance(pProcess, CreateObjectFlags.None);

            // Drive the continue-loop now that the process controller exists. The resume handler
            // arms a stepper on the stopped thread for step resumes (no-op for a plain continue),
            // then Continues. The pause handler synchronizes the running debuggee for an AsyncBreak
            // (DebugSession.Pause). Both are routed through the worker so the controller has a single
            // caller. Callbacks enqueued since SetManagedHandler (if any) drain immediately.
            // ADR-011 Layer 2: on launch, hold the process at the entry assembly's LoadModule (modules
            // loaded, before main) so a breakpoint can be armed there. Opt-in via entryModule; attach
            // and hold-less launch pass null and never hold. One-shot — the closure consumes itself.
            Func<nint, bool>? moduleHold = null;
            if (entryModule is not null)
            {
                bool held = false;
                moduleHold = pModule =>
                {
                    if (held) return false;
                    string? stem = System.IO.Path.GetFileNameWithoutExtension(RuntimeNavigation.ModuleName(pModule));
                    if (!string.Equals(stem, entryModule, StringComparison.OrdinalIgnoreCase)) return false;
                    held = true;
                    return true;
                };
            }
            // Construct the session before Start so the pump's per-LoadModule hook can call
            // session.TryBindPending (full pending-breakpoints). Start begins the worker; nothing
            // drains until then, so building the session first is race-free.
            var session = new DebugSession(processId, dbgShim, pump, callback, cordbg, controller, sink, pUnknown, pProcess, ownsTarget, targetProcess, naturalExitTimeout, imageBaseDir, targetExit, targetIsProcessGroupRoot);
            pump.Start(
                (kind, thread) =>
                {
                    if (kind == ResumeKind.RunOn) session.SetStepBreakpointsAgain();
                    else if (kind != ResumeKind.Continue) session.ArmStep(thread, kind);
                    return controller.Continue(0);
                },
                () =>
                {
                    // A step made of breakpoints keeps them at a pause. One that is told to the caller takes them away where every told stop does (WaitForStop);
                    // the session's own halt during an evaluation is told to nobody, and the step goes on beside it. Taken away here and set again at the same
                    // halt, a hit the stepped thread had come to was lost, and the step ended a statement later (omega-windows, 2026-12-31: 2 of 10 runs of
                    // the step beside evaluations that are each halted at once, none of 30 since).
                    controller.Stop(0);
                },
                moduleHold,
                pModule =>
                {
                    session.MarkUserCode(pModule);
                    session.TryBindPending(pModule);
                    session.TellStepOfModule(pModule);
                },
                targetProcess is null ? null : () => session.TargetHasExited,
                holdAtAttach,
                session.IsCurrentStep,
                session.JudgeStop,
                session.OthersNeeded,
                session.ArmStep);
            // First successful attach locks this PROCESS to the target's runtime major — dbgshim has now
            // loaded that version's mscordbi/DAC, and they never unload. Finding 86.
            _processRuntimeMajor ??= DbgShim.RuntimeMajorLoadedBy(processId) ?? targetRuntimeMajor;
            return session;
        }
        catch
        {
            pump?.Dispose();
            callback?.Dispose();
            throw;
        }
    }

    /// <summary>Block until the debuggee next stops (breakpoint, step complete, exception, or
    /// <c>Debugger.Break</c>), up to <paramref name="timeout"/>. Returns null on timeout (still
    /// running); a <see cref="StopReason.ProcessExited"/> result means the session is over, and every later wait returns
    /// it at once. Its <see cref="StopInfo.Detail"/> says so when the target ended while a condition was evaluated.
    /// While stopped the debuggee is frozen — inspect, then <see cref="Resume"/>.
    ///
    /// When at least one exception filter has been armed via <see cref="ArmExceptionFilter"/>,
    /// non-matching <see cref="StopReason.Exception"/> stops are auto-resumed inside the wait
    /// (the deadline budget is preserved across resumes), except an unhandled exception's, which surfaces as it does
    /// with no filter. With no filter armed, only an unhandled
    /// exception surfaces; every phase of a caught one is resumed the same way (Martin's decision,
    /// 2026-11-30, finding 121). Until then every exception stop surfaced, which probes 26/27 recorded.</summary>
    public StopInfo? WaitForStop(TimeSpan timeout) => WaitForStop(timeout, CancellationToken.None);

    /// <summary>As <see cref="WaitForStop(TimeSpan)"/>, and <paramref name="cancel"/> ends the wait with
    /// <see cref="OperationCanceledException"/>, within <see cref="CallbackPump"/>'s poll of 100 ms; a stop or a loss
    /// that has come is returned first. The debuggee then runs on, as after a timeout.</summary>
    public StopInfo? WaitForStop(TimeSpan timeout, CancellationToken cancel)
    {
        StopInfo? stop;
        try { stop = NextSurfacedStop(timeout, cancel); }
        // The target ended, or was killed, while a policy read it: what the read then met is the end, not a fault.
        catch (Exception ex) when (ex is not OperationCanceledException && End is not null) { stop = End; }
        // A stop that reaches the caller answers the pauses asked before it: a pause still queued behind it is dropped,
        // not served at the next resume (CallbackPump.AnswerPauses).
        if (stop is not null) _pump.AnswerPauses();
        // And nothing of a step stays in the target while the caller looks at it: a step made of breakpoints keeps them through the stops
        // that are not told (ADR-024), and what the caller evaluates here runs the target.
        if (stop is { EndsSession: false } && !IsDebuggerLost) TakeStepBreakpointsAway();
        return stop;
    }

    /// <summary>Look at the target from outside for a thread that runs where there is no instruction (<see cref="ThreadAtNoInstruction"/>,
    /// finding 180). For the caller whose wait for a stop ended with none: a target that runs tells nothing, and so does one that can neither halt
    /// nor end. When such a thread is read, the debugger is lost by it, and that stop is returned, as every later wait returns it: a request for
    /// the target's halt would never return. Null when none was read, and the session is as it was. Each thread of the target is held for the
    /// length of a reading of its registers, up to three times, and nothing is asked of .NET; it is an act of its own and not part of every wait,
    /// for a caller that waits in short slices would hold the threads again and again. Windows arm64; null elsewhere.</summary>
    public StopInfo? LookForAThreadAtNoInstruction()
    {
        if (End is not null) return null; // ended or lost already: the wait tells it
        if (ThreadAtNoInstruction.In(ProcessId) is not { } thread) return null;
        _pump.LoseByThreadAtNoInstruction(ProcessId, thread);
        return _pump.LostStop; // this loss, or one that came first
    }

    /// <summary>The next stop for the caller, after the stops this session resumes by itself: a hit of a removed
    /// breakpoint, a breakpoint or exception whose policy declines it, and a handled exception when no filter is armed.
    /// Those are resumed only here, on the caller's thread, where a policy's evaluation can run the target.</summary>
    // The end of the step under way that came while a policy's evaluation ran, and its thread. The evaluation runs the target, and the
    // step's own stop is queued behind the breakpoint's when both are at one place.
    private (StopInfo Stop, nint Thread, string What)? _stepEndPassedOver;

    // The breakpoints hit at the place under judgment, while they are judged.
    private List<BreakpointEntry>? _alsoHere;

    /// <summary>A breakpoint or exception filter has declined its stop. The step that ended meanwhile, or at the same place, is then the
    /// stop; null when none did, and the target runs on. Until 2026-12-25 a step that ended at a breakpoint whose condition called code
    /// and was false never ended: the evaluation took the step's stop, and the target ran on.</summary>
    private StopInfo? StepEndedHere()
    {
        if (End is not null) return null; // the target ended meanwhile: the next wait tells it
        if (_stepEndPassedOver is { } passed)
        {
            _pump.StopAt(passed.Thread);
            lock (_passedOver) _passedOver.RemoveAll(p => p.What == passed.What); // it is told as the stop
            return passed.Stop;
        }
        lock (_stepGate) return _stepBreakpoints.AfterDecline(_pump.StopThread);
    }

    private StopInfo? NextSurfacedStop(TimeSpan timeout, CancellationToken cancel)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + timeout;
        while (true)
        {
            TimeSpan remaining = deadline - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero) return null;
            StopInfo? stop = _pump.WaitForStop(remaining, cancel);
            if (stop is null) return null;
            _stepEndPassedOver = null;

            // ADR-020 D4: a held eval ends when its code returns, which a resume may let it do. Its end is a stop at the
            // place the eval began, told as such; the exceptions before it are the abort's own, raised as the code returns.
            if (_held is { } held && RuntimeNavigation.ThreadId(_pump.StopThread) == held.Info.ThreadId)
            {
                if (stop.Reason is StopReason.EvalComplete or StopReason.EvalException) return stop with { Detail = EndHeld(stop) };
                if (stop.Reason == StopReason.Exception) { _pump.RunOn(); continue; }
            }

            // Breakpoint stops: evaluate the entry's policy on the caller thread (where the pump is
            // free to service func-eval Resume/WaitForStop cycles). Without a policy attached, surface
            // directly — backward compatible. With a policy, the gates / action / suspend decision
            // determines surface, auto-resume, or condition fault. ADR-010 Increment 2c.
            if (stop.Reason == StopReason.Breakpoint)
            {
                BreakpointEntry? entry = FindBreakpointEntry(_pump.LastBreakpointPointer);
                // A hit of a breakpoint that is no longer set: every breakpoint this session creates has an entry until
                // it is removed. Another thread hit it before the removal, and ICorDebug delivered that hit at the
                // Continue after it (probe 126: with 8 threads, 268 such hits in 46 of 50 removals, none on the thread
                // of the stop it was removed at). The removal is kept: the hit is resumed, as one a policy declines.
                if (entry is null) { _pump.RunOn(); continue; }
                // Count EVERY hit here, policy or not (dogfood finding 2026-10-03: a policy-less breakpoint read
                // hits=0 on the dashboard while stopped at it — the count was only kept inside policy evaluation).
                entry.HitCount++;
                // The thread stands at the breakpoint, or the hit says where it stands. Its newest frame is not the hit's then, and nothing that
                // reads the frame is asked: a condition stops the hit, a message is logged as not rendered (HitThread.WithoutItsFrame). Until
                // 2026-12-31 every such hit of a breakpoint with a policy stopped, a logpoint's too.
                if (AwayFromItsHit(_pump.StopThread, _pump.LastBreakpointPointer, "a breakpoint's hit", "mcp-request") is { } away)
                {
                    HitWithoutItsFrame hit = HitThread.WithoutItsFrame(entry.Policy, () => ++entry.Matches);
                    if (hit.LogsItsMessageAsNotRendered)
                        _sink.OnLog(new LogRecord(DateTimeOffset.UtcNow, $"<log fault: {away} The message was not rendered: it reads the newest frame.>", IsFault: true));
                    if (hit.Stops) return stop with { Detail = away + hit.NotEvaluated };
                    if (StepEndedHere() is { } endedHere) return endedHere;
                    _pump.RunOn();
                    continue;
                }
                if (entry.Policy is null) return stop;

                // Each of several breakpoints at one place has a hit of its own, queued behind this one, and an evaluation lets those come: they
                // are judged here, at the same stop. From 2026-12-22 to 2026-12-26 they were passed over, and a logpoint beside a condition that called
                // code logged nothing (finding 167).
                _alsoHere = new() { entry };
                StopInfo? surfaced = null;
                try
                {
                    for (int i = 0; i < _alsoHere.Count && End is null; i++)
                    {
                        BreakpointEntry at = _alsoHere[i];
                        if (i > 0) at.HitCount++;
                        PolicyVerdict verdict = at.Policy is null ? new PolicyVerdict(PolicyOutcome.Surface) : EvaluatePolicy(at.Policy, () => ++at.Matches);
                        if (verdict.Outcome == PolicyOutcome.ConditionFault)
                            surfaced = surfaced is { Reason: StopReason.ConditionError } before ? before with { Detail = $"{before.Detail}; {verdict.Fault}" }
                                : new StopInfo(StopReason.ConditionError, Detail: verdict.Fault);
                        else if (verdict.Outcome != PolicyOutcome.Resume) surfaced ??= stop;
                        if (_held is not null) break; // the target is halted in the evaluated code, and nothing more can be asked of it
                    }
                }
                finally { _alsoHere = null; }
                if (End is { } end) return end with { Detail = surfaced?.Detail };
                if (surfaced is not null) return surfaced;
                if (StepEndedHere() is { } ended) return ended;
                _pump.RunOn();
                continue;
            }

            if (stop.Reason == StopReason.BreakpointWithoutPlace)
            {
                if (FindBreakpointEntry(_pump.LastBreakpointPointer) is not { } without) { _pump.RunOn(); continue; } // removed since, as above
                // A hot method is compiled again on a thread of the runtime's own, which runs none of the program's code: such a stop names no thread.
                bool ownThread = Frames.WalkManagedFrames(_pump.StopThread).All(f => f.Token == 0);
                if (ownThread) _pump.StopAt(0);
                return stop with { Detail = SayWithoutPlace(without) + (ownThread ? " The runtime compiled it on a thread of its own, so this stop has no location, stack or locals, and cannot be stepped." : "") };
            }

            // Exception stops: type filter + per-filter policy. Same structure as the breakpoint path
            // above. With no filter armed, only an unhandled exception surfaces (finding 121): a test run's
            // failing assertion, or the runtime's own caught exceptions, stopped a session once per phase, so
            // "continue to the end" took 9 continues or more, and an exception breakpoint asks for those stops.
            if (stop.Reason == StopReason.Exception)
            {
                if (_exceptionFilters.Count == 0)
                {
                    if (stop.ExceptionKind == ExceptionStopKind.Unhandled) return stop;
                    _pump.RunOn();
                    continue;
                }
                ExceptionFilterInfo? match = FindMatchingExceptionFilter(stop.ExceptionKind);
                if (match is null)
                {
                    // An unhandled exception stops the session whether a filter is armed or not: an exception
                    // breakpoint asks for more stops, never for fewer. Until 2026-12-15 arming any filter resumed an
                    // unhandled exception that matched none, and the process died with no stop (DrHook audit, item 6).
                    if (stop.ExceptionKind == ExceptionStopKind.Unhandled) return stop;
                    _pump.RunOn();
                    continue;
                }

                ExceptionFilterState state = _exceptionFilterState[match.Id];
                state.HitCount++; // every matching hit, policy or not
                if (state.Policy is not null)
                {
                    PolicyVerdict verdict = EvaluatePolicy(state.Policy, () => ++state.Matches);
                    switch (verdict.Outcome)
                    {
                        case PolicyOutcome.Resume: if (StepEndedHere() is { } ended) return ended; _pump.RunOn(); continue;
                        case PolicyOutcome.ConditionFault: return End is { } end ? end with { Detail = verdict.Fault } : new StopInfo(StopReason.ConditionError, Detail: verdict.Fault);
                        default: return stop;
                    }
                }

                return stop;
            }

            // Other stops (Step, Break, EvalComplete, EvalException, Pause, ProcessExited) surface as-is.
            return stop;
        }
    }

    private ExceptionFilterInfo? FindMatchingExceptionFilter(ExceptionStopKind actualPhase)
    {
        // Walk the exception's full type chain (across modules via ICorDebugType.GetBase, probe 37)
        // so a filter on a base class (e.g. "System.Exception") matches any subclass — finding 47.
        IReadOnlyList<string> chain = Interop.ExceptionInspector.CurrentExceptionTypeChain(_pump.StopThread);
        if (chain.Count == 0) return null;
        foreach (ExceptionFilterInfo f in _exceptionFilters)
            if (f.MatchesChain(chain, actualPhase)) return f;
        return null;
    }

    /// <summary>Resume a stopped debuggee so it runs to the next stop or exit. A step that another stop came before is
    /// given up: the target does not stop again where it would have ended.</summary>
    public void Resume()
    {
        RefuseIfOver(nameof(Resume));
        CancelUnfinishedStep();
        _pump.ForgetKeptStepEnd(); // the worker is parked at the stop this resumes from
        TakeStepBreakpointsAway();
        _pump.Resume();
    }

    /// <summary>The request an owned <see cref="Dispose"/> sends its target after the detach, asking it to exit (ADR-016
    /// 6.2, 6.4): SIGTERM on Linux and macOS; on Windows CTRL+BREAK to the target's process group, for a target this
    /// session launched, which roots a group of its own (<see cref="Interop.WindowsSpawn"/>). Null when there is none: for
    /// a borrowed target, and on Windows for an attached one, whose group is not known. Windows does not document what
    /// <c>GenerateConsoleCtrlEvent</c> does with a PID that roots no group.</summary>
    public string? ExitRequest => !_ownsTarget ? null
        : !OperatingSystem.IsWindows() ? "SIGTERM"
        : _targetIsProcessGroupRoot ? "CTRL+BREAK" : null;

    /// <summary>Send the owned target its <see cref="ExitRequest"/> and wait up to <paramref name="timeout"/> for it to
    /// exit. Returns true if it exited within the window, false if it still runs. Does NOT force-kill on timeout: the
    /// caller chooses the next action (<see cref="Abandon"/> to escalate; retry; wait longer).
    ///
    /// <para>A target with a handler for the request cancels its work and exits; one without ends at once: killed by
    /// signal 15 on Unix (finding 68), exit code <c>0xC000013A</c> on Windows (finding 112). On Windows the request
    /// is sent by way of the target's console, which is not this process's (<see cref="Interop.WindowsConsoleBreak"/>,
    /// finding 117).</para>
    ///
    /// <para>Throws <see cref="InvalidOperationException"/> when the session has no exit request: a Borrowed (Attach)
    /// session, whose target's lifecycle is the caller's, and on Windows an attached one.</para></summary>
    /// <exception cref="InvalidOperationException">The session has no <see cref="ExitRequest"/>.</exception>
    public bool RequestExit(TimeSpan timeout)
    {
        if (!_ownsTarget)
        {
            throw new InvalidOperationException(
                "RequestExit is valid only for Owned sessions (AttachAndOwn / Launch). Borrowed Attach " +
                "sessions don't own the target's lifecycle — the caller does. To terminate a Borrowed " +
                "target, the caller (who owns it) should signal it via their own process-management path.");
        }
        if (ExitRequest is null)
        {
            throw new InvalidOperationException(
                "On Windows the exit request is CTRL+BREAK to the target's own process group, which a target has when this " +
                "session launched it (ADR-016 6.4). An attached target's group is not known, so it has no exit request.");
        }
        if (TargetHasExited) return true;

        if (OperatingSystem.IsWindows())
        {
            Interop.ConsoleBreakOutcome outcome = Interop.WindowsConsoleBreak.SendTo(ProcessId);
            if (outcome.Deviation is not null)
            {
                _sink.OnAnomaly(new EngineAnomaly(
                    DateTimeOffset.UtcNow, AnomalyKind.UnexpectedHResult, "mcp-request",
                    "RequestExit (CTRL+BREAK by way of the target's console)",
                    Observed: outcome.Deviation,
                    Expected: "attached to the target's console, sent CTRL+BREAK to its group, and back on this process's parent's console (finding 117)",
                    Context: new Dictionary<string, string> { ["pid"] = ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), ["sent"] = outcome.Sent ? "true" : "false" }));
            }
            if (!outcome.Sent) return TargetHasExited;
            return WaitForTargetExit((int)timeout.TotalMilliseconds);
        }

        try
        {
            int rc = Interop.PosixSignals.Kill(_targetProcess.Id, Interop.PosixSignals.SIGTERM);
            if (rc != 0)
            {
                int err = Marshal.GetLastWin32Error();
                _sink.OnAnomaly(new EngineAnomaly(
                    DateTimeOffset.UtcNow, AnomalyKind.UnexpectedHResult, "mcp-request",
                    "RequestExit (libc.kill SIGTERM)",
                    Observed: $"kill returned {rc}, errno {err}",
                    Expected: "0 (signal queued for delivery)",
                    Context: new Dictionary<string, string> { ["pid"] = _targetProcess.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), ["errno"] = err.ToString(System.Globalization.CultureInfo.InvariantCulture) }));
                return TargetHasExited;
            }
        }
        catch (Exception ex)
        {
            _sink.OnAnomaly(new EngineAnomaly(
                DateTimeOffset.UtcNow, AnomalyKind.UnexpectedCleanupException, "mcp-request",
                "RequestExit (libc.kill)",
                Observed: $"{ex.GetType().Name}: {ex.Message}",
                Expected: "kill returns 0 on success or -1+errno on failure",
                Context: null));
            return TargetHasExited;
        }

        return WaitForTargetExit((int)timeout.TotalMilliseconds);
    }

    /// <summary>Forcibly terminate the target and tear down the session: the extraordinary end (ADR-016 6.3), for a
    /// target that will not end otherwise, such as an eternal loop or a deadlock. It is a kill through the operating
    /// system, the same for an owned and a borrowed target (F-010-1).
    ///
    /// <para>The order (ADR-016 6.3, replacing ADR-008's Decision 3):</para>
    /// <list type="number">
    /// <item>The target is stopped first, so that no request of the debugger's is in flight when it dies. A target held
    /// at a stop already is stopped. A running one is paused, and Abandon waits up to <paramref name="stopBound"/>
    /// (<see cref="DefaultAbandonStopBound"/>) for any stop.</item>
    /// <item>It is killed: while stopped, it runs no more code; if it did not stop within the bound, while running, as
    /// before.</item>
    /// <item><see cref="Dispose"/>'s dead-target teardown.</item>
    /// </list>
    ///
    /// <para>Why: a kill while the target was synchronized was clean, 30 of 30 at a Pause stop and 30 of 30 at the
    /// unhandled-exception stop (finding 104), because no request is in flight to the dying target (finding 105). A
    /// kill of a running, attached target is finding 100's route. A stopped target cannot run a SIGTERM handler, and a
    /// SIGTERM to an attached target without one lost the debugger in 6 of 14 sessions (finding 112), so the 200 ms
    /// SIGTERM grace of ADR-008 is gone: a request the target may honour is <see cref="Dispose"/>'s path.</para>
    ///
    /// <para>A target that does not stop within the bound is killed while running and may still leave this process's
    /// debugger hung (findings 100, 105); the remedy for that is the debugger worker process (ADR-016 6.7). The
    /// returned <see cref="AbandonOutcome"/> says which it was. No-op on a disposed session.</para></summary>
    public AbandonOutcome Abandon(TimeSpan? stopBound = null)
    {
        if (Volatile.Read(ref _disposed) != 0) return AbandonOutcome.SessionAlreadyEnded;

        AbandonOutcome outcome = AbandonOutcome.TargetAlreadyEnded;
        if (!TargetHasExited)
        {
            bool stopped = !IsDebuggerLost && StopBeforeKill(stopBound ?? DefaultAbandonStopBound);
            if (!TargetHasExited)
            {
                // The death-detection Process handle is held for both modes (finding 66); Dispose's dead-target path
                // then tears down cleanly (settle + Detach, no active mscordbi pushes against the dead target).
                TryKillTargetAndSettle();
                outcome = stopped ? AbandonOutcome.KilledWhileStopped : AbandonOutcome.KilledWhileRunning;
            }
        }

        Dispose();
        return outcome;
    }

    /// <summary>Bring the target to a stop before Abandon kills it: true when it is held at one. A target the pump holds
    /// at a stop already is stopped (a pause asked for then would queue behind that stop). Otherwise a pause is
    /// requested and any stop that comes within <paramref name="bound"/> counts: the pump holds the target at it
    /// until it is resumed, which nothing does before the kill. The pump's own wait is used, not
    /// <see cref="WaitForStop"/>, so no breakpoint policy resumes the stop.</summary>
    private bool StopBeforeKill(TimeSpan bound)
    {
        if (_pump.IsParked) return true;
        try { _pump.RequestPause(); }
        catch (Exception) { return false; }
        StopInfo? stop = _pump.WaitForStop(bound);
        return stop is not null && stop.Reason is not (StopReason.ProcessExited or StopReason.DebuggerLost) && _pump.IsParked;
    }

    /// <summary>True when <see cref="Dispose"/> detached from an owned target, asked it to exit, and it was still running
    /// when the natural-exit bound expired, or, for an owned target with no <see cref="ExitRequest"/> (on Windows, an
    /// attached one), whenever it was running at the detach (ADR-016 6.2 and 6.4). The target is left running, un-debugged; the client ends it with
    /// <see cref="KillLeftRunningTarget"/>, or lets it finish.</summary>
    public bool TargetLeftRunning => _targetLeftRunning;

    /// <summary>End a target <see cref="Dispose"/> left running (<see cref="TargetLeftRunning"/>): a kill through the
    /// operating system, of that process only. Its identity is checked first: on Unix its PID together with its start
    /// time, and the reap of its end waits for this kill, so a PID the system has given to another process is never
    /// signalled; on Windows the process handle DrHook holds. Returns false when the target had already ended, and
    /// sends nothing then. How it ended is read with <see cref="TargetExitWithin"/>.</summary>
    /// <exception cref="InvalidOperationException">The session did not leave its target running.</exception>
    public bool KillLeftRunningTarget()
    {
        if (!_targetLeftRunning)
            throw new InvalidOperationException("KillLeftRunningTarget is for a target this session's Dispose left running (ADR-016 6.2).");
        lock (_leftRunningGate)
        {
            if (TargetHasExited) return false;
            KillThroughOs();
            return true;
        }
    }

    /// <summary>Interrupt a RUNNING debuggee (AsyncBreak). Synchronizes the process via
    /// <c>ICorDebugController.Stop</c>; the next <see cref="WaitForStop"/> returns a
    /// <see cref="StopReason.Pause"/> stop. Resume via <see cref="Resume"/> like any other stop.
    /// If a callback-driven stop is already in flight, that stop surfaces first and answers the pause: the target is
    /// stopped. Asked while the caller is at a stop, the pause queues behind it and fires once the stop is resumed. Asked
    /// before the target has answered an attach, it holds the target at that answer (finding 172).</summary>
    public void Pause()
    {
        RefuseIfOver(nameof(Pause));
        _pump.RequestPause();
    }

    /// <summary>Halt the running debuggee, do <paramref name="act"/>, and let it run on: for an operation that is valid
    /// only while stopped, such as setting a breakpoint, asked of a debuggee that runs. A step that has not completed goes
    /// on. Returns the stop it halted at:
    /// <list type="bullet">
    /// <item><see cref="StopReason.Pause"/>: done, and the debuggee runs again;</item>
    /// <item>a stop of the debuggee's own that came first: done, and the debuggee is at that stop, the caller's to resume;</item>
    /// <item>the session's end: not done;</item>
    /// <item>null, no stop within <paramref name="bound"/>: not done. The pause stays asked, and its stop may still come.</item>
    /// </list></summary>
    public StopInfo? WhileHalted(TimeSpan bound, Action act)
    {
        Pause();
        StopInfo? stop = WaitForStop(bound);
        if (stop is null || stop.EndsSession) return stop;
        try { act(); }
        finally { if (stop.Reason == StopReason.Pause) _pump.RunOn(); }
        return stop;
    }

    private enum PolicyOutcome { Resume, Surface, ConditionFault }

    /// <summary>A policy's verdict, and what made a <see cref="PolicyOutcome.ConditionFault"/>.</summary>
    private readonly record struct PolicyVerdict(PolicyOutcome Outcome, string? Fault = null);

    /// <summary>Run a stop's policy: condition → hit count, of the hits it held at → action (log) → suspend decision.
    /// Invoked from <see cref="WaitForStop"/>'s caller-thread evaluation path for both breakpoint and
    /// exception-filter locations, so the fault path and best-effort logging behave identically
    /// across location kinds.</summary>
    // countMatch counts this hit as one whose condition held, and gives its ordinal among those. Until 2026-12-23 the gate counted every
    // hit, before the condition, and "the 3rd hit where n > 5" was the third hit, if n > 5 there (DrHook audit, item 11).
    //
    // ADR-020: a condition or a log message whose evaluation did not end as asked faults with what the eval found
    // (a getter that did not return and where it was, a refusal's HRESULT), not only with the eval's status. An aborted
    // eval leaves the session at this stop again, so the fault is told here. A held one leaves the target halted with
    // its thread in the getter, so even a logpoint surfaces then: resuming it is not what a logpoint asked for.
    private PolicyVerdict EvaluatePolicy(BreakpointPolicy policy, Func<int> countMatch)
    {
        _evalEnd = null;
        List<LocalValue> locals = new();
        List<ArgumentValue> arguments = new();
        ReadVariables(nameof(EvaluatePolicy), locals, arguments, 0, null, 0);
        IEvalContext context = new EvalContext(locals, arguments);
        if (policy.Condition is { } condition)
        {
            bool holds;
            try { holds = condition(context); }
            catch (Exception ex)
            {
                string fault = _evalEnd ?? ex.Message;
                _sink.OnLog(new LogRecord(DateTimeOffset.UtcNow, $"condition fault: {fault}", IsFault: true));
                return new(PolicyOutcome.ConditionFault, $"The condition could not be evaluated: {fault}");
            }
            if (!holds) return new(PolicyOutcome.Resume);
        }

        int match = countMatch();
        if (policy.HitCount is { } gate && !gate.Admits(match)) return new(PolicyOutcome.Resume);

        if (policy.LogMessage is { } render)
        {
            string? fault = null;
            string message;
            try { message = render(context); }
            catch (Exception ex) { fault = _evalEnd ?? ex.Message; message = $"<log fault: {fault}>"; }
            _sink.OnLog(new LogRecord(DateTimeOffset.UtcNow, message, IsFault: fault is not null));
            if (_held is { } held) return new(PolicyOutcome.ConditionFault, $"The log message could not be rendered: {fault ?? held.Info.Describe()}");
        }

        return new(policy.Suspend == SuspendPolicy.None ? PolicyOutcome.Resume : PolicyOutcome.Surface);
    }

    /// <summary>Linear-scan lookup of the <see cref="BreakpointEntry"/> whose
    /// <c>ICorDebugBreakpoint</c> pointer matches <paramref name="breakpointPtr"/>. Returns null if
    /// none — used by <see cref="WaitForStop"/>'s caller-thread policy evaluation after the pump
    /// publishes a Breakpoint stop with <see cref="CallbackPump.LastBreakpointPointer"/> set.</summary>
    private BreakpointEntry? FindBreakpointEntry(nint breakpointPtr)
    {
        if (breakpointPtr == 0) return null;
        for (int i = 0; i < _breakpoints.Count; i++)
            if (_breakpoints[i].Places.Any(p => p.Breakpoint == breakpointPtr)) return _breakpoints[i];
        return null;
    }

    /// <summary>Step into calls from the current stop. Completion surfaces as a
    /// <see cref="StopReason.Step"/> from <see cref="WaitForStop"/>. Valid only while stopped.</summary>
    public void StepInto()
    {
        RefuseIfOver(nameof(StepInto));
        _pump.StepInto();
    }

    /// <summary>Step over calls from the current stop. Completion surfaces as a
    /// <see cref="StopReason.Step"/> from <see cref="WaitForStop"/>. Valid only while stopped.</summary>
    public void StepOver()
    {
        RefuseIfOver(nameof(StepOver));
        _pump.StepOver();
    }

    /// <summary>Step out of the current frame. Completion surfaces as a
    /// <see cref="StopReason.Step"/> from <see cref="WaitForStop"/>. Valid only while stopped.</summary>
    public void StepOut()
    {
        RefuseIfOver(nameof(StepOut));
        _pump.StepOut();
    }

    /// <summary>Names of the modules loaded in the target (process → app domains → assemblies →
    /// modules). Valid only while the debuggee is stopped (after <see cref="WaitForStop"/>) —
    /// ICorDebug enumeration requires the process to be synchronized.</summary>
    public IReadOnlyList<string> EnumerateModules()
    {
        RefuseUnlessStopped(nameof(EnumerateModules));
        return RuntimeNavigation.ModuleNames(_pProcess);
    }

    /// <summary>The managed call stack at the current stop, top frame first, as
    /// "Type.Method @ file:line" when a Portable PDB is available (else "Type.Method";
    /// "[external]" for native/internal frames). Valid only while the debuggee is stopped
    /// (after <see cref="WaitForStop"/>).</summary>
    /// <remarks><paramref name="thread"/> chooses another thread by the operating system's id (ADR-018), by default the stop's own.</remarks>
    public IReadOnlyList<string> GetStackFrames(int? thread = null)
    {
        RefuseUnlessStopped(nameof(GetStackFrames));
        using ChosenThread chosen = Choose(thread);
        IReadOnlyList<FrameLocation> frames = FrameLocationsOf(chosen.Pointer);
        List<string> result = new(frames.Count);
        foreach (FrameLocation f in frames) result.Add(f.Display);
        return result;
    }

    /// <summary>The operating system's id of the thread that the current stop's frames and variables are of, as
    /// <c>StackInspector</c> names threads; null at a stop that names none, a Pause. Valid only while the debuggee is stopped.</summary>
    public int? StoppedThreadId
    {
        get
        {
            RefuseUnlessStopped(nameof(StoppedThreadId));
            return RuntimeNavigation.ThreadId(ThreadAtStop) is var id and not 0 ? id : null;
        }
    }

    /// <summary>The managed call stack at the current stop, top frame first, as structured
    /// <see cref="FrameLocation"/>s — each pairs the "Type.Method @ file:line" <see cref="FrameLocation.Display"/>
    /// with the structured <see cref="FrameLocation.File"/> (the FULL source path, NOT the basename the
    /// display abbreviates to) and <see cref="FrameLocation.Line"/> resolved from the module's Portable PDB
    /// (both null when no PDB / for native/internal frames). The full path is what a source-rendering view
    /// (ADR-012) needs to open the file; <see cref="GetStackFrames"/> is the display-only projection of this.
    /// Valid only while the debuggee is stopped (after <see cref="WaitForStop"/>).</summary>
    public IReadOnlyList<FrameLocation> GetStackFrameLocations()
    {
        RefuseUnlessStopped(nameof(GetStackFrameLocations));
        return FrameLocationsOf(ThreadAtStop);
    }

    /// <summary>Arm a step on the stopped thread, on the pump's worker, which Continues after it. A step over or into runs to
    /// the next statement with a line (<see cref="StepRangesOf"/>). An arm that fails leaves no step: the Continue then runs
    /// the target freely, and the anomaly says why. Where the step is made of breakpoints alone (ADR-024), .NET's is not armed.</summary>
    private void ArmStep(nint pThread, ResumeKind kind)
    {
        lock (_stepGate)
        {
            if (_stepsEnded) return; // the session is detaching: the worker only continues the target
            CancelUnfinishedStep();
            _pump.ForgetKeptStepEnd(); // on the worker, which arms
            Volatile.Write(ref _lastSteppedThread, RuntimeNavigation.ThreadId(pThread));
            if (_stepBreakpoints.Make(pThread, kind)) return;
            bool inUserCode = false;
            IlRange[]? statement = kind is ResumeKind.StepInto or ResumeKind.StepOver ? StepRangesOf(pThread, out inUserCode) : null;
            if (Stepping.Arm(pThread, kind, statement, inUserCode, out _stepper) is < 0 and int armed)
                _sink.OnAnomaly(new EngineAnomaly(
                    DateTimeOffset.UtcNow, AnomalyKind.UnexpectedHResult, "pump-worker", $"Stepping.Arm ({kind})",
                    Observed: $"HRESULT 0x{armed:X8}",
                    Expected: "S_OK: the step armed, and its StepComplete ends it",
                    Context: new Dictionary<string, string>
                    {
                        ["hresult"] = $"0x{armed:X8}",
                        ["ranges"] = statement is null ? "none" : string.Join(", ", statement.Select(r => $"IL {r.Start}..{r.End}")),
                    }));
        }
    }

    /// <summary>Whether <paramref name="stepper"/> is the last step armed and not given up. A step's end that was queued behind
    /// another stop is delivered after the step was given up (<see cref="CancelUnfinishedStep"/>). The queued event holds a
    /// reference to its stepper until it is delivered (<c>ShimProxyCallback::StepComplete</c>, debug/di/shimcallback.cpp,
    /// v10.0.16), so the step armed in its place has another address. Called on the pump's worker thread.</summary>
    private bool IsCurrentStep(nint stepper)
    {
        lock (_stepGate) return stepper == _stepper;
    }

    private BreakpointStep BreakpointStepOfThis() => new(SymbolsFor, () => RuntimeNavigation.Modules(_pProcess), HasQueuedCallbacks, TellRefused, () => IsDebuggerLost);

    private bool HasQueuedCallbacks(nint thread) => _controller.HasQueuedCallbacks(thread, out int queued) >= 0 && queued != 0;

    private void TellRefused(string operation, int hr)
    {
        if (!TargetHasExited)
            _sink.OnAnomaly(new EngineAnomaly(
                DateTimeOffset.UtcNow, AnomalyKind.UnexpectedHResult, "pump-worker", operation,
                Observed: $"HRESULT 0x{hr:X8}",
                Expected: "S_OK",
                Context: new Dictionary<string, string> { ["hresult"] = $"0x{hr:X8}" }));
    }

    /// <summary>For the tests and probes, on every platform: step with .NET's step, as every platform but Windows arm64 does. Before the
    /// first step.</summary>
    internal void StepByRuntime()
    {
        lock (_stepGate) _stepBreakpoints = new NoStepBreakpoints();
    }

    /// <summary>For the tests and probes, on every platform: make this session's steps of breakpoints, as Windows arm64's are (ADR-024),
    /// with what <paramref name="around"/> puts around them. Before the first step.</summary>
    internal void StepByBreakpoints(Func<IStepBreakpoints, IStepBreakpoints> around)
    {
        lock (_stepGate) _stepBreakpoints = around(BreakpointStepOfThis());
    }

    private void SetStepBreakpointsAgain()
    {
        // The threads that do not run on now: each stands at a kept stop, or runs the evaluation its own stop asked for beside the others.
        List<int> standing = _pump.ThreadsKept.Select(RuntimeNavigation.ThreadId).ToList();
        if (_others.How == Others.StandAtStops) standing.Add(_evaluating);
        lock (_stepGate) if (!_stepsEnded) _stepBreakpoints.SetAgain(standing);
    }

    private void TellStepOfModule(nint pModule)
    {
        lock (_stepGate) if (!_stepsEnded) _stepBreakpoints.Loaded(pModule);
    }

    private void TakeStepBreakpointsAway()
    {
        lock (_stepGate) _stepBreakpoints.TakeAway();
    }

    private StopInfo? JudgeStop(CallbackEvent e, StopInfo stop)
    {
        // Told once for each of the user's breakpoints, not at every version the runtime compiles of the method; and never for a breakpoint of a step.
        if (e.Kind == CallbackKind.BreakpointWithoutPlace)
            lock (_listsGate)
            {
                if (FindBreakpointEntry(e.Breakpoint) is not { WithoutPlace: false } entry) return null;
                entry.WithoutPlace = true;
            }
        lock (_stepGate)
        {
            StopInfo? judged = _stepBreakpoints.Judge(e, stop);
            // The stepped thread's hit of one of the step's own breakpoints is the step's end: the thread stands there, or the stop says where it stands.
            if (e.Kind == CallbackKind.BreakpointHit && judged is { Reason: StopReason.Step } && AwayFromItsHit(e.Thread, e.Breakpoint, "a step's end", "pump-worker") is { } away)
                return judged with { Detail = away };
            // A step of .NET's that ends in code of the compiler's is not at its end: a step ends at a statement, which has a line. It goes
            // on from there as a step over, whose ranges are that code (StepRangesOf), to the next statement or into the caller. Without
            // this a step into a method that reads a parameter in a lambda ended before the method's opening brace, in a frame with no line.
            if (e.Kind == CallbackKind.StepComplete && judged is { Reason: StopReason.Step } && !_stepsEnded && StandsInCompilersCode(e.Thread))
            {
                ArmStep(e.Thread, ResumeKind.StepOver);
                return null;
            }
            return judged;
        }
    }

    private bool StandsInCompilersCode(nint pThread) =>
        Frames.Newest(pThread) is { IlOffset: >= 0, ModulePath.Length: > 0 } top && SymbolsFor(top.ModulePath)?.IsCompilersCode(top.Token, top.IlOffset) == true;

    // The thread of the last step armed; 0 before the first.
    private int _lastSteppedThread;

    /// <summary>What to say of a thread that does not stand at the breakpoint whose hit was told for it, and the anomaly is raised; null
    /// when it stands there, as it should (<see cref="HitThread"/>), or when the runtime does not say where the breakpoint is. With the
    /// target synchronized.</summary>
    private string? AwayFromItsHit(nint thread, nint breakpoint, string operation, string source)
    {
        (string modulePath, int token, int offset, _) = Breakpoints.PlaceOf(breakpoint, named: false);
        if (token == 0) return null;
        FrameInfo? newest = Frames.Newest(thread);
        if (newest is { } top && top.Token == token && top.ModulePath == modulePath) return null;

        List<FrameInfo> frames = Frames.WalkManagedFrames(thread);
        HitThreadStands stands = HitThread.WhereItStands(frames, modulePath, token, out int above);
        if (stands == HitThreadStands.AtTheBreakpoint) return null;
        string method = Breakpoints.PlaceOf(breakpoint, named: true).Method;
        int threadId = RuntimeNavigation.ThreadId(thread);
        _sink.OnAnomaly(new EngineAnomaly(
            DateTimeOffset.UtcNow, AnomalyKind.HitAwayFromItsBreakpoint, source, operation,
            Observed: $"thread {threadId}: {(frames.Count == 0 ? "no frame" : string.Join(" < ", frames.Take(32).Select(f => f.Method)))}{(frames.Count > 32 ? $" < ({frames.Count - 32} more)" : "")}",
            Expected: $"its newest frame runs {method}, the breakpoint's method",
            Context: new Dictionary<string, string>
            {
                ["thread"] = threadId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["stands"] = stands.ToString(),
                ["method"] = method,
                ["module"] = modulePath,
                ["token"] = $"0x{token:X8}",
                ["offset"] = offset.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["newestOffset"] = (newest?.IlOffset ?? -1).ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["framesAbove"] = above.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["lastSteppedThread"] = Volatile.Read(ref _lastSteppedThread).ToString(System.Globalization.CultureInfo.InvariantCulture),
            }));
        return HitThread.Says(stands, threadId, method, frames, above);
    }

    /// <summary>Cancel the last step if it has not completed: a breakpoint inside the call it steps over came first, or the
    /// target still runs. Until 2026-12-21 it stayed armed. A detach was then refused
    /// (<c>CORDBG_E_DETACH_FAILED_OUTSTANDING_STEPPERS</c>), which left an attached target halted for good and crashed the
    /// debugger at a target's end, and a later continue stopped where the old step ended (finding 137).</summary>
    private void CancelUnfinishedStep()
    {
        lock (_stepGate)
        {
            _stepBreakpoints.GiveUp();
            if (_stepper == 0 || IsDebuggerLost) return;
            int hr = Stepping.Cancel(_stepper);
            _stepper = 0;
            if (hr < 0 && !TargetHasExited)
                _sink.OnAnomaly(new EngineAnomaly(
                    DateTimeOffset.UtcNow, AnomalyKind.UnexpectedHResult, "mcp-request", "Stepping.Cancel (ICorDebugStepper::Deactivate)",
                    Observed: $"HRESULT 0x{hr:X8}",
                    Expected: "S_OK: the last step is cancelled, or had completed",
                    Context: new Dictionary<string, string> { ["hresult"] = $"0x{hr:X8}" }));
        }
    }

    /// <summary>The IL ranges a step over or into from the thread's active frame runs through: its statement and the
    /// method's hidden code (<see cref="SymbolReader.StepRanges"/>). Null when the frame has no PDB, no IL offset, or no
    /// sequence point at or before it, and the step is then one IL instruction. <paramref name="inUserCode"/> tells
    /// whether the frame's module is marked as the user's (<see cref="MarkUserCode"/>). Called on the pump's worker thread
    /// when it arms a step, with the process synchronized; it reads the symbol cache there, as
    /// <see cref="TryBindPending"/> does.</summary>
    private IlRange[]? StepRangesOf(nint pThread, out bool inUserCode)
    {
        inUserCode = false;
        List<Interop.FrameInfo> frames = Frames.WalkManagedFrames(pThread);
        if (frames.Count == 0 || frames[0] is not { IlOffset: >= 0, ModulePath.Length: > 0 } top) return null;
        SymbolReader? symbols = SymbolsFor(top.ModulePath);
        if (symbols is null) return null;
        inUserCode = !_optimizedModules.Contains(top.ModulePath);
        IReadOnlyList<(int Start, int End)> ranges = symbols.StepRanges(top.Token, top.IlOffset, Frames.NewestMethodIlSize(pThread));
        return ranges.Count == 0 ? null : ranges.Select(r => new IlRange((uint)r.Start, (uint)r.End)).ToArray();
    }

    /// <summary>The modules whose only .pdb found is another build's, by module path, with that file's path. Such a file is
    /// not used: a line breakpoint in the module does not bind, and its frames have no lines (finding 151).</summary>
    public IReadOnlyDictionary<string, string> SymbolsOfAnotherBuild => _symbolsOfAnotherBuild;

    /// <summary>Cached <see cref="SymbolReader"/> for a module (opened once; null if no PDB of its build).</summary>
    private SymbolReader? SymbolsFor(string modulePath)
    {
        if (!_symbols.TryGetValue(modulePath, out SymbolReader? reader))
        {
            reader = SymbolReader.TryOpen(modulePath, out string? ofAnotherBuild);
            // A single-file app's module loads from the bundle: its path is a bare name, with no PE on disk. The PE is read from
            // the target's memory, with the PDB in it (DebugType=embedded) or as <name>.pdb next to the apphost (portable).
            if (reader is null && !File.Exists(modulePath))
            {
                nint pModule = RuntimeNavigation.FindModule(_pProcess, modulePath);
                if (pModule != 0)
                {
                    string? sidecar = _imageBaseDir is null ? null : Path.Combine(_imageBaseDir, Path.GetFileNameWithoutExtension(modulePath) + ".pdb");
                    try { reader = SymbolReader.TryOpenFromImage(ModuleImage.Read(_pProcess, pModule), sidecar, out ofAnotherBuild); }
                    finally { RuntimeNavigation.Release(pModule); }
                }
            }
            if (ofAnotherBuild is not null) _symbolsOfAnotherBuild[modulePath] = ofAnotherBuild;
            _symbols[modulePath] = reader;
        }
        return reader;
    }

    /// <summary>How many of a dictionary's entries are looked through for a key.</summary>
    public const int MaxEntriesSearched = CollectionInspector.MaxSearched;

    /// <summary>Fill in the <c>[DebuggerDisplay]</c> of the value that <see cref="ReadAt"/> finds, and run the program's code for it where that
    /// takes a call (finding 163): on the stop's thread, within <paramref name="limit"/> in all. The members it names are called when they
    /// are a chain of properties and methods without arguments. Null as text: <paramref name="why"/> says why.</summary>
    /// <remarks><paramref name="thread"/> and <paramref name="frame"/> choose as in <see cref="GetArguments"/>.</remarks>
    public EvalStatus TryEvalDisplay(string name, IReadOnlyList<string> path, TimeSpan limit, out string? text, out string? why, int? thread = null, int frame = 0)
    {
        RefuseUnlessStopped(nameof(TryEvalDisplay));
        text = why = null;
        DateTimeOffset until = DateTimeOffset.UtcNow + limit;
        List<DisplayInspector.Piece>? pieces = null;
        int from = 0;
        var filled = new System.Text.StringBuilder();
        for (int i = 0; pieces is null || i < pieces.Count; i++)
        {
            // Read anew for each: the pointer to a variable does not outlive a call.
            nint at = Variables.Unwrapped(OwnedValueAt(name, path, thread, frame), ofNullable: true);
            if (at == 0) { why = "it is not there"; return EvalStatus.SetupFailed; }
            try
            {
                if (pieces is null)
                {
                    if (DisplayInspector.TemplateOf(at) is not { } own) { why = "its type has no [DebuggerDisplay]"; return EvalStatus.SetupFailed; }
                    (pieces, from) = (DisplayInspector.Pieces(own.Template), own.Depth);
                    if (pieces.Count == 0) break;
                }
                if (!pieces[i].IsExpression) { filled.Append(pieces[i].Text); continue; }
                string[] members = pieces[i].Text.Split('.');
                for (int m = members[0] == "this" && members.Length > 1 ? 1 : 0; m < members.Length; m++)
                {
                    bool call = members[m].EndsWith("()", StringComparison.Ordinal);
                    string member = call ? members[m][..^2] : members[m];
                    if (!Microsoft.CodeAnalysis.CSharp.SyntaxFacts.IsValidIdentifier(member))
                    {
                        why = $"{{{pieces[i].Text}}} is more than properties and methods without arguments, which is all DrHook evaluates in a display";
                        return EvalStatus.SetupFailed;
                    }
                    nint next = call ? 0 : DisplayInspector.ReadMember(at, member, m == 0 ? from : 0);
                    if (next == 0)
                    {
                        if (MemberResolver.Find(at, call ? member : "get_" + member, m == 0 ? from : 0) is not { } method)
                        {
                            why = $"{{{pieces[i].Text}}}: there is no {members[m]} here that takes no arguments";
                            return EvalStatus.SetupFailed;
                        }
                        TimeSpan left = until - DateTimeOffset.UtcNow;
                        EvalStatus status = left <= TimeSpan.Zero ? EvalStatus.SetupFailed : CallMethod(method, at, $"{name}'s display {{{pieces[i].Text}}}", left, out next);
                        if (status != EvalStatus.Completed)
                        {
                            why = left <= TimeSpan.Zero ? $"its {limit.TotalSeconds:0.#} s were used up before {{{pieces[i].Text}}}"
                                : status == EvalStatus.ThrewException ? $"{{{pieces[i].Text}}} threw {(next == 0 ? "an exception" : Variables.ReadValue(next).TypeName)}"
                                : status == EvalStatus.SetupFailed ? "the stop names no thread to run it on" : _evalEnd;
                            if (next != 0) RuntimeNavigation.Release(next);
                            return status;
                        }
                    }
                    RuntimeNavigation.Release(at);
                    at = m == members.Length - 1 ? next : Variables.Unwrapped(next, ofNullable: false);
                }
                filled.Append(at == 0 ? "" : DisplayInspector.Write(Variables.ReadValue(at), pieces[i].WithoutQuotes));
            }
            finally { if (at != 0) RuntimeNavigation.Release(at); }
        }
        text = filled.ToString();
        return EvalStatus.Completed;
    }

    /// <summary>The fully-qualified type name of the exception in flight at the current stop (e.g.
    /// "System.InvalidOperationException"), or null if none. Meaningful at a
    /// <see cref="StopReason.Exception"/> stop; reads <c>ICorDebugThread.GetCurrentException</c> on
    /// the stop thread. Valid only while stopped.</summary>
    public string? GetCurrentExceptionTypeName()
    {
        RefuseUnlessStopped(nameof(GetCurrentExceptionTypeName));
        return ExceptionInspector.CurrentExceptionTypeName(_pump.StopThread);
    }

    /// <summary>Capture one self-contained <see cref="DebugStateSnapshot"/> — the unified "snapshot" face of
    /// the ADR-012 surface-agnostic debug-state model. Promotes this session's piecemeal queryable state
    /// (lifecycle, position, breakpoints, exception filters) plus the host-composed stream tails into ONE
    /// value a view can render with no prior context (the 2026-06-25 ownership directive: a human-launched
    /// view joins an already-running session and renders from the snapshot alone, then stays current on the
    /// delta stream, <see cref="DebugStateDelta"/>).
    ///
    /// <para><paramref name="currentStop"/> is supplied by the session DRIVER — the loop that drives
    /// <see cref="WaitForStop"/> is the authority on whether the debuggee is frozen (this session does not
    /// track it; WaitForStop returns the stop and forgets it, so threading state through CaptureState keeps
    /// the hot stepping path untouched). <c>null</c> ⇒ running (no position);
    /// <see cref="StopReason.ProcessExited"/>, or a target that has ended (<see cref="End"/>), ⇒ exited; otherwise stopped, and the position — call stack,
    /// locals, arguments (depth 0; deeper levels stay on-demand via <see cref="Expand"/>), and exception type at an <see cref="StopReason.Exception"/> stop — is
    /// walked from the synchronized frame.</para>
    ///
    /// <para>The three stream tails are the host's bounded buffers read NON-destructively (their
    /// <c>Peek()</c>), so a snapshot never consumes records the drain tools still own. Reads are
    /// fault-contained (ADR-014): a frame's shape cannot crash the engine.</para></summary>
    public DebugStateSnapshot CaptureState(
        StopInfo? currentStop,
        ConsoleDrainResult console,
        DrainResult logs,
        AnomalyDrainResult anomalies)
    {
        ArgumentNullException.ThrowIfNull(console);
        ArgumentNullException.ThrowIfNull(logs);
        ArgumentNullException.ThrowIfNull(anomalies);

        // A lost debugger is reported as lost whatever stop the driver holds: no frame may be walked (only
        // ICorDebugProcess::GetID may be called after DebuggerError).
        bool lost = IsDebuggerLost;
        bool exited = !lost && (currentStop?.Reason == StopReason.ProcessExited || End is not null);
        bool stopped = !lost && currentStop is not null && !exited;
        ExecutionState execution = lost ? ExecutionState.DebuggerLost
                                 : exited ? ExecutionState.Exited
                                 : stopped ? ExecutionState.Stopped
                                 : ExecutionState.Running;

        var session = new SessionInfo(
            ProcessId,
            OwnsTarget,
            ProcessRuntimeMajor,
            IsDetached: Volatile.Read(ref _detached) != 0,
            IsDisposed: Volatile.Read(ref _disposed) != 0,
            execution,
            // No wait: the driver that reports the exit has already waited for the record (TargetExitWithin).
            Exit: exited ? TargetExitWithin(TimeSpan.Zero) : null);

        ExecutionPosition position = stopped
            ? new ExecutionPosition(
                currentStop,
                currentStop!.Reason == StopReason.Exception ? GetCurrentExceptionTypeName() : null,
                GetStackFrameLocations(),
                GetLocals(),
                GetArguments())
            : ExecutionPosition.None;

        IReadOnlyList<BreakpointInfo> bps = ListBreakpoints();
        BreakpointStatus[] breakpoints = new BreakpointStatus[bps.Count];
        for (int i = 0; i < bps.Count; i++)
            breakpoints[i] = new BreakpointStatus(bps[i], GetBreakpointHits(bps[i].Id));

        IReadOnlyList<ExceptionFilterInfo> filters = ListExceptionFilters();
        ExceptionFilterStatus[] exceptionFilters = new ExceptionFilterStatus[filters.Count];
        for (int i = 0; i < filters.Count; i++)
            exceptionFilters[i] = new ExceptionFilterStatus(filters[i], GetExceptionFilterHits(filters[i].Id));

        return new DebugStateSnapshot(
            DateTimeOffset.UtcNow, session, position, breakpoints, exceptionFilters, console, logs, anomalies);
    }

    /// <summary>Evaluate a static, parameterless method in the debuggee at the current stop and
    /// return its value. Creates an eval on the stopped thread, calls the function, and runs it as every eval runs
    /// (ADR-020): code that does not return within <paramref name="timeout"/> is aborted, or held. Valid only while
    /// stopped. Substrate-validated by probe 19 (finding 27).</summary>
    public EvalStatus TryEvalStaticCall(string moduleNameSubstring, string typeName, string methodName,
                                        TimeSpan timeout, out ArgumentValue result)
    {
        RefuseUnlessStopped(nameof(TryEvalStaticCall));
        result = default;
        nint pModule = RuntimeNavigation.FindModule(_pProcess, moduleNameSubstring);
        if (pModule == 0) return EvalStatus.SetupFailed;
        try
        {
            uint token = MetadataResolver.ResolveMethodToken(pModule, typeName, methodName);
            if (token == 0) return EvalStatus.SetupFailed;

            nint function = Eval.GetFunction(pModule, token);
            if (function == 0) return EvalStatus.SetupFailed;
            try
            {
                nint eval = Eval.CreateEval(_pump.StopThread);
                if (eval == 0) return EvalStatus.SetupFailed;
                try
                {
                    string expression = $"{typeName}.{methodName}()";
                    int hr = Eval.CallStaticNoArgs(eval, function);
                    if (hr < 0) return Refused(expression, hr);
                    EvalStatus status = RunEval(eval, expression, timeout);
                    if (status != EvalStatus.Completed) return status;

                    result = Eval.GetResultValue(eval);
                    return EvalStatus.Completed;
                }
                finally { RuntimeNavigation.Release(eval); }
            }
            finally { RuntimeNavigation.Release(function); }
        }
        finally { RuntimeNavigation.Release(pModule); }
    }

    /// <summary>Evaluate a static, single-<c>int</c>-argument method in the debuggee at the current
    /// stop. The argument is built as an eval value (<c>CreateValue</c> + <c>SetValue</c>). It runs as every eval does
    /// (ADR-020). Valid only while stopped. Substrate-validated by probe 20 (finding 28).</summary>
    public EvalStatus TryEvalStaticCallInt(string moduleNameSubstring, string typeName, string methodName,
                                           int argument, TimeSpan timeout, out ArgumentValue result)
    {
        RefuseUnlessStopped(nameof(TryEvalStaticCallInt));
        result = default;
        nint pModule = RuntimeNavigation.FindModule(_pProcess, moduleNameSubstring);
        if (pModule == 0) return EvalStatus.SetupFailed;
        try
        {
            uint token = MetadataResolver.ResolveMethodToken(pModule, typeName, methodName);
            if (token == 0) return EvalStatus.SetupFailed;

            nint function = Eval.GetFunction(pModule, token);
            if (function == 0) return EvalStatus.SetupFailed;
            try
            {
                nint eval = Eval.CreateEval(_pump.StopThread);
                if (eval == 0) return EvalStatus.SetupFailed;

                nint arg = 0;
                try
                {
                    arg = Eval.CreateInt32(eval, argument);
                    if (arg == 0) return EvalStatus.SetupFailed;
                    string expression = $"{typeName}.{methodName}({argument})";
                    int hr = Eval.CallWithOneArg(eval, function, arg);
                    if (hr < 0) return Refused(expression, hr);
                    EvalStatus status = RunEval(eval, expression, timeout);
                    if (status != EvalStatus.Completed) return status;

                    result = Eval.GetResultValue(eval);
                    return EvalStatus.Completed;
                }
                finally
                {
                    if (arg != 0) RuntimeNavigation.Release(arg);
                    RuntimeNavigation.Release(eval);
                }
            }
            finally { RuntimeNavigation.Release(function); }
        }
        finally { RuntimeNavigation.Release(pModule); }
    }

    /// <summary>Call an instance method/property <paramref name="declaringTypeName"/>.<paramref name="methodName"/>
    /// (resolved in the module matching <paramref name="declaringModuleSubstring"/>) on the local
    /// named <paramref name="thisLocalName"/> as <c>this</c>. E.g. <c>s.Length</c> =
    /// String.get_Length on the local <c>s</c>. Valid only while stopped. Substrate-validated by
    /// probe 21 (finding 29).</summary>
    public EvalStatus TryEvalInstanceCall(string thisLocalName, string declaringModuleSubstring,
                                          string declaringTypeName, string methodName,
                                          TimeSpan timeout, out ArgumentValue result)
    {
        RefuseUnlessStopped(nameof(TryEvalInstanceCall));
        result = default;

        // 1. Resolve the receiver (`this`) by name to its value — a named local or an argument.
        nint thisValue = OwnedValueOf(_pump.StopThread, thisLocalName);
        if (thisValue == 0) return EvalStatus.SetupFailed;
        try
        {
            // 2. Resolve the method on its declaring module (may differ from the frame's module).
            nint declModule = RuntimeNavigation.FindModule(_pProcess, declaringModuleSubstring);
            if (declModule == 0) return EvalStatus.SetupFailed;
            try
            {
                uint token = MetadataResolver.ResolveMethodToken(declModule, declaringTypeName, methodName);
                if (token == 0) return EvalStatus.SetupFailed;
                nint function = Eval.GetFunction(declModule, token);
                if (function == 0) return EvalStatus.SetupFailed;
                try
                {
                    nint eval = Eval.CreateEval(_pump.StopThread);
                    if (eval == 0) return EvalStatus.SetupFailed;
                    try
                    {
                        string expression = $"{thisLocalName}.{methodName}()";
                        int hr = Eval.CallWithOneArg(eval, function, thisValue); // args[0] = this
                        if (hr < 0) return Refused(expression, hr);
                        EvalStatus status = RunEval(eval, expression, timeout);
                        if (status != EvalStatus.Completed) return status;

                        result = Eval.GetResultValue(eval);
                        return EvalStatus.Completed;
                    }
                    finally { RuntimeNavigation.Release(eval); }
                }
                finally { RuntimeNavigation.Release(function); }
            }
            finally { RuntimeNavigation.Release(declModule); }
        }
        finally { RuntimeNavigation.Release(thisValue); }
    }

    /// <summary>FOUNDATION mechanic for cooperation-free in-process capture (ADR-012 Q8 (a)): call a STATIC
    /// factory that returns an object, then call a parameterless INSTANCE method on THAT result — chaining the
    /// first call's raw <c>ICorDebugValue</c> as the second call's <c>this</c>, rather than requiring a named
    /// local (<see cref="TryEvalInstanceCall"/>). This is the missing piece for driving a target's OWN framework
    /// APIs with no debuggee cooperation (e.g. <c>Application.Current</c> → a method on the result). Instance
    /// dispatch (probe 21) and runtime-type getter resolution (probe 24) are reused; only result-chaining is new.
    /// The first eval is held alive until the second completes (its result value must stay valid as the receiver).
    /// Valid only while stopped.</summary>
    public EvalStatus TryEvalStaticThenInstance(string moduleSubstring, string typeName,
                                                string staticFactory, string instanceMethod,
                                                TimeSpan timeout, out ArgumentValue result)
    {
        RefuseUnlessStopped(nameof(TryEvalStaticThenInstance));
        result = default;
        nint pModule = RuntimeNavigation.FindModule(_pProcess, moduleSubstring);
        if (pModule == 0) return EvalStatus.SetupFailed;
        try
        {
            uint factoryToken = MetadataResolver.ResolveMethodToken(pModule, typeName, staticFactory);
            uint methodToken = MetadataResolver.ResolveMethodToken(pModule, typeName, instanceMethod);
            if (factoryToken == 0 || methodToken == 0) return EvalStatus.SetupFailed;

            nint factoryFn = Eval.GetFunction(pModule, factoryToken);
            if (factoryFn == 0) return EvalStatus.SetupFailed;
            try
            {
                // Step 1 — the static factory. Keep eval1 ALIVE through step 2: the receiver below is its result.
                nint eval1 = Eval.CreateEval(_pump.StopThread);
                if (eval1 == 0) return EvalStatus.SetupFailed;
                try
                {
                    string made = $"{typeName}.{staticFactory}()";
                    int madeHr = Eval.CallStaticNoArgs(eval1, factoryFn);
                    if (madeHr < 0) return Refused(made, madeHr);
                    EvalStatus madeStatus = RunEval(eval1, made, timeout);
                    if (madeStatus != EvalStatus.Completed) return madeStatus;

                    nint instance = Eval.GetResultRaw(eval1);
                    if (instance == 0) return EvalStatus.SetupFailed;
                    try
                    {
                        // Step 2 — the instance method, with the step-1 result as `this` (args[0]).
                        nint methodFn = Eval.GetFunction(pModule, methodToken);
                        if (methodFn == 0) return EvalStatus.SetupFailed;
                        try
                        {
                            nint eval2 = Eval.CreateEval(_pump.StopThread);
                            if (eval2 == 0) return EvalStatus.SetupFailed;
                            try
                            {
                                string ran = $"{made}.{instanceMethod}()";
                                int ranHr = Eval.CallWithOneArg(eval2, methodFn, instance);
                                if (ranHr < 0) return Refused(ran, ranHr);
                                EvalStatus ranStatus = RunEval(eval2, ran, timeout);
                                if (ranStatus != EvalStatus.Completed) return ranStatus;

                                result = Eval.GetResultValue(eval2);
                                return EvalStatus.Completed;
                            }
                            finally { RuntimeNavigation.Release(eval2); }
                        }
                        finally { RuntimeNavigation.Release(methodFn); }
                    }
                    finally { RuntimeNavigation.Release(instance); }
                }
                finally { RuntimeNavigation.Release(eval1); }
            }
            finally { RuntimeNavigation.Release(factoryFn); }
        }
        finally { RuntimeNavigation.Release(pModule); }
    }

    /// <summary>Cooperation-free GETTER CHAIN (ADR-012 Q8 (a), mechanic 2): start at a STATIC property getter
    /// (<paramref name="staticGetter"/>, e.g. <c>get_Current</c> on <paramref name="typeName"/>) and walk a
    /// sequence of INSTANCE property getters (<paramref name="memberChain"/>), each resolved against the prior
    /// result's RUNTIME type (reusing <c>MemberResolver.ResolveGetter</c>, probe 24) and called with that result
    /// as <c>this</c> (result-chaining, the foundation mechanic). This drives e.g.
    /// <c>Application.Current → .ApplicationLifetime → .MainWindow</c> with no debuggee cooperation. Each hop
    /// keeps the prior eval alive while its result is the next call's argument, then releases it — so only one
    /// eval + value is live at a time. Returns the final getter's value. Valid only while stopped.</summary>
    public EvalStatus TryEvalStaticGetterChain(string moduleSubstring, string typeName, string staticGetter,
                                               string[] memberChain, TimeSpan timeout, out ArgumentValue result)
    {
        RefuseUnlessStopped(nameof(TryEvalStaticGetterChain));
        result = default;
        nint pModule = RuntimeNavigation.FindModule(_pProcess, moduleSubstring);
        if (pModule == 0) return EvalStatus.SetupFailed;

        nint staticFn = 0, curEval = 0, curValue = 0;
        try
        {
            uint token = MetadataResolver.ResolveMethodToken(pModule, typeName, staticGetter);
            if (token == 0) return EvalStatus.SetupFailed;
            staticFn = Eval.GetFunction(pModule, token);
            if (staticFn == 0) return EvalStatus.SetupFailed;

            // Root — the static getter (a static, no-arg method). Keep its eval + result as the chain head.
            curEval = Eval.CreateEval(_pump.StopThread);
            if (curEval == 0) return EvalStatus.SetupFailed;
            string expression = $"{typeName}.{staticGetter}";
            int rootHr = Eval.CallStaticNoArgs(curEval, staticFn);
            if (rootHr < 0) return Refused(expression, rootHr);
            EvalStatus rootStatus = RunEval(curEval, expression, timeout);
            if (rootStatus != EvalStatus.Completed) return rootStatus;
            curValue = Eval.GetResultRaw(curEval);
            if (curValue == 0) return EvalStatus.SetupFailed;

            foreach (string member in memberChain)
            {
                // Resolve get_<member> on the CURRENT result's runtime type, call it with that result as `this`.
                nint getter = MemberResolver.ResolveGetter(curValue, member);
                if (getter == 0) return EvalStatus.SetupFailed;
                nint hopEval = 0;
                try
                {
                    hopEval = Eval.CreateEval(_pump.StopThread);
                    if (hopEval == 0) return EvalStatus.SetupFailed;
                    expression = $"{expression}.{member}";
                    int hopHr = Eval.CallWithOneArg(hopEval, getter, curValue); // args[0] = this
                    if (hopHr < 0) return Refused(expression, hopHr);
                    EvalStatus hopStatus = RunEval(hopEval, expression, timeout);
                    if (hopStatus != EvalStatus.Completed) return hopStatus;
                    nint nextValue = Eval.GetResultRaw(hopEval);
                    if (nextValue == 0) return EvalStatus.SetupFailed;

                    // The prior hop is fully consumed (its value was the arg just used); swap the new one in.
                    RuntimeNavigation.Release(curValue);
                    RuntimeNavigation.Release(curEval);
                    curEval = hopEval; hopEval = 0; // ownership moves to cur; do not release in finally
                    curValue = nextValue;
                }
                finally
                {
                    RuntimeNavigation.Release(getter);
                    if (hopEval != 0) RuntimeNavigation.Release(hopEval); // only reached on an early-return failure
                }
            }

            result = Variables.ReadValue(curValue);
            return EvalStatus.Completed;
        }
        finally
        {
            if (curValue != 0) RuntimeNavigation.Release(curValue);
            if (curEval != 0) RuntimeNavigation.Release(curEval);
            if (staticFn != 0) RuntimeNavigation.Release(staticFn);
            RuntimeNavigation.Release(pModule);
        }
    }

    /// <summary>Mechanic 3 (ADR-012 Q8 (a)): an N-ARG instance call. Like <see cref="TryEvalStaticThenInstance"/>,
    /// but the instance method takes ONE argument (an <c>int</c>) — proving the <c>this + 1</c> call shape that
    /// <c>Render(window)</c> / <c>Save(path)</c> need: <see cref="Eval.CallFunction"/> with a two-entry
    /// <c>ICorDebugValue</c> array (<c>args[0]</c> = the chained receiver, <c>args[1]</c> = the argument, created
    /// on the call eval via <see cref="Eval.CreateInt32"/>). Valid only while stopped. (Probe-phase scaffolding —
    /// the capture orchestration will subsume these per-mechanic methods.)</summary>
    public EvalStatus TryEvalStaticThenInstanceInt(string moduleSubstring, string typeName, string staticFactory,
                                                   string instanceMethod, int arg, TimeSpan timeout, out ArgumentValue result)
    {
        RefuseUnlessStopped(nameof(TryEvalStaticThenInstanceInt));
        result = default;
        nint pModule = RuntimeNavigation.FindModule(_pProcess, moduleSubstring);
        if (pModule == 0) return EvalStatus.SetupFailed;
        try
        {
            uint factoryToken = MetadataResolver.ResolveMethodToken(pModule, typeName, staticFactory);
            uint methodToken = MetadataResolver.ResolveMethodToken(pModule, typeName, instanceMethod);
            if (factoryToken == 0 || methodToken == 0) return EvalStatus.SetupFailed;

            nint factoryFn = Eval.GetFunction(pModule, factoryToken);
            if (factoryFn == 0) return EvalStatus.SetupFailed;
            try
            {
                // Step 1 — the static factory (kept alive through step 2; its result is the receiver).
                nint eval1 = Eval.CreateEval(_pump.StopThread);
                if (eval1 == 0) return EvalStatus.SetupFailed;
                try
                {
                    string made = $"{typeName}.{staticFactory}()";
                    int madeHr = Eval.CallStaticNoArgs(eval1, factoryFn);
                    if (madeHr < 0) return Refused(made, madeHr);
                    EvalStatus madeStatus = RunEval(eval1, made, timeout);
                    if (madeStatus != EvalStatus.Completed) return madeStatus;

                    nint instance = Eval.GetResultRaw(eval1);
                    if (instance == 0) return EvalStatus.SetupFailed;
                    try
                    {
                        nint methodFn = Eval.GetFunction(pModule, methodToken);
                        if (methodFn == 0) return EvalStatus.SetupFailed;
                        try
                        {
                            // Step 2 — instanceMethod(arg) with `this` + the int argument (a two-entry call).
                            nint eval2 = Eval.CreateEval(_pump.StopThread);
                            if (eval2 == 0) return EvalStatus.SetupFailed;
                            try
                            {
                                nint argValue = Eval.CreateInt32(eval2, arg);
                                if (argValue == 0) return EvalStatus.SetupFailed;
                                try
                                {
                                    Span<nint> args = stackalloc nint[2];
                                    args[0] = instance; // this
                                    args[1] = argValue; // the int parameter
                                    string ran = $"{made}.{instanceMethod}({arg})";
                                    int ranHr = Eval.CallFunction(eval2, methodFn, args);
                                    if (ranHr < 0) return Refused(ran, ranHr);
                                    EvalStatus ranStatus = RunEval(eval2, ran, timeout);
                                    if (ranStatus != EvalStatus.Completed) return ranStatus;

                                    result = Eval.GetResultValue(eval2);
                                    return EvalStatus.Completed;
                                }
                                finally { RuntimeNavigation.Release(argValue); }
                            }
                            finally { RuntimeNavigation.Release(eval2); }
                        }
                        finally { RuntimeNavigation.Release(methodFn); }
                    }
                    finally { RuntimeNavigation.Release(instance); }
                }
                finally { RuntimeNavigation.Release(eval1); }
            }
            finally { RuntimeNavigation.Release(factoryFn); }
        }
        finally { RuntimeNavigation.Release(pModule); }
    }

    /// <summary>Mechanic 4 (ADR-012 Q8 (a)): CONSTRUCTION. Build <c>new <paramref name="typeName"/>(<paramref name="ctorArg"/>)</c>
    /// via <see cref="Eval.NewObject"/> (the type's <c>.ctor</c> with one int parameter), then read
    /// <paramref name="getterMember"/> off the constructed object to confirm it — the <c>new RenderTargetBitmap(size)</c>
    /// shape (construct, then operate on the result). The construction eval is held alive while its object is the
    /// getter's receiver. Valid only while stopped. (Probe scaffolding; the orchestration subsumes it.)</summary>
    public EvalStatus TryEvalNewObjectThenGetter(string moduleSubstring, string typeName, int ctorArg,
                                                 string getterMember, TimeSpan timeout, out ArgumentValue result)
    {
        RefuseUnlessStopped(nameof(TryEvalNewObjectThenGetter));
        result = default;
        nint pModule = RuntimeNavigation.FindModule(_pProcess, moduleSubstring);
        if (pModule == 0) return EvalStatus.SetupFailed;
        try
        {
            uint ctorToken = MetadataResolver.ResolveMethodToken(pModule, typeName, ".ctor");
            if (ctorToken == 0) return EvalStatus.SetupFailed;
            nint ctorFn = Eval.GetFunction(pModule, ctorToken);
            if (ctorFn == 0) return EvalStatus.SetupFailed;
            try
            {
                // Step 1 — new typeName(ctorArg). Keep eval1 alive: the constructed object is the receiver below.
                nint eval1 = Eval.CreateEval(_pump.StopThread);
                if (eval1 == 0) return EvalStatus.SetupFailed;
                try
                {
                    nint argValue = Eval.CreateInt32(eval1, ctorArg);
                    if (argValue == 0) return EvalStatus.SetupFailed;
                    try
                    {
                        Span<nint> ctorArgs = stackalloc nint[1];
                        ctorArgs[0] = argValue; // the ctor parameter (NewObject allocates `this`)
                        string built = $"new {typeName}({ctorArg})";
                        int builtHr = Eval.NewObject(eval1, ctorFn, ctorArgs);
                        if (builtHr < 0) return Refused(built, builtHr);
                        EvalStatus builtStatus = RunEval(eval1, built, timeout);
                        if (builtStatus != EvalStatus.Completed) return builtStatus;

                        nint obj = Eval.GetResultRaw(eval1);
                        if (obj == 0) return EvalStatus.SetupFailed;
                        try
                        {
                            // Step 2 — read getterMember off the new object (confirms the construction took).
                            nint getterFn = MemberResolver.ResolveGetter(obj, getterMember);
                            if (getterFn == 0) return EvalStatus.SetupFailed;
                            try
                            {
                                nint eval2 = Eval.CreateEval(_pump.StopThread);
                                if (eval2 == 0) return EvalStatus.SetupFailed;
                                try
                                {
                                    string read = $"({built}).{getterMember}";
                                    int readHr = Eval.CallWithOneArg(eval2, getterFn, obj);
                                    if (readHr < 0) return Refused(read, readHr);
                                    EvalStatus readStatus = RunEval(eval2, read, timeout);
                                    if (readStatus != EvalStatus.Completed) return readStatus;

                                    result = Eval.GetResultValue(eval2);
                                    return EvalStatus.Completed;
                                }
                                finally { RuntimeNavigation.Release(eval2); }
                            }
                            finally { RuntimeNavigation.Release(getterFn); }
                        }
                        finally { RuntimeNavigation.Release(obj); }
                    }
                    finally { RuntimeNavigation.Release(argValue); }
                }
                finally { RuntimeNavigation.Release(eval1); }
            }
            finally { RuntimeNavigation.Release(ctorFn); }
        }
        finally { RuntimeNavigation.Release(pModule); }
    }

    /// <summary>Mechanic 5 (ADR-012 Q8 (a)): NewString. Create a managed string (<paramref name="text"/>) in the
    /// debuggee via <see cref="Eval.NewString"/>, then pass it to a static method <paramref name="staticMethod"/>
    /// (one string parameter) to confirm it — the <c>Save(path)</c> argument shape (a created string passed to a
    /// call). The string eval is held alive while its value is the call argument. Valid only while stopped.
    /// (Probe scaffolding; the orchestration subsumes it.)</summary>
    public EvalStatus TryEvalNewStringThenStaticCall(string moduleSubstring, string typeName, string staticMethod,
                                                     string text, TimeSpan timeout, out ArgumentValue result)
    {
        RefuseUnlessStopped(nameof(TryEvalNewStringThenStaticCall));
        result = default;
        nint pModule = RuntimeNavigation.FindModule(_pProcess, moduleSubstring);
        if (pModule == 0) return EvalStatus.SetupFailed;
        try
        {
            uint token = MetadataResolver.ResolveMethodToken(pModule, typeName, staticMethod);
            if (token == 0) return EvalStatus.SetupFailed;
            nint methodFn = Eval.GetFunction(pModule, token);
            if (methodFn == 0) return EvalStatus.SetupFailed;
            try
            {
                // Step 1 — create the string. Keep eval1 alive: its value is the call argument below.
                nint eval1 = Eval.CreateEval(_pump.StopThread);
                if (eval1 == 0) return EvalStatus.SetupFailed;
                try
                {
                    string made = $"\"{text}\"";
                    int madeHr = Eval.NewString(eval1, text);
                    if (madeHr < 0) return Refused(made, madeHr);
                    EvalStatus madeStatus = RunEval(eval1, made, timeout);
                    if (madeStatus != EvalStatus.Completed) return madeStatus;

                    nint strValue = Eval.GetResultRaw(eval1);
                    if (strValue == 0) return EvalStatus.SetupFailed;
                    try
                    {
                        // Step 2 — staticMethod(string).
                        nint eval2 = Eval.CreateEval(_pump.StopThread);
                        if (eval2 == 0) return EvalStatus.SetupFailed;
                        try
                        {
                            Span<nint> args = stackalloc nint[1];
                            args[0] = strValue;
                            string ran = $"{typeName}.{staticMethod}({made})";
                            int ranHr = Eval.CallFunction(eval2, methodFn, args);
                            if (ranHr < 0) return Refused(ran, ranHr);
                            EvalStatus ranStatus = RunEval(eval2, ran, timeout);
                            if (ranStatus != EvalStatus.Completed) return ranStatus;

                            result = Eval.GetResultValue(eval2);
                            return EvalStatus.Completed;
                        }
                        finally { RuntimeNavigation.Release(eval2); }
                    }
                    finally { RuntimeNavigation.Release(strValue); }
                }
                finally { RuntimeNavigation.Release(eval1); }
            }
            finally { RuntimeNavigation.Release(methodFn); }
        }
        finally { RuntimeNavigation.Release(pModule); }
    }

    /// <summary>Mechanic 6 (ADR-012 Q8 (a)): construct a VALUE TYPE (struct) and pass it BY VALUE to a method —
    /// the <c>new RenderTargetBitmap(PixelSize)</c> shape. <see cref="Eval.NewObject"/> allocates AND runs the
    /// struct's <c>.ctor</c> in one step — the cleanest value-type construction (a CreateValueForType value
    /// exposes only ICorDebugValue2: it can neither be set field-by-field/byte-wise nor serve as a ctor's byref
    /// <c>this</c>). The constructed struct is then passed by value to the static <paramref name="consumerMethod"/>.
    /// Two evals; the first is held alive while its result is the consumer's argument. Valid only while stopped.
    /// (Probe scaffolding; the orchestration subsumes it.)</summary>
    public EvalStatus TryEvalConstructValueTypeViaCtorAndPass(string moduleSubstring, string structTypeName,
                                                              int[] ctorArgs, string consumerType,
                                                              string consumerMethod, TimeSpan timeout, out ArgumentValue result)
    {
        RefuseUnlessStopped(nameof(TryEvalConstructValueTypeViaCtorAndPass));
        result = default;
        nint pModule = RuntimeNavigation.FindModule(_pProcess, moduleSubstring);
        if (pModule == 0) return EvalStatus.SetupFailed;
        try
        {
            uint ctorToken = MetadataResolver.ResolveMethodToken(pModule, structTypeName, ".ctor");
            uint consumerToken = MetadataResolver.ResolveMethodToken(pModule, consumerType, consumerMethod);
            if (ctorToken == 0 || consumerToken == 0) return EvalStatus.SetupFailed;

            nint ctorFn = Eval.GetFunction(pModule, ctorToken);
            if (ctorFn == 0) return EvalStatus.SetupFailed;
            try
            {
                nint consumerFn = Eval.GetFunction(pModule, consumerToken);
                if (consumerFn == 0) return EvalStatus.SetupFailed;
                try
                {
                    // eval1 — NewObject allocates + constructs the value type from its .ctor + the int args.
                    nint eval1 = Eval.CreateEval(_pump.StopThread);
                    if (eval1 == 0) return EvalStatus.SetupFailed;
                    try
                    {
                        Span<nint> newArgs = stackalloc nint[ctorArgs.Length];
                        int created = 0;
                        try
                        {
                            for (; created < ctorArgs.Length; created++)
                            {
                                nint a = Eval.CreateInt32(eval1, ctorArgs[created]);
                                if (a == 0) return EvalStatus.SetupFailed;
                                newArgs[created] = a;
                            }
                            string built = $"new {structTypeName}({string.Join(", ", ctorArgs)})";
                            int builtHr = Eval.NewObject(eval1, ctorFn, newArgs);
                            if (builtHr < 0) return Refused(built, builtHr);
                            EvalStatus builtStatus = RunEval(eval1, built, timeout);
                            if (builtStatus != EvalStatus.Completed) return builtStatus;
                        }
                        finally { for (int i = 0; i < created; i++) RuntimeNavigation.Release(newArgs[i]); }

                        nint structValue = Eval.GetResultRaw(eval1);
                        if (structValue == 0) return EvalStatus.SetupFailed;
                        try
                        {
                            // eval2 — pass the constructed struct to the consumer.
                            nint eval2 = Eval.CreateEval(_pump.StopThread);
                            if (eval2 == 0) return EvalStatus.SetupFailed;
                            try
                            {
                                Span<nint> consumerCall = stackalloc nint[1];
                                consumerCall[0] = structValue;
                                string ran = $"{consumerType}.{consumerMethod}(new {structTypeName}(…))";
                                int ranHr = Eval.CallFunction(eval2, consumerFn, consumerCall);
                                if (ranHr < 0) return Refused(ran, ranHr);
                                EvalStatus ranStatus = RunEval(eval2, ran, timeout);
                                if (ranStatus != EvalStatus.Completed) return ranStatus;

                                result = Eval.GetResultValue(eval2);
                                return EvalStatus.Completed;
                            }
                            finally { RuntimeNavigation.Release(eval2); }
                        }
                        finally { RuntimeNavigation.Release(structValue); }
                    }
                    finally { RuntimeNavigation.Release(eval1); }
                }
                finally { RuntimeNavigation.Release(consumerFn); }
            }
            finally { RuntimeNavigation.Release(ctorFn); }
        }
        finally { RuntimeNavigation.Release(pModule); }
    }

    /// <summary>Call the property getter <c>thisLocal.member</c> by resolving <c>get_&lt;member&gt;</c>
    /// on the local's RUNTIME type — no hardcoded declaring type/module — and func-evaluating it.
    /// A field, and a getter that only returns one, is read and not called. Works for a generic type and a struct too (finding 163). Valid only while stopped. Substrate-validated by probe 24
    /// (finding 32); used as the implementation of <see cref="IMemberResolver.TryEvalMemberCall"/> by
    /// <see cref="Expressions.CSharpCondition"/> and by all conditional / logpoint policy paths.</summary>
    public EvalStatus TryEvalMemberCall(string thisLocalName, string memberName, TimeSpan timeout, out ArgumentValue result)
    {
        RefuseUnlessStopped(nameof(TryEvalMemberCall));
        return FollowMembers(OwnedValueOf(_pump.StopThread, thisLocalName), thisLocalName, memberName, timeout, out result);
    }

    // The chain `members` (IMemberResolver.TryEvalMemberCall says how it is written) from the value `at`, OWNED and released here. Each value
    // is used before the next call and never after it: a call lets the target run, and the runtime then gives up the pointers to its values.
    private EvalStatus FollowMembers(nint at, string name, string members, TimeSpan timeout, out ArgumentValue result)
    {
        result = default;
        string reached = name;
        bool mayBeNull = members.StartsWith("?.", StringComparison.Ordinal);
        string[] chain = (mayBeNull ? members[2..] : members).Split('.');
        try
        {
            for (int m = 0; m < chain.Length; m++)
            {
                at = Variables.Unwrapped(at, ofNullable: mayBeNull);
                if (at == 0) return EvalStatus.SetupFailed;
                if (mayBeNull && Variables.ReadValue(at).IsNull)
                {
                    result = new ArgumentValue(0x11 /* VALUETYPE: a T? without a value */, null);
                    return EvalStatus.Completed;
                }
                mayBeNull = chain[m].EndsWith('?');
                string member = mayBeNull ? chain[m][..^1] : chain[m];

                // D3 (ADR-013): a span (ReadOnlySpan<T>/Span<T>) receiver cannot be func-eval'd — a ref
                // struct cannot be boxed as the getter's `this` argument — so its field-backed members
                // (`.Length`) are read directly off the value, and so is the length of a text, an array and a collection.
                if (m == chain.Length - 1 && Variables.TryReadLength(at, member, out result)) return EvalStatus.Completed;

                // A field, or a getter that only returns one, is read: nothing of the program's runs (finding 163).
                nint next = DisplayInspector.ReadMember(at, member, 0);
                if (next == 0)
                {
                    // Asked before the call: a null too has a type, the declared one, whose getter would be called on it.
                    bool isNull = Variables.ReadValue(at).IsNull;
                    if (isNull || MemberResolver.Find(at, "get_" + member) is not { } getter)
                    {
                        result = new ArgumentValue(0, null) { Name = reached };
                        return isNull ? EvalStatus.NullOnTheWay : EvalStatus.SetupFailed;
                    }
                    EvalStatus status = CallMethod(getter, at, $"{reached}.{member}", timeout, out next);
                    if (status != EvalStatus.Completed || next == 0)
                    {
                        if (next == 0) return status;
                        result = Variables.ReadValue(next) with { Name = $"{reached}.{member}" }; // the exception it threw
                        RuntimeNavigation.Release(next);
                        return status;
                    }
                }
                RuntimeNavigation.Release(at);
                at = next;
                reached += (reached.Length == name.Length && members.StartsWith('?') ? "?." : ".") + chain[m];
            }
            result = Variables.ReadValue(at);
            return EvalStatus.Completed;
        }
        finally { if (at != 0) RuntimeNavigation.Release(at); }
    }

    /// <summary>Call <paramref name="method"/>, released here, on <paramref name="thisValue"/>. <paramref name="returned"/> is what it returned
    /// or the exception it threw, OWNED by the caller, or 0.</summary>
    private EvalStatus CallMethod(MemberResolver.Method method, nint thisValue, string expression, TimeSpan timeout, out nint returned)
    {
        returned = 0;
        nint eval = 0;
        try
        {
            eval = Eval.CreateEval(_pump.StopThread);
            if (eval == 0) return EvalStatus.SetupFailed;
            int hr = Eval.CallMethod(eval, method, thisValue);
            if (hr < 0) return Refused(expression, hr);
            EvalStatus status = RunEval(eval, expression, timeout);
            if (status is EvalStatus.Completed or EvalStatus.ThrewException) returned = Eval.GetResultRaw(eval);
            return status;
        }
        finally
        {
            method.Release();
            if (eval != 0) RuntimeNavigation.Release(eval);
        }
    }

    /// <summary>At a <see cref="StopReason.Exception"/> stop, call the property getter
    /// <c>&lt;member&gt;</c> on the in-flight exception object — its value comes from
    /// <c>ICorDebugThread.GetCurrentException</c>, not a local — by resolving <c>get_&lt;member&gt;</c>
    /// on the exception's RUNTIME type and func-evaluating it. This composes the exception stop
    /// (probe 26) with general member resolution (probe 24); the runtime preserves the exception
    /// across the eval (cordebug.idl). Powers conditional exception breakpoints
    /// (<c>ex.Code == 42</c>). Valid only at an exception stop.</summary>
    public EvalStatus TryEvalCurrentExceptionMember(string memberName, TimeSpan timeout, out ArgumentValue result)
    {
        RefuseUnlessStopped(nameof(TryEvalCurrentExceptionMember));
        return FollowMembers(Interop.ExceptionInspector.CurrentExceptionValue(_pump.StopThread), "ex", memberName, timeout, out result);
    }

    /// <summary>Resolve <paramref name="typeName"/>.<paramref name="methodName"/> in the module
    /// whose name contains <paramref name="moduleNameSubstring"/> to an <c>mdMethodDef</c> token
    /// (0 if not found). Valid only while the debuggee is stopped. The token feeds breakpoint
    /// creation (<c>GetFunctionFromToken</c>).</summary>
    public uint ResolveMethodToken(string moduleNameSubstring, string typeName, string methodName)
    {
        RefuseUnlessStopped(nameof(ResolveMethodToken));
        return RuntimeNavigation.ResolveMethodToken(_pProcess, moduleNameSubstring, typeName, methodName);
    }

    /// <summary>Lift a <see cref="BreakpointPolicySpec"/> (string data) into a
    /// <see cref="BreakpointPolicy"/> (engine domain form) by compiling its Condition and
    /// LogMessage against this session's member resolver. The substrate's canonical compiler —
    /// external callers (MCP layer, probes using string conditions, transport-form constructors)
    /// lift via this method rather than invoking any parser directly. Compilation logic is
    /// substrate-only (see <see cref="Expressions.CSharpCondition"/>, internal); the walker
    /// translates Roslyn syntax into a typed <see cref="System.Linq.Expressions.Expression"/>
    /// tree that <see cref="System.Linq.Expressions.LambdaExpression.Compile()"/> emits as IL
    /// for per-hit invocation.
    ///
    /// <para>Templates with <c>{expr}</c> fragments are parsed by Roslyn as interpolated strings
    /// and compiled per-fragment via the same translator (ADR-010 Increment 7).</para></summary>
    public BreakpointPolicy Compile(BreakpointPolicySpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.CompileWith(this);
    }

    /// <summary>Lift a <see cref="BreakpointPolicySpec"/> for an exception filter (<see cref="ArmExceptionFilter"/>), where
    /// <c>ex.Member</c> is a member of the exception in flight: <see cref="TryEvalCurrentExceptionMember"/>. At an exception's
    /// stop it takes that name before a variable called <c>ex</c>, which may not be the one in flight.</summary>
    public BreakpointPolicy CompileForExceptions(BreakpointPolicySpec spec) => Compile(spec, new ExceptionMembers(this));

    private sealed class ExceptionMembers(DebugSession session) : IMemberResolver
    {
        public EvalStatus TryEvalMemberCall(string thisLocalName, string memberName, TimeSpan timeout, out ArgumentValue result) =>
            thisLocalName == "ex"
                ? session.TryEvalCurrentExceptionMember(memberName, timeout, out result)
                : session.TryEvalMemberCall(thisLocalName, memberName, timeout, out result);
    }

    /// <summary>Lift a <see cref="BreakpointPolicySpec"/> using a caller-supplied
    /// <see cref="IMemberResolver"/> instead of this session. Use when the spec needs custom
    /// member-resolution semantics that the default <c>TryEvalMemberCall</c> path can't model —
    /// e.g. an exception-stop walker routing <c>ex.Member</c> through
    /// <see cref="TryEvalCurrentExceptionMember"/> while delegating other receivers to the session.
    /// The <paramref name="memberResolver"/> may wrap this session and selectively override
    /// behavior, keeping the spec-string surface unchanged for callers.</summary>
    public BreakpointPolicy Compile(BreakpointPolicySpec spec, IMemberResolver memberResolver)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(memberResolver);
        return spec.CompileWith(memberResolver);
    }

    /// <summary>Set an active breakpoint at the entry of
    /// <paramref name="typeName"/>.<paramref name="methodName"/> in the module whose name
    /// contains <paramref name="moduleNameSubstring"/>. Returns the new breakpoint's id (positive)
    /// on success, <c>0</c> if the method can't be resolved or the breakpoint can't be created.
    /// Pass the id to <see cref="RemoveBreakpoint"/>; <see cref="ListBreakpoints"/> returns it
    /// alongside the <see cref="FunctionBreakpointInfo"/> descriptor. Valid only while the debuggee
    /// is stopped; a hit later surfaces as <see cref="StopReason.Breakpoint"/> from
    /// <see cref="WaitForStop"/>.</summary>
    public int SetBreakpoint(string moduleNameSubstring, string typeName, string methodName, BreakpointPolicy? policy = null)
    {
        RefuseUnlessStopped(nameof(SetBreakpoint));
        nint pModule = RuntimeNavigation.FindModule(_pProcess, moduleNameSubstring);
        if (pModule == 0) return 0;
        try
        {
            uint token = MetadataResolver.ResolveMethodToken(pModule, typeName, methodName);
            if (token == 0) return 0;
            if (Breakpoints.Create(pModule, token, 0, out nint function, out nint breakpoint) < 0) return 0;

            int id = ++_nextBreakpointId;
            Keep(new FunctionBreakpointInfo(id, moduleNameSubstring, typeName, methodName), [new Place(pModule, function, breakpoint)], policy);
            pModule = 0; // ownership moved into _breakpoints — don't release below
            return id;
        }
        finally { if (pModule != 0) RuntimeNavigation.Release(pModule); }
    }

    /// <summary>The most methods one function breakpoint stands at. A name that fits more says too little.</summary>
    public const int FunctionBreakpointPlaces = 64;

    /// <summary>Set one breakpoint at the entry of every method that <paramref name="functionName"/> names in the loaded modules, all
    /// overloads: <c>Method</c>, <c>Type.Method</c> or <c>Namespace.Type.Method</c> (<see cref="MethodMetadata.FindMethods(string, string)"/>).
    /// A bare method name is looked for in the modules with a PDB, which are the user's code; with a type, in every module. Returns
    /// the breakpoint's id, and <see cref="FunctionBreakpointInfo.Methods"/> says where it stands; or 0, with the reason in
    /// <paramref name="whyNot"/>. A module that loads later is not looked in: nothing is pending. Valid only while the debuggee is stopped.</summary>
    public int SetFunctionBreakpoint(string functionName, out string whyNot, BreakpointPolicy? policy = null)
    {
        RefuseUnlessStopped(nameof(SetFunctionBreakpoint));
        ArgumentException.ThrowIfNullOrWhiteSpace(functionName);
        bool bare = !functionName.TrimStart('.').Contains('.');
        List<(string Module, MethodMetadata.FoundMethod Method)> found = new();
        foreach (string moduleName in EnumerateModules().Distinct(StringComparer.Ordinal))
        {
            if (bare && SymbolsFor(moduleName) is null) continue;
            IReadOnlyList<MethodMetadata.FoundMethod> methods;
            if (File.Exists(moduleName)) methods = MethodMetadata.FindMethods(moduleName, functionName);
            else
            {
                nint inMemory = RuntimeNavigation.FindModule(_pProcess, moduleName);
                if (inMemory == 0) continue;
                try { methods = MethodMetadata.FindMethods(ModuleImage.Read(_pProcess, inMemory), functionName); }
                finally { RuntimeNavigation.Release(inMemory); }
            }
            foreach (MethodMetadata.FoundMethod method in methods) found.Add((moduleName, method));
        }
        if (found.Count == 0)
        {
            whyNot = bare
                ? $"no loaded module with a PDB has a method called {functionName}. For a method of a library or the framework give its type too, as Type.Method."
                : $"no loaded module has a method that {functionName} names.";
            whyNot += " A module is loaded when its code is first used, so stop later if it is not loaded yet.";
            return 0;
        }
        if (found.Count > FunctionBreakpointPlaces)
        {
            whyNot = $"{functionName} fits {found.Count} methods, and one breakpoint stands at {FunctionBreakpointPlaces} at most. Name the type too, or the namespace. The first: " +
                     string.Join(", ", found.Take(5).Select(f => f.Method.Display)) + ".";
            return 0;
        }

        List<Place> places = new();
        List<string> standsAt = new();
        foreach ((string moduleName, MethodMetadata.FoundMethod method) in found)
        {
            nint pModule = RuntimeNavigation.FindModule(_pProcess, moduleName);
            if (pModule == 0) continue;
            if (Breakpoints.Create(pModule, (uint)method.Token, 0, out nint function, out nint breakpoint) < 0) { RuntimeNavigation.Release(pModule); continue; }
            places.Add(new Place(pModule, function, breakpoint));
            standsAt.Add(method.Display);
        }
        if (places.Count == 0)
        {
            whyNot = $"the runtime would not set a breakpoint in {string.Join(", ", found.Select(f => f.Method.Display))}.";
            return 0;
        }

        int split = functionName.LastIndexOf('.');
        int id = ++_nextBreakpointId;
        Keep(new FunctionBreakpointInfo(id, "", split > 0 ? functionName[..split] : "", functionName[(split + 1)..]) { Methods = standsAt }, places, policy);
        whyNot = "";
        return id;
    }

    /// <summary>Set an active breakpoint at a source <paramref name="line"/> in the document that
    /// <paramref name="fileHint"/> names (<see cref="SymbolReader.Names"/>), within the module matching
    /// <paramref name="moduleNameSubstring"/>. Binds via the module's Portable PDB to the nearest
    /// sequence point at or after the line. Returns the new breakpoint's id (positive) on success,
    /// <c>0</c> if no PDB, no matching line, or the breakpoint can't be created. Pass the id to
    /// <see cref="RemoveBreakpoint"/>; <see cref="ListBreakpoints"/> returns it alongside the
    /// <see cref="LineBreakpointInfo"/> descriptor. Valid only while stopped; a hit surfaces as
    /// <see cref="StopReason.Breakpoint"/>.</summary>
    public int SetBreakpointAtLine(string moduleNameSubstring, string fileHint, int line, BreakpointPolicy? policy = null)
    {
        RefuseUnlessStopped(nameof(SetBreakpointAtLine));
        nint pModule = RuntimeNavigation.FindModule(_pProcess, moduleNameSubstring);
        if (pModule == 0) return 0;
        try
        {
            SymbolReader? symbols = SymbolsFor(RuntimeNavigation.ModuleName(pModule));
            if (symbols is null || !symbols.TryFindLine(fileHint, line, out int token, out int ilOffset, out int boundLine))
                return 0;
            if (Breakpoints.Create(pModule, (uint)token, (uint)ilOffset, out nint function, out nint breakpoint) < 0)
                return 0;

            int id = ++_nextBreakpointId;
            Keep(new LineBreakpointInfo(id, moduleNameSubstring, fileHint, line, boundLine), [new Place(pModule, function, breakpoint)], policy);
            pModule = 0; // ownership moved into _breakpoints
            return id;
        }
        finally { if (pModule != 0) RuntimeNavigation.Release(pModule); }
    }

    /// <summary>Set a source-line breakpoint by FILE alone — resolve the owning module by which
    /// loaded module's Portable PDB actually references <paramref name="fileHint"/> at
    /// <paramref name="line"/>, instead of guessing the module from the file name. Fixes the case
    /// where the source file name differs from the assembly name (e.g. Program.cs in Launch.dll),
    /// which the file-stem heuristic the MCP layer used could not resolve (ADR-011 D3 smoke finding).
    /// Returns the new breakpoint's id (positive) on the first module whose PDB binds the line. Binds to the nearest
    /// sequence point at or after the line. When no loaded module's PDB names the file, the breakpoint is pending
    /// (<see cref="PendingLineBreakpointInfo"/>) and the id is returned all the same: it binds when a module built from the
    /// file loads. <c>0</c> when a loaded module was built from the file but has no code at or after the line, or the
    /// runtime would not create the breakpoint there: then it has nowhere to bind, and <paramref name="whyNot"/> says why.</summary>
    public int SetBreakpointAtLine(string fileHint, int line, out string whyNot, BreakpointPolicy? policy = null)
    {
        RefuseUnlessStopped(nameof(SetBreakpointAtLine));
        whyNot = "";
        foreach (string moduleName in EnumerateModules())
        {
            nint pModule = RuntimeNavigation.FindModule(_pProcess, moduleName);
            if (pModule == 0) continue;

            SymbolReader? symbols = SymbolsFor(RuntimeNavigation.ModuleName(pModule));
            if (symbols is null || !symbols.TryFindLine(fileHint, line, out int token, out int ilOffset, out int boundLine))
            {
                if (whyNot.Length == 0 && symbols?.HasDocument(fileHint) == true) whyNot = "a loaded module's PDB names that file, and no statement starts at or after that line.";
                RuntimeNavigation.Release(pModule);
                continue;
            }
            int hr = Breakpoints.Create(pModule, (uint)token, (uint)ilOffset, out nint function, out nint breakpoint);
            if (hr < 0)
            {
                whyNot = hr == Breakpoints.NoPlace
                    ? $"the runtime has compiled the method already, and its code has no place for the statement at line {boundLine}. {NotEachStatement}{SayLines(" Lines near it that have one in code compiled so far:", LinesWithPlace(pModule, symbols, fileHint, token, ilOffset))}"
                    : $"the runtime refused it, with 0x{hr:X8}.";
                RuntimeNavigation.Release(pModule);
                continue;
            }

            int id = ++_nextBreakpointId;
            Keep(new LineBreakpointInfo(id, moduleName, fileHint, line, boundLine), [new Place(pModule, function, breakpoint)], policy);
            whyNot = ""; // what an earlier module of the file had to say
            return id; // ownership of pModule moved into _breakpoints
        }
        // A loaded module built from the file has no code at or after the line: refused, not left pending. Until
        // 2026-12-15 it went pending, never bound, and was reported set (DrHook audit, item 9).
        if (whyNot.Length > 0) return 0;
        // No loaded module references this file yet — register the breakpoint as PENDING. It binds
        // when its module loads (TryBindPending, called from the pump on each LoadModule). Returning a
        // real id lets the caller run to it; the launch hold-gate guarantees this registration happens
        // before main runs, so the binding LoadModule is not missed. A wrong path stays pending:
        // ListBreakpoints shows it as a PendingLineBreakpointInfo.
        int pendingId = ++_nextBreakpointId;
        _pending.Add((pendingId, fileHint, line, policy));
        return pendingId;
    }

    /// <summary>As the overload that says why when it returns <c>0</c>.</summary>
    public int SetBreakpointAtLine(string fileHint, int line, BreakpointPolicy? policy = null) => SetBreakpointAtLine(fileHint, line, out _, policy);

    // Every breakpoint this session sets is kept here until it is removed. Its places are owned from now on.
    private void Keep(BreakpointInfo info, IReadOnlyList<Place> places, BreakpointPolicy? policy)
        => _breakpoints.Add(new BreakpointEntry(info with { MayBeOptimized = !_unoptimized && places.Any(p => Breakpoints.MayBeOptimized(p.Module)) }, places, policy));

    /// <summary>What a program is launched with, in its environment, so that a breakpoint in a Release build is hit at each run: the runtime then compiles without
    /// optimizing, and uses no code that was compiled when the program was built (ReadyToRun), which is optimized too. Of 2,400 runs of a small method in such a program
    /// the first setting alone gave no hit, and both gave 2,400 (finding 174).</summary>
    public const string Unoptimized = "DOTNET_JITMinOpts=1 and DOTNET_ReadyToRun=0";

    private const string NotEachStatement = "In a Release build not every statement has one.";

    // What the caller is told at a BreakpointWithoutPlace stop.
    private string SayWithoutPlace(BreakpointEntry entry)
    {
        (string at, string wayOn) = (entry.Info is FunctionBreakpointInfo f ? f.Function : "", "");
        if (entry.Info is LineBreakpointInfo line)
        {
            at = $"{Path.GetFileName(line.FilePath)}:{line.BoundLine}";
            nint pModule = entry.Places[0].Module;
            if (SymbolsFor(RuntimeNavigation.ModuleName(pModule)) is { } symbols && symbols.TryFindLine(line.FilePath, line.BoundLine, out int token, out int ilOffset, out _))
                wayOn = HasPlace(pModule, token, ilOffset)
                    // In older code. Then the new code's lines cannot be told: the runtime takes a breakpoint that any version has a place for.
                    ? $" The method's older code has one, and it was hit there {entry.HitCount} times: launched with {Unoptimized} in env, a program keeps to such code."
                    : SayLines(" Lines near it that have one:", LinesWithPlace(pModule, symbols, line.FilePath, token, ilOffset));
        }
        return $"The runtime has just compiled the method with breakpoint {entry.Info.Id}, at {at}, and the new code has no place for it: it is not hit there. {NotEachStatement} The new code has not run yet.{wayOn}";
    }

    private static string SayLines(string what, IReadOnlyCollection<int> lines) => lines.Count == 0 ? "" : $"{what} {string.Join(", ", lines)}.";

    /// <summary>How many lines around a statement without a place are tried, and how many that have one are named.</summary>
    private const int PlacesTried = 16, PlacesNamed = 3;

    // The lines nearest to a statement where a breakpoint has a place, each in some version of the method's compiled code. A line can have several statements, and
    // it is asked where a breakpoint at that line stands.
    private static SortedSet<int> LinesWithPlace(nint pModule, SymbolReader symbols, string file, int token, int ilOffset)
    {
        var lines = new SortedSet<int>();
        foreach (int line in symbols.Statements(token).OrderBy(o => Math.Abs(o - ilOffset)).Select(o => symbols.TryGetLine(token, o)?.Line ?? 0).Distinct().Take(PlacesTried))
        {
            if (lines.Count == PlacesNamed) break;
            if (symbols.TryFindLine(file, line, out int at, out int offset, out int bound) && at == token && bound == line && HasPlace(pModule, token, offset)) lines.Add(line);
        }
        return lines;
    }

    // Whether any version of the method's compiled code has a place at the offset. The runtime is asked, by setting a breakpoint there and taking it away: the
    // target is synchronized, so it is not hit.
    private static bool HasPlace(nint pModule, int token, int offset)
    {
        if (Breakpoints.Create(pModule, (uint)token, (uint)offset, out nint function, out nint breakpoint) < 0) return false;
        Breakpoints.Deactivate(breakpoint);
        RuntimeNavigation.Release(breakpoint);
        RuntimeNavigation.Release(function);
        return true;
    }

    /// <summary>Just My Code: a module with a PDB is the user's code, and a step over or into from such a module stops only
    /// in such modules (<see cref="Stepping"/>). Called from the pump for each LoadModule, before it continues, with the
    /// process synchronized. An optimized module is not the user's code: the runtime refuses to mark it, and the libraries
    /// of a test run are such. A step from it may stop in any module (finding 136). Any other refusal is reported.</summary>
    internal void MarkUserCode(nint pModule)
    {
        string moduleName = RuntimeNavigation.ModuleName(pModule);
        if (SymbolsFor(moduleName) is null) return;
        int hr = Stepping.MarkUserCode(pModule);
        if (hr == Stepping.CORDBG_E_CANT_SET_TO_JMC) _optimizedModules.Add(moduleName);
        else if (hr < 0)
            _sink.OnAnomaly(new EngineAnomaly(
                DateTimeOffset.UtcNow, AnomalyKind.UnexpectedHResult, "pump-worker", "MarkUserCode (ICorDebugModule2::SetJMCStatus)",
                Observed: $"HRESULT 0x{hr:X8}",
                Expected: "S_OK: the module, which has a PDB, is the user's code for Just My Code steps, or CORDBG_E_CANT_SET_TO_JMC: it is optimized",
                Context: new Dictionary<string, string> { ["hresult"] = $"0x{hr:X8}", ["module"] = moduleName }));
    }

    /// <summary>Bind any pending line breakpoints whose module just loaded — called from the pump
    /// (under the caller/pump alternation) for each LoadModule before it auto-continues, so a
    /// breakpoint in a lazily-loaded module is armed the instant its module appears, before the
    /// process runs past the code. <paramref name="pModule"/> is the borrowed ICorDebugModule from the
    /// callback (valid for this synchronized event); an owned ref for the entry is taken via FindModule.</summary>
    internal void TryBindPending(nint pModule)
    {
        if (_pending.Count == 0) return;
        string moduleName = RuntimeNavigation.ModuleName(pModule);
        SymbolReader? symbols = SymbolsFor(moduleName);
        if (symbols is null) return;
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            (int id, string fileHint, int line, BreakpointPolicy? policy) = _pending[i];
            if (!symbols.TryFindLine(fileHint, line, out int token, out int ilOffset, out int boundLine)) continue;
            nint owned = RuntimeNavigation.FindModule(_pProcess, moduleName);
            if (owned == 0) continue;
            if (Breakpoints.Create(owned, (uint)token, (uint)ilOffset, out nint function, out nint breakpoint) < 0)
            {
                RuntimeNavigation.Release(owned);
                continue;
            }
            lock (_listsGate)
            {
                Keep(new LineBreakpointInfo(id, moduleName, fileHint, line, boundLine), [new Place(owned, function, breakpoint)], policy);
                _pending.RemoveAt(i);
            }
        }
    }

    /// <summary>Every breakpoint, set or pending, in registration order (by id) — id + descriptor: a
    /// <see cref="LineBreakpointInfo"/> or <see cref="FunctionBreakpointInfo"/> for one that is set, a
    /// <see cref="PendingLineBreakpointInfo"/> for one that has not bound. The MCP list /
    /// remove-by-natural-key flows pattern-match on the concrete subtype to recover file/line or
    /// type/method. Valid while the debuggee runs too.</summary>
    public IReadOnlyList<BreakpointInfo> ListBreakpoints()
    {
        lock (_listsGate)
            return _breakpoints.Select(e => e.Info with { WithoutPlace = e.WithoutPlace })
                .Concat(_pending.Select(p => (BreakpointInfo)new PendingLineBreakpointInfo(p.Id, p.FileHint, p.Line)))
                .OrderBy(b => b.Id)
                .ToArray();
    }

    /// <summary>Deactivate (via <c>ICorDebugBreakpoint.Activate(FALSE)</c>) and release the
    /// breakpoint with <paramref name="id"/>, or forget it while it is pending (its module not yet loaded, so
    /// it never binds). Returns <c>true</c> if a breakpoint with that id was set or pending;
    /// <c>false</c> otherwise. Valid only while stopped. A hit of it that comes after the removal is
    /// resumed by <see cref="WaitForStop(TimeSpan, CancellationToken)"/>; a deactivation that fails raises
    /// <see cref="AnomalyKind.UnexpectedHResult"/>, and the breakpoint is removed all the same.</summary>
    public bool RemoveBreakpoint(int id)
    {
        RefuseUnlessStopped(nameof(RemoveBreakpoint));
        return DeactivateAndForget(id);
    }

    private bool DeactivateAndForget(int id)
    {
        for (int i = 0; i < _breakpoints.Count; i++)
        {
            if (_breakpoints[i].Info.Id == id)
            {
                foreach (Place place in _breakpoints[i].Places)
                {
                    int hr = Breakpoints.Deactivate(place.Breakpoint);
                    if (hr < 0)
                        _sink.OnAnomaly(new EngineAnomaly(
                            DateTimeOffset.UtcNow, AnomalyKind.UnexpectedHResult, "mcp-request", "RemoveBreakpoint (ICorDebugBreakpoint::Activate(FALSE))",
                            Observed: $"HRESULT 0x{hr:X8}",
                            Expected: "S_OK: the breakpoint deactivated. It is removed all the same, and a hit of it is resumed",
                            Context: new Dictionary<string, string> { ["hresult"] = $"0x{hr:X8}", ["breakpointId"] = id.ToString(System.Globalization.CultureInfo.InvariantCulture) }));
                    place.Release();
                }
                _breakpoints.RemoveAt(i);
                return true;
            }
        }
        // A pending breakpoint left here would bind when its module loads, and stop the session (probe 126: one set and
        // removed at a stop before its module loaded stopped it 6,654 times in the next second).
        for (int i = 0; i < _pending.Count; i++)
        {
            if (_pending[i].Id == id)
            {
                _pending.RemoveAt(i);
                return true;
            }
        }
        return false;
    }

    /// <summary>The number of times the breakpoint with <paramref name="id"/> has fired through its
    /// policy evaluator since being armed (excludes the substrate-internal events that fail the
    /// policy's gates — each gate-failing hit still increments the counter, so this reflects the
    /// total throw count, not the surfaced-stop count). Returns 0 if the breakpoint is not found or
    /// has no attached policy. ADR-010 Increment 6 deliverable 2 — substrate-internal hit count
    /// surfaced for breakpoint introspection.</summary>
    public int GetBreakpointHits(int id)
    {
        lock (_listsGate)
            for (int i = 0; i < _breakpoints.Count; i++)
                if (_breakpoints[i].Info.Id == id) return _breakpoints[i].HitCount;
        return 0;
    }

    /// <summary>The number of matching exceptions the filter with <paramref name="id"/> has admitted
    /// through its policy evaluator since being armed (each policy-evaluated hit increments,
    /// regardless of gate outcome). Returns 0 if the filter is not found or has no attached policy.</summary>
    public int GetExceptionFilterHits(int id)
        => _exceptionFilterState.TryGetValue(id, out ExceptionFilterState? state) ? state.HitCount : 0;

    /// <summary>Remove ALL breakpoints, set and pending, as <see cref="RemoveBreakpoint"/> removes each; returns how
    /// many were cleared. Valid only while stopped. <see cref="Dispose"/> releases the refs separately (after the runtime
    /// has been terminated, so deactivation is moot).</summary>
    public int ClearBreakpoints()
    {
        RefuseUnlessStopped(nameof(ClearBreakpoints));
        return DeactivateAndForgetAll();
    }

    // The teardown's too (DetachSynchronized), which goes on when its target ends meanwhile: only a lost debugger stops it.
    private int DeactivateAndForgetAll()
    {
        int[] ids = _breakpoints.Select(e => e.Info.Id).Concat(_pending.Select(p => p.Id)).ToArray();
        foreach (int id in ids)
        {
            RefuseIfDebuggerLost(nameof(ClearBreakpoints));
            DeactivateAndForget(id);
        }
        return ids.Length;
    }

    /// <summary>Arm a persistent exception filter. Once armed, <see cref="WaitForStop"/> surfaces
    /// matching exception stops and an unhandled exception's; other non-matching ones are auto-resumed. <paramref name="typeName"/>
    /// is an exact match (or <see cref="ExceptionFilterInfo.AnyType"/> <c>"*"</c> for any type;
    /// subclass walking is a future refinement). <paramref name="phaseFilter"/> defaults to
    /// <see cref="ExceptionStopKind.None"/> meaning "any phase". Returns a positive id; pass to
    /// <see cref="RemoveExceptionFilter"/>.</summary>
    public int ArmExceptionFilter(string typeName, ExceptionStopKind phaseFilter = ExceptionStopKind.None, BreakpointPolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(typeName);
        int id = ++_nextBreakpointId; // the breakpoints' sequence: an id names one breakpoint of any kind
        _exceptionFilters.Add(new ExceptionFilterInfo(id, typeName, phaseFilter));
        _exceptionFilterState[id] = new ExceptionFilterState { Policy = policy }; // every filter keeps a hit count
        return id;
    }

    /// <summary>The armed exception filters in registration order. With at least one armed,
    /// <see cref="WaitForStop"/> auto-resumes non-matching exception stops, except an unhandled exception's.</summary>
    public IReadOnlyList<ExceptionFilterInfo> ListExceptionFilters()
    {
        ExceptionFilterInfo[] result = new ExceptionFilterInfo[_exceptionFilters.Count];
        for (int i = 0; i < _exceptionFilters.Count; i++) result[i] = _exceptionFilters[i];
        return result;
    }

    /// <summary>Remove the exception filter with <paramref name="id"/>. Returns <c>true</c> if a
    /// matching entry was found.</summary>
    public bool RemoveExceptionFilter(int id)
    {
        for (int i = 0; i < _exceptionFilters.Count; i++)
        {
            if (_exceptionFilters[i].Id == id)
            {
                _exceptionFilters.RemoveAt(i);
                _exceptionFilterState.Remove(id);
                return true;
            }
        }
        return false;
    }

    /// <summary>Remove all armed exception filters; returns how many were cleared. After this,
    /// <see cref="WaitForStop"/> reverts to the no-filter behavior (every exception stop surfaces).</summary>
    public int ClearExceptionFilters()
    {
        int count = _exceptionFilters.Count;
        _exceptionFilters.Clear();
        _exceptionFilterState.Clear();
        return count;
    }

    /// <summary>The HRESULT ICorDebug refused the detach with, or null when it did not. The target is then still held by the
    /// debugger, halted where it was, and nothing resumes it once the debugger has gone (finding 137).</summary>
    public int? DetachRefused { get; private set; }

    /// <summary>Detach the debugger; the target resumes running without it. Idempotent.</summary>
    public void Detach()
    {
        // Two failures mean mscordbi is finished with the target (CordbProcess::Detach, release/10.0, neuters
        // its process object on every return path, so nothing is left connected either way):
        //   CORDBG_E_OBJECT_NEUTERED    — mscordbi had already closed its process object, after handling the
        //                                 target's exit. Detach checks this first.
        //   CORDBG_E_PROCESS_TERMINATED — mscordbi still held the process but found the target gone before or
        //                                 during the detach. A detach resumes the target, so it can end mid-
        //                                 detach; mscordbi then returns this code and "pretends" the exit came first.
        // Until finding 102 DrHook named 0x8013134F PROCESS_TERMINATED, so it accepted NEUTERED and reported
        // TERMINATED as unexpected. ADR-011 D1's smoke (drhook_kill of a stopped Owned target) was NEUTERED.
        const int CORDBG_E_PROCESS_TERMINATED = unchecked((int)0x80131301);
        const int CORDBG_E_OBJECT_NEUTERED = unchecked((int)0x8013134F);

        RefuseIfDebuggerLost(nameof(Detach));
        // Atomic idempotence gate (ENG-DS-1) — concurrent Detach calls don't double-invoke
        // ICorDebugController.Detach (whose behavior on already-detached is undefined per docs).
        if (Interlocked.Exchange(ref _detached, 1) != 0) return;
        int hr = _controller.Detach();
        // A target that has ended, whose exit mscordbi has not processed yet: it still counts the breakpoints as outstanding and
        // refuses, and keeps its process object ("Gives client a chance to fix detach issue and retry", CordbProcess::Detach).
        // Once it has processed the exit, the answer is one of the two above. On .NET 11 that can take longer than
        // ExitWorkSettleMs (finding 142).
        var waited = Stopwatch.StartNew();
        while (hr < 0 && hr != CORDBG_E_PROCESS_TERMINATED && hr != CORDBG_E_OBJECT_NEUTERED
               && _targetProcess is not null && TargetHasExited && waited.Elapsed < ExitDeliveryBound)
        {
            Thread.Sleep(10);
            hr = _controller.Detach();
        }
        if (hr == CORDBG_E_PROCESS_TERMINATED || hr == CORDBG_E_OBJECT_NEUTERED)
        {
            // Both codes say the target is gone. Check that with the OS: in finding 102 one TERMINATED came
            // while the target was running (zbook, it ran 1,024 ms more).
            if (_targetProcess is not null && !WaitForTargetExit(GoneTargetExitConfirmMs))
            {
                _sink.OnAnomaly(new EngineAnomaly(
                    DateTimeOffset.UtcNow, AnomalyKind.GoneTargetAlive, "mcp-request", "Detach",
                    Observed: $"HRESULT 0x{hr:X8}, target {_targetProcess.Id} still running {GoneTargetExitConfirmMs} ms later",
                    Expected: "the target has exited, or exits within the confirmation window",
                    Context: new Dictionary<string, string>
                    {
                        ["hresult"] = $"0x{hr:X8}",
                        ["pid"] = _targetProcess.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        ["waitMs"] = GoneTargetExitConfirmMs.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    }));
            }
        }
        else if (hr < 0)
        {
            DetachRefused = hr;
            // EA capture (UnexpectedHResult): Detach failed for a reason OTHER than the target being
            // already gone. Engine continues teardown — this usually means mscordbi is in an
            // inconsistent state.
            _sink.OnAnomaly(new EngineAnomaly(
                DateTimeOffset.UtcNow, AnomalyKind.UnexpectedHResult, "mcp-request", "Detach",
                Observed: $"HRESULT 0x{hr:X8}",
                Expected: "S_OK, CORDBG_E_PROCESS_TERMINATED or CORDBG_E_OBJECT_NEUTERED (the gone-target cases)",
                Context: new Dictionary<string, string> { ["hresult"] = $"0x{hr:X8}" }));
        }
    }

    /// <summary>Kill the target process before substrate teardown for OWNED sessions
    /// (finding 64). Closes the dispose-then-kill race (drhook-detach-exit-race /
    /// MCH-RE-2) structurally by enforcing the kill-first protocol inside Dispose.
    /// Best-effort: failures to kill (target already exited, permission denied,
    /// orphan-to-init) emit an UnexpectedHResult anomaly but don't block teardown.
    /// Settle window of <see cref="KillSettleMs"/> after Kill gives mscordbi's RC event
    /// thread time to notice the exit before Quiesce/Detach run.</summary>
    private void TryKillTargetAndSettle()
    {
        try
        {
            if (!TargetHasExited)
            {
                KillThroughOs();
            }
        }
        catch (Exception ex)
        {
            _sink.OnAnomaly(new EngineAnomaly(
                DateTimeOffset.UtcNow, AnomalyKind.UnexpectedCleanupException, "mcp-request",
                "TryKillTargetAndSettle",
                Observed: $"{ex.GetType().Name}: {ex.Message}",
                Expected: "target Process.Kill succeeds or target already exited",
                Context: new Dictionary<string, string> { ["exceptionType"] = ex.GetType().FullName ?? ex.GetType().Name }));
        }
        // Settle: let mscordbi's RC event thread process the exit work item before
        // we tear down our own state. Empirically ~50–100 ms on macOS-arm64.
        Thread.Sleep(KillSettleMs);
    }

    /// <summary>Detach a LIVE target from the synchronized state — the one detach sequence (finding 89 unified the
    /// Borrowed Dispose path onto the one probe 62 validated for Owned leave-running). ICorDebug refuses to detach
    /// while breakpoints are active (CORDBG_E_DETACH_FAILED_OUTSTANDING_BREAKPOINTS), while a step has not completed
    /// (CORDBG_E_DETACH_FAILED_OUTSTANDING_STEPPERS, finding 137) or while the process is running
    /// (CORDBG_E_PROCESS_NOT_SYNCHRONIZED); either failure leaks the CordbProcess and lets a later target exit
    /// SEGV the host. So: synchronize (Quiesce — first, because Dispose can be reached with the target running and
    /// breakpoint deactivation belongs on a synchronized process), deactivate breakpoints, cancel an unfinished step, then Detach — mscordbi
    /// implicit-resumes the target on Detach, so it keeps running un-debugged.
    ///
    /// ADR-016 6.6: the callback pump still runs. Once the session's Stop has synchronized the target, the pump
    /// continues the stop it is parked at and every callback that still comes before the detach
    /// (<see cref="CallbackPump.ContinueUntilDetached"/>), and the caller disposes it only after the detach. So no
    /// callback is left un-continued when the debugger leaves. Until 2026-11-24 the pump was disposed before the Stop,
    /// and a busy target's callback in between was dropped in almost every detach (finding 102).</summary>
    private void DetachSynchronized()
    {
        AwaitAttachEventsQueued();
        // Each step asks the target something, and mscordbi waits for each answer without a bound. A running target that something holds, or
        // whose launch lost a message (finding 125), does not answer the Stop; one that was held while it stood at a stop does not
        // answer the Detach. Until 2026-12-23 that held the caller for ever. So the steps run on a thread of their own, and after
        // DetachAnswerBound the debugger is lost. That thread is left waiting: nothing ends a call inside mscordbi, and the
        // session is rooted, as every lost one is. Should the target answer later, the next step is refused.
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? failed = null;
        var detaching = new Thread(() =>
        {
            try
            {
                Quiesce();
                RefuseIfDebuggerLost(nameof(Detach));
                _pump.ContinueUntilDetached();
                DeactivateAndForgetAll();
                lock (_stepGate)
                {
                    _stepsEnded = true;
                    _stepBreakpoints.TakeAway();
                }
                CancelUnfinishedStep();
                Detach();
            }
            catch (Exception ex) { failed = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex); }
        }) { IsBackground = true, Name = "drhook-detach" };
        detaching.Start();
        if (!detaching.Join(DetachAnswerBound))
        {
            _pump.LoseByUnansweredDetach(ProcessId, DetachAnswerBound);
            RefuseIfDebuggerLost(nameof(Detach));
        }
        failed?.Throw();
    }

    /// <summary>How long a detach waits for the target's answers. drhook-mcp discards a worker whose debugger work
    /// has run for 30 s (ADR-016 6.8), so this ends before it, also after the wait for a launch that never got under way
    /// (<see cref="AttachEventsWaitMs"/>), with time left to end an owned target and to say why.
    /// A running target answers in milliseconds; one that stalls as finding 129 describes has needed up to 37 s, and is lost at
    /// either bound.</summary>
    public static readonly TimeSpan DetachAnswerBound = TimeSpan.FromSeconds(15);

    /// <summary>How long the session waits for the target to halt when it asks for that itself, while an evaluation runs (ADR-023). The same request as a
    /// detach's first, .NET's <c>Stop</c>, and so the same time: a running target halts within milliseconds (probe 138), and one that has not within this time
    /// is lost, as at a detach.</summary>
    public static readonly TimeSpan HaltAnswerBound = DetachAnswerBound;

    /// <summary>How long a detach waits for mscordbi to dispatch the session's CreateProcess callback (finding 110).
    /// A session that has seen any stop has it already; only a session ended right after its attach waits.</summary>
    private const int AttachEventsWaitMs = 5000;

    /// <summary>FINDING 110: mscordbi queues an attach's "fake attach events" on its event thread
    /// (<c>CordbRCEventThread::FlushQueuedEvents</c> → <c>ShimProcess::QueueFakeAttachEvents</c>) with the process lock
    /// released ("the CorDbProcess may suddenly get neutered if the user detaches the debugger", release/10.0), and
    /// <c>QueueFakeAssemblyAndModuleEvent</c> uses what <c>EnumerateModules</c> returns without a check. A Detach in that
    /// window crashed the test host on macbook on 2026-11-16 (SIGSEGV at address 0, the Detach on another thread). The
    /// CreateProcess callback is dispatched only after the queueing is done, so wait for it. The wait is bounded: a
    /// target that never synchronized is detached after the bound, as before, and the anomaly says so.</summary>
    private void AwaitAttachEventsQueued()
    {
        if (_pump.WaitForProcessCreated(TimeSpan.FromMilliseconds(AttachEventsWaitMs))) return;
        _sink.OnAnomaly(new EngineAnomaly(
            DateTimeOffset.UtcNow, AnomalyKind.DetachBeforeAttachEvents, "mcp-request", "DetachSynchronized",
            Observed: $"no CreateProcess callback from mscordbi within {AttachEventsWaitMs} ms; detaching anyway",
            Expected: "mscordbi has dispatched the session's CreateProcess callback before the debugger detaches",
            Context: new Dictionary<string, string>
            {
                ["pid"] = ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["waitMs"] = AttachEventsWaitMs.ToString(System.Globalization.CultureInfo.InvariantCulture),
            }));
    }

    /// <summary>Synchronize the target before Detach so mscordbi's RC event thread is not
    /// mid-flush of queued callbacks when Detach tears down the shim (finding 14). Stop blocks
    /// until the process is synchronized; best-effort (a failing HRESULT falls through to
    /// Detach rather than throwing on the dispose path).</summary>
    private void Quiesce()
    {
        int hr = _controller.Stop(0);
        if (hr < 0)
        {
            // EA capture (UnexpectedHResult): Stop failed. Engine continues to Detach as designed
            // (best-effort per the method's existing contract); the anomaly is the substrate
            // signal that the C-DRAIN-CB enforcement may be incomplete.
            _sink.OnAnomaly(new EngineAnomaly(
                DateTimeOffset.UtcNow, AnomalyKind.UnexpectedHResult, "mcp-request", "Quiesce (Stop)",
                Observed: $"HRESULT 0x{hr:X8}",
                Expected: "S_OK (debuggee synchronized for clean Detach)",
                Context: new Dictionary<string, string> { ["hresult"] = $"0x{hr:X8}" }));
        }
    }

    /// <summary>F-010-2 — detach the debugger from an OWNED (launched) target and LEAVE IT RUNNING.
    /// Runs the same sequence the Borrowed live path and the Owned path use inside <see cref="Dispose"/>
    /// (pump teardown → Quiesce → ClearBreakpoints → Detach → Terminate), but for a target the
    /// substrate launched, deliberately SKIPPING the SIGTERM/SIGKILL the Owned <see cref="Dispose"/>
    /// branch issues after its detach. Probe 33 had a stopped target left synchronized (hung) by a Detach
    /// without a Continue; probe 62 then showed that a pre-resume makes Detach fail NOT_SYNCHRONIZED, and
    /// that Detach from the synchronized state resumes the target itself (see the body). On success the
    /// target keeps running un-debugged; it remains a child of
    /// this process until it exits (a dedicated waitpid thread reaps it then, so it does not zombie),
    /// reparenting to launchd only if the debugger exits first. Idempotent (shares the _disposed gate,
    /// so a later Dispose is a no-op).
    ///
    /// SCOPE: validated for the Pause-stop cell (probe 62) and the breakpoint-stop cell (probe 62b).
    /// ICorDebug refuses to Detach while breakpoints are active (CORDBG_E_DETACH_FAILED_OUTSTANDING_
    /// BREAKPOINTS, 0x80131C21), so the live path deactivates them first (ClearBreakpoints), and cancels a
    /// step that has not completed (finding 137). An eval, the third OUTSTANDING_* error, is synchronous;
    /// one that timed out is not handled here.
    ///
    /// CONSOLE PIPES (deferred second unknown): a launched target's stdout/stderr are DrHook-owned
    /// pipes (D2, BeginConsoleDrain). Unlike the Owned-kill path — where the target is dead and the
    /// drains have hit EOF — a leave-running target is ALIVE and still holds the write ends. Closing
    /// the read ends here would EPIPE/SIGPIPE the target on its next Console write, so this method does
    /// NOT close them. Handing the console back (a PTY, D4) is the separate console-survival unknown
    /// probe 62 isolates by using a file-heartbeat target that writes nothing to Console.</summary>
    public void DetachLeaveRunning()
    {
        // ADR-020 D5: ICorDebug refuses to detach while an evaluation is outstanding, and a held one is (probe 138).
        if (_held is { } held)
            throw new InvalidOperationException($"{held.Info.Describe()} A detach is refused while the evaluation is held.");
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        if (IsDebuggerLost)
        {
            // DebuggerError: only ICorDebugProcess::GetID may be called, so the debugger cannot be detached and the
            // target cannot be resumed through it; nothing on mscordbi's objects is called or released (see Dispose),
            // and the session is rooted so the ComWrappers wrappers are never collected. The target is left as it is,
            // still attached to a debugger that has disabled its services; whether it runs on or stays held is not
            // known. Not killed: the caller asked for it to keep running. The pump makes no native call once the loss
            // is recorded; it is joined here.
            _pump.Dispose();
            lock (s_lostSessions) s_lostSessions.Add(this);
        }
        else
        {
            try
            {
                bool targetDead = _targetProcess is not null && TargetHasExited;
                if (targetDead)
                {
                    // Target died between the stop and this call — nothing to leave running. Settle and Detach
                    // so the CCW is released before _callback.Dispose frees it (finding 66 ordering). The pump is joined
                    // first, as before ADR-016 6.6: with no Stop of the session's own outstanding, its Continue of a
                    // stop it holds would send the gone target a request that waits for an answer (finding 105).
                    _pump.Dispose();
                    Thread.Sleep(ExitWorkSettleMs);
                    Detach();
                }
                else
                {
                    // Detach must run against a SYNCHRONIZED target with NO outstanding ICorDebug breakpoints:
                    //   - Probe 62 v1: a pre-resume (Borrowed exit-race recipe TryResumeForDetach → running →
                    //     Detach) left the target running and Detach returned CORDBG_E_PROCESS_NOT_SYNCHRONIZED
                    //     (0x80131302). A leave-running target is NOT exiting, so the stopped-state exit-race
                    //     the Borrowed pre-resume guards against (probe 12) does not apply — drop the pre-resume.
                    //   - Probe 62b: with an armed breakpoint, Detach returned
                    //     CORDBG_E_DETACH_FAILED_OUTSTANDING_BREAKPOINTS (0x80131C21) and the target hung at the
                    //     breakpoint (the Terminate that followed then failed CORDBG_E_ILLEGAL_SHUTDOWN_ORDER
                    //     0x80131C15). ICorDebug refuses to detach while breakpoints are active, so deactivate
                    //     them first (ClearBreakpoints → ICorDebugBreakpoint.Activate(FALSE)). A stepper is
                    //     outstanding (0x1c19) when another stop came before its StepComplete: DetachSynchronized
                    //     cancels it (finding 137).
                    // The target is synchronized at the stop we were called from; DetachSynchronized keeps it
                    // synchronized (finding 14: RC thread not mid-flush) and Detach then detaches fully — mscordbi
                    // implicit-resumes the target on Detach, so it runs free un-debugged.
                    DetachSynchronized();
                }

                // Detached: mscordbi dispatches nothing more, so the pump can end (ADR-016 6.6). Joined before
                // Terminate, since its worker drives controller.Continue.
                _pump.Dispose();

                ReleaseTheDebugger("DetachLeaveRunning");
            }
            catch (DebuggerLostException)
            {
                // The loss arrived during this teardown and a guarded step (ClearBreakpoints, Detach) refused:
                // nothing more is called or released. Root the session so its wrappers are never collected. The pump
                // makes no native call once the loss is recorded.
                _pump.Dispose();
                lock (s_lostSessions) s_lostSessions.Add(this);
            }
        }

        // Managed resources only: the PDB readers.
        foreach (SymbolReader? reader in _symbols.Values) reader?.Dispose();
        _symbols.Clear();

        // Disown-and-reap (POSIX; dogfood finding 2026-06-03): detaching the debugger does NOT
        // reparent the OS child — the target stays a child of this (potentially long-lived) process,
        // and since it was acquired via GetProcessById (not Process.Start) the runtime's reaper does
        // not track it, so an exited detached target would zombie under us. A dedicated background
        // thread blocks in waitpid(pid) and collects the corpse whenever the target exits (immediately
        // if already gone). The thread is just a blocked syscall and dies with the process; launchd
        // reaps the orphan if we exit first. One thread per live detached target — self-limiting.
        if (_targetProcess is not null && (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()))
        {
            int reapPid = _targetProcess.Id;
            new Thread(() => Interop.PosixSignals.ReapChild(reapPid), maxStackSize: 256 * 1024)
            {
                IsBackground = true,
                Name = $"drhook-reaper-{reapPid}",
            }.Start();
        }

        // Console pipes intentionally NOT closed (see summary): the target is alive and may write to
        // them. Release only the managed Process handle — the OS process keeps running (reaped above).
        CloseTheTargetsHandle();
    }

    public void Dispose()
    {
        // Atomic idempotence gate (ENG-DS-1) — concurrent Dispose calls return without
        // double-Terminate, double-Marshal.Release, or racing _breakpoints iteration.
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        // ADR-016 6.6: the callback pump runs until the debugger has detached. Its worker continues every callback that
        // still comes once the session's Stop has synchronized the target (DetachSynchronized), and it is joined before
        // Terminate. Until 2026-11-24 it was joined here, first, and a busy target's callback that came before the Stop
        // was dropped without a Continue in almost every detach (finding 102).

        if (IsDebuggerLost)
        {
            // DebuggerError: "ICorDebugProcess::GetID will be safe to call, but all other methods, including
            // ICorDebug::Terminate, should not be called. The debugger should use operating-system facilities for
            // terminating processes." So none of the native teardown (the else branch): no Stop, Continue, Detach or Terminate, no Release
            // of any pointer mscordbi handed us (IUnknown::Release is one of "all other methods"), and the callback
            // object mscordbi holds stays allocated. The session is rooted for the process's life so the ComWrappers
            // wrappers are never collected (collection would Release). The pump makes no native call once the loss is
            // recorded; it is joined here.
            _pump.Dispose();
            lock (s_lostSessions) s_lostSessions.Add(this);

            // An owned target is ended with the OS, as documented. A borrowed one is not ours to end and is left as it is.
            if (_ownsTarget && !TargetHasExited)
            {
                try { KillThroughOs(); }
                catch (Exception ex)
                {
                    _sink.OnAnomaly(new EngineAnomaly(
                        DateTimeOffset.UtcNow, AnomalyKind.UnexpectedCleanupException, "mcp-request",
                        "DebugSession.Dispose (debugger lost: OS kill of the owned target)",
                        Observed: $"{ex.GetType().Name}: {ex.Message}",
                        Expected: "Process.Kill ends the owned target, or it has already exited",
                        Context: new Dictionary<string, string> { ["exceptionType"] = ex.GetType().FullName ?? ex.GetType().Name }));
                }
            }
        }
        else if (_held is { } held && !_ownsTarget && !TargetHasExited)
        {
            // ADR-020 D5: a held evaluation is outstanding, so ICorDebug refuses to detach, and a borrowed target is not
            // ours to end. It is left as it is. Nothing is released: releasing mscordbi's objects while the target lives
            // crashed the debugger when the target later ended (probe 138). The session is rooted for the process's life,
            // as a lost debugger's is, and the pump stays parked with the target halted. drhook-mcp refuses this end before
            // it comes here (drhook_stop, drhook_detach); a host that disposes such a session anyway is told.
            lock (s_lostSessions) s_lostSessions.Add(this);
            _sink.OnAnomaly(new EngineAnomaly(
                DateTimeOffset.UtcNow, AnomalyKind.TargetLeftHeld, "mcp-request", "DebugSession.Dispose (an evaluation is held)",
                Observed: $"borrowed target {_targetProcess?.Id} left attached and halted: {held.Info.Describe()}",
                Expected: "the evaluation ends (its code returns) or the target is killed before the session ends",
                Context: new Dictionary<string, string>
                {
                    ["pid"] = (_targetProcess?.Id ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["heldEvaluation"] = held.Info.Expression,
                }));
        }
        else
        {
            try
            {
                // ADR-020 D5: an owned target with a held evaluation cannot be detached from; it is DrHook's own, so it is
                // killed, and the session ends as on any target's end (the dead-target path below).
                if (_held is not null && _ownsTarget && !TargetHasExited) TryKillTargetAndSettle();

                // ADR-016 6.2 (replacing ADR-008's Decision 1): the ordinary end of an OWNED session never signals an
                // attached target. It detaches first (finding 110), then sends the request the target may honour:
                // SIGTERM, on which a target with a handler cancels its work and exits 0, and one without ends at once,
                // killed by signal 15 (finding 68); on Windows CTRL+BREAK, ending one without a handler with 0xC000013A
                // (ADR-016 6.4, finding 112). How it ended is read from the OS
                // (TargetExit). A target still running when NaturalExitTimeout expires is left running and reported
                // (TargetLeftRunning), for the client to end; Dispose never kills as cleanup.
                bool detachedFirst = false;
                if (_ownsTarget && !TargetHasExited)
                {
                    // FINDING 110: the debugger detaches BEFORE the target is asked to exit. Until 2026-11-16 this
                    // branch released the stop (Continue) and sent SIGTERM with every breakpoint active and the
                    // debugger attached; the target could hit a breakpoint or end a thread while it died, and mscordbi's
                    // event thread then waited for ever on a read of the dead target, holding the DAC lock, so every
                    // later attach and launch in this process hung (finding 100's cascade). Measured on macbook under CPU
                    // load: 15 of 40 runs of the integration suite hung with the old order, 0 of 40 with this one.
                    //
                    // DetachSynchronized is the sequence the Borrowed path and DetachLeaveRunning use (finding 89, probes
                    // 62/62b): synchronize, deactivate the breakpoints, Detach. mscordbi resumes the target on Detach, so
                    // it runs free and un-debugged when SIGTERM reaches it, and the signal is handled as in any process
                    // (the reason the old order released the stop first, ADR-008 Increment 1b, holds without it). The
                    // target's end is still observed: ProcessLifetime watches the child, not the debugger.
                    //
                    // The cost: Detach needs the target's runtime to answer the synchronize request. A target whose
                    // runtime cannot answer holds this call for DetachAnswerBound; the debugger is then lost, and the catch
                    // below ends the target. drhook_kill (Abandon) does it at once, because it asks the target nothing.
                    try
                    {
                        DetachSynchronized();
                        detachedFirst = true;
                        _detachedFromOwnedTarget = true;
                    }
                    catch (DebuggerLostException)
                    {
                        // The debugger was lost during this teardown. Nothing more is called on mscordbi (the catch below
                        // roots the session), so the owned target is ended with the OS, as in the debugger-lost branch
                        // above; it would otherwise be left running with nobody to end it.
                        try { KillThroughOs(); } catch { /* best effort: it may be gone */ }
                        throw;
                    }

                    // ADR-016 6.2: the request the target may honour, then its answer. A target still running when the
                    // bound expires is left running for the client to end (KillLeftRunningTarget), never killed here:
                    // a forced end is never the fallback of an ordinary one (principle 4). ADR-008's Decision 1 killed it.
                    // A target with no exit request (on Windows an attached one, ADR-016 6.4) is left running at once.
                    string? request = ExitRequest;
                    bool exited;
                    if (request is null) exited = TargetHasExited;
                    else
                    {
                        try { exited = RequestExit(_naturalExitTimeout); }
                        catch { exited = TargetHasExited; }
                    }

                    if (!exited)
                    {
                        if (request is not null)
                        {
                            _sink.OnAnomaly(new EngineAnomaly(
                                DateTimeOffset.UtcNow, AnomalyKind.TargetLeftRunning, "mcp-request",
                                "DebugSession.Dispose (exit request unanswered)",
                                Observed: $"target {_targetProcess.Id} was still running {_naturalExitTimeout.TotalMilliseconds}ms after {request}, sent after the detach; left running, not killed (ADR-016 6.2)",
                                Expected: $"target completes its work and exits on {request} (well-implemented process lifecycle)",
                                Context: new Dictionary<string, string>
                                {
                                    ["pid"] = _targetProcess.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                                    ["timeoutMs"] = _naturalExitTimeout.TotalMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
                                }));
                        }
                        _targetLeftRunning = true;
                    }
                }
                else if (!_ownsTarget)
                {
                    // FINDING 66 follow-up: for Borrowed sessions, the target may have been killed
                    // externally microseconds before this Dispose ran. Process.HasExited can lag the
                    // actual death by tens of milliseconds (OS hasn't reaped yet / waitpid not
                    // collected). A small pre-check settle lets HasExited propagate so the death-
                    // detection below makes the correct routing decision. For Owned, KillSettleMs
                    // already covered this window in TryKillTargetAndSettle above.
                    Thread.Sleep(BorrowedDeathCheckSettleMs);
                }

                // FINDING 66 — target-death detection: if the target has exited (external Kill,
                // user force-quit, OOM killer, target crash, container shutdown; OR substrate's own
                // kill-first above for OWNED), mscordbi's RC event thread is mid-processing the
                // exit-work-item (delivering ExitProcess, dispatching final callbacks, releasing RC
                // state). The substrate's Quiesce/Continue calls from the main thread would race
                // that exit-work and SIGSEGV mscordbi on macOS-arm64 (Probe 44 phase C / Probe 47
                // evidence). Skip the active protocol pushes (Quiesce, the old pre-detach resume) and
                // add an explicit exit-work-completion settle before Detach. Detach itself is still
                // necessary: it releases the CCW reference from mscordbi's side, which is the
                // safety precondition for the later _callback.Dispose (which frees the CCW's
                // native vtable + GCHandle backing memory). Without Detach, a dispatch in flight
                // when _callback.Dispose runs would UAF the freed CCW memory.
                bool targetDead = _targetProcess is not null && TargetHasExited;

                if (detachedFirst)
                {
                    // Already detached before the exit request (finding 110): mscordbi has neutered its process object,
                    // so the target's end raises no callback and there is no exit work to settle or detach again.
                }
                else if (targetDead)
                {
                    // Dead-target path: let mscordbi's RC event thread complete exit-work-item
                    // processing before our Detach unwinds the same internal state. 200 ms is
                    // empirically comfortable on macOS-arm64; well above mscordbi's exit-work
                    // duration (sub-millisecond for typical processes) and well inside Dispose
                    // budget. The KillSettleMs for OWNED above already covered 100 ms of this
                    // window; this is additive belt-and-braces for external-death scenarios that
                    // bypass that path.
                    // The pump is joined first, as before ADR-016 6.6: with no Stop of the session's own outstanding,
                    // its Continue of a stop it holds would send the gone target a request that waits for an answer
                    // (finding 105).
                    _pump.Dispose();
                    Thread.Sleep(ExitWorkSettleMs);
                    Detach();
                }
                else
                {
                    // Live-target path: synchronize before Detach so mscordbi's RC event thread is
                    // not mid-flush of queued callbacks when Detach tears down the shim (finding 14).
                    // Stop() synchronizes the process: it blocks until any in-flight dispatch
                    // completes and the debuggee is halted; Detach from the synchronized state is
                    // the probe-05-validated safe path.
                    //
                    // FINDING 89: the Borrowed branch used to pre-resume here (TryResumeForDetach) so Detach would
                    // unwind against a RUNNING target (probe 12's exit-race recipe). But Detach REQUIRES a
                    // synchronized process: once the Continue counter reaches zero an idle target really is running
                    // (mscordbi answers the extra Continue with CORDBG_E_SUPERFLOUS_CONTINUE, not S_FALSE), Detach
                    // fails CORDBG_E_PROCESS_NOT_SYNCHRONIZED, the CordbProcess leaks, and when the target later
                    // exits mscordbi's ExitProcessWorkItem runs against our freed callback — SEGV of the HOST. It
                    // only "worked" for targets busy enough to re-synchronize on a fresh callback before Detach.
                    // Probe 62 found the same failure for the Owned leave-running path and fixed it THERE; this
                    // branch was the drifted copy. One sequence now serves both. A target that exits at the very
                    // instant of Detach is the residual narrow race; an already-exited target takes the dead-target
                    // branch above (finding 66).
                    DetachSynchronized();
                }

                // Detached (or detached first, above): mscordbi dispatches nothing more, so the pump can end (ADR-016
                // 6.6). Joined before Terminate, since its worker drives controller.Continue.
                _pump.Dispose();

                ReleaseTheDebugger("Dispose");
            }
            catch (DebuggerLostException)
            {
                // The loss arrived during this teardown and a guarded step (ClearBreakpoints, Detach) refused:
                // nothing more is called or released. Root the session so its wrappers are never collected. The pump
                // makes no native call once the loss is recorded.
                _pump.Dispose();
                lock (s_lostSessions) s_lostSessions.Add(this);
            }
        }

        // Managed resources only: the PDB readers.
        foreach (SymbolReader? reader in _symbols.Values) reader?.Dispose();
        _symbols.Clear();

        // An owned target this Dispose detached from before it ended (finding 110) is no longer reaped by mscordbi's PAL,
        // which reaps only a child it still debugs (finding 87). Unreaped, every launched target that drhook_stop ended
        // stayed a zombie of this process (seen on zbook, 2026-11-20). So it is reaped once its end has been read.
        if (_detachedFromOwnedTarget) ReapDetachedChildWhenEnded();

        if (_targetLeftRunning)
        {
            // ADR-016 6.2: the owned target runs on, un-debugged. Its console pipes stay open: it still holds their
            // write ends, and closing the read ends would EPIPE or SIGPIPE it on its next write (as in DetachLeaveRunning).
            // The Process handle is kept: KillLeftRunningTarget kills through it, and on Windows it is the target's
            // identity.
            return;
        }

        // ADR-011 D2: close the console-drain pipes and join the discard threads. The Owned target is
        // dead by now, so the threads have already hit EOF; closing unblocks any
        // still-pending read and the brief join lets them exit. No-op when no console drain was started.
        if (_consoleStdoutFd >= 0) { Interop.PosixSpawn.Close(_consoleStdoutFd); _consoleStdoutFd = -1; }
        if (_consoleStderrFd >= 0) { Interop.PosixSpawn.Close(_consoleStderrFd); _consoleStderrFd = -1; }
        _consoleStdoutPipe?.Dispose();
        _consoleStderrPipe?.Dispose();
        _consoleStdoutDrain?.Join(TimeSpan.FromMilliseconds(200));
        _consoleStderrDrain?.Join(TimeSpan.FromMilliseconds(200));

        // Release substrate's Process handle (finding 64). The OS process is already
        // dead (it ended on its exit request, or Abandon killed it) or was never substrate's
        // to kill (Borrowed). Dispose just releases the managed handle.
        CloseTheTargetsHandle();
    }

    /// <summary>Close DrHook's own handle of the target, unless the session is kept for the process's life because mscordbi still holds its callback object: a lost
    /// debugger's, or one whose detach was refused. mscordbi calls that object when the target ends, and the callback asks whether it has (<see cref="TargetHasExited"/>), which
    /// on Windows is read from this handle. Closed, it threw on mscordbi's thread and ended the debugger's process (2026-12-23, LaunchRepeatedTest).</summary>
    private void CloseTheTargetsHandle()
    {
        lock (s_lostSessions)
            if (s_lostSessions.Contains(this)) return;
        _targetProcess?.Dispose();
    }

    /// <summary>The last of a session's end, after the detach and the pump's end: ICorDebug is terminated, and every reference
    /// and the callback object are released. Not after a detach that was refused: mscordbi then still holds the process and
    /// the callback object, and calls it when the target ends, which crashed the debugger (findings 89, 137, 142). The
    /// session is kept for the process's life instead, as a lost debugger's is.</summary>
    private void ReleaseTheDebugger(string end)
    {
        if (DetachRefused is not null)
        {
            lock (s_lostSessions) s_lostSessions.Add(this);
            return;
        }

        int terminateHr = _cordbg.Terminate();
        if (terminateHr < 0)
        {
            // EA capture (UnexpectedHResult): Terminate failed. Continuing teardown — refs still
            // get released, but the anomaly signals mscordbi state may be inconsistent post-Dispose.
            _sink.OnAnomaly(new EngineAnomaly(
                DateTimeOffset.UtcNow, AnomalyKind.UnexpectedHResult, "mcp-request", $"Terminate ({end})",
                Observed: $"HRESULT 0x{terminateHr:X8}",
                Expected: "S_OK (ICorDebug fully torn down)",
                Context: new Dictionary<string, string> { ["hresult"] = $"0x{terminateHr:X8}" }));
        }

        // Release our breakpoint refs now that the runtime has dropped the breakpoints. No need to
        // deactivate first — Terminate already invalidated them; ClearBreakpoints is for live removal.
        foreach (BreakpointEntry e in _breakpoints)
            foreach (Place place in e.Places) place.Release();
        _breakpoints.Clear();
        if (_stepper != 0) { RuntimeNavigation.Release(_stepper); _stepper = 0; } // the target ended during its step
        lock (_stepGate) _stepBreakpoints.Forget();
        if (_held is { } ended) { RuntimeNavigation.Release(ended.Eval); RuntimeNavigation.Release(ended.Thread); _held = null; } // the target ended with an eval held

        if (_pProcess != 0) { Marshal.Release(_pProcess); _pProcess = 0; }
        if (_pUnknown != 0) { Marshal.Release(_pUnknown); _pUnknown = 0; }

        // The detach has made mscordbi release the callback object, so its memory can go.
        _callback.Dispose();
        _dbgShim.Dispose();
        GC.KeepAlive(_cordbg);
        GC.KeepAlive(_controller);
    }

    /// <summary>Unix: reap an owned target this session detached from, once its end has been read: whether it ended on
    /// its exit request, or was left running (<see cref="TargetLeftRunning"/>) and ends later. Its exit status is read
    /// first by ObserveEnd's wait, which does not reap, so <see cref="TargetExitWithin"/> still reports it; a waitpid
    /// already waiting would race that read. The reap holds the gate <see cref="KillLeftRunningTarget"/> holds, so the
    /// target's PID stays its own until any kill has checked it. Only a target whose end the wait read is reaped: it is
    /// then a zombie, so the reap returns at once. One whose end is unknown (not this process's child, or the read
    /// failed) is left alone, rather than waited for with the gate held.</summary>
    private void ReapDetachedChildWhenEnded()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        int pid = ProcessId;
        _targetExit.ContinueWith(ended =>
        {
            if (ended.Result.Kind == TargetExitKind.Unknown) return;
            lock (_leftRunningGate) Interop.PosixSignals.ReapChild(pid);
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    private static void ThrowIfFailed(int hr, string operation)
    {
        if (hr < 0)
            throw new DebugEngineException(operation, hr);
    }
}

/// <summary>What <see cref="DebugSession.Abandon"/> did (ADR-016 6.3).</summary>
public enum AbandonOutcome
{
    /// <summary>The target was held at a stop, so no debugger request was in flight, and was then killed.</summary>
    KilledWhileStopped,
    /// <summary>The target did not stop within the bound and was killed while running. The debugger may be left hung
    /// (findings 100, 105).</summary>
    KilledWhileRunning,
    /// <summary>The target had ended before the kill; nothing was sent.</summary>
    TargetAlreadyEnded,
    /// <summary>The session was already disposed; nothing was done.</summary>
    SessionAlreadyEnded,
}

/// <summary>Raised when an ICorDebug operation returns a failure HRESULT.</summary>
public sealed class DebugEngineException : Exception
{
    public DebugEngineException(string operation, int hresult)
        : base($"{operation} failed (HRESULT 0x{hresult:X8}).")
        => HResult = hresult;
}

/// <summary>A launch that failed, with every fact the operating system gave: the step that failed and why, and, when a
/// target was spawned, its pid, how it ended (<see cref="TargetExit"/>) and what it wrote to stdout and stderr before
/// it ended. A failed launch leaves no process behind: the target is ended if it still runs, and reaped.
/// Before 2026-11-07 a failed launch reported only an HRESULT: E_FAIL for a program that could not be spawned, and E_FAIL
/// after the full 30 s startup timeout for a target that had exited at once, which then stayed a zombie.</summary>
public sealed class LaunchFailedException : Exception
{
    /// <summary>The most bytes kept of each of the target's streams: bounds what the operator reads.</summary>
    public const int OutputBytes = 4096;

    public LaunchFailedException(string step, int hresult, string reason, int? processId, TargetExit? targetExit, string stdout, string stderr)
        : base(Describe(step, reason, targetExit, stderr))
    {
        HResult = hresult;
        Step = step;
        Reason = reason;
        ProcessId = processId;
        TargetExit = targetExit;
        Stdout = stdout;
        Stderr = stderr;
    }

    /// <summary>The launch step that failed: <c>program lookup</c> (macOS and Linux, before anything is spawned),
    /// <c>posix_spawn</c>, <c>CreateProcess</c>, <c>RegisterForRuntimeStartup</c> or <c>runtime startup</c>.</summary>
    public string Step { get; }
    /// <summary>Why it failed, as the step reported it.</summary>
    public string Reason { get; }
    /// <summary>The spawned target's pid; null when nothing was spawned.</summary>
    public int? ProcessId { get; }
    /// <summary>How the target ended; null when nothing was spawned, or its end was not read within the bound.</summary>
    public TargetExit? TargetExit { get; }
    /// <summary>What the target wrote to stdout before it ended, up to <see cref="OutputBytes"/>.</summary>
    public string Stdout { get; }
    /// <summary>What the target wrote to stderr before it ended, up to <see cref="OutputBytes"/>.</summary>
    public string Stderr { get; }

    private static string Describe(string step, string reason, TargetExit? targetExit, string stderr) =>
        $"{step} failed: {reason}." +
        (targetExit is { } exit ? $" The target {exit.Description}." : "") +
        (stderr.Trim() is { Length: > 0 } written ? $" It wrote to stderr: {written}" : "");
}

/// <summary>Raised when an operation that would call ICorDebug is asked of a session whose debugger is lost
/// (<see cref="StopReason.DebuggerLost"/>): mscordbi sent <c>ICorDebugManagedCallback.DebuggerError</c>, after which only
/// <c>ICorDebugProcess::GetID</c> may be called, the target ended and mscordbi delivered no <c>ExitProcess</c> within
/// <see cref="DebugSession.ExitDeliveryBound"/>, or it did not answer the requests of a detach within
/// <see cref="DebugSession.DetachAnswerBound"/>. The operation was not attempted.</summary>
public sealed class DebuggerLostException : InvalidOperationException
{
    /// <summary>What an unanswered detach may have for a cause, for a reply: the limit itself says only that no answer came.</summary>
    public const string WhyADetachIsNotAnswered =
        "Why is not known: something may hold the process, such as a signal or a frozen container, its launch may not have got under way (finding 125), " +
        "or its runtime may stand in a stall that ends by itself, which has taken up to 37 s (finding 129).";

    /// <summary>What is known of why a target does not halt when asked, for a reply.</summary>
    public const string WhyAHaltIsNotAnswered =
        "Why is not known: something may hold the process, such as a signal or a frozen container, or its runtime may be unable to bring its threads to a halt, " +
        "or stand in a stall that ends by itself, which has taken up to 37 s (finding 129).";

    /// <summary>Why the target of <paramref name="lost"/> did not halt, for a reply: the thread that keeps it from halting where one was read,
    /// and otherwise what is known in general.</summary>
    public static string WhyNoHalt(StopInfo lost) => lost.ThreadAtNoInstruction?.Says ?? WhyAHaltIsNotAnswered;

    /// <summary>Why an undelivered exit is given up after so short a time, for a reply.</summary>
    public const string WhyNoLongerWait =
        "Wherever it was measured, it came within 175 ms or not within 30 s (findings 104 to 106), so DrHook waits no longer.";

    public DebuggerLostException(string operation, StopInfo lost)
        : base(lost.DebuggerError is { } error
            ? $"{operation} refused: the debugger lost the process (DebuggerError errorHR 0x{error.ErrorHResult:X8}, " +
              $"errorCode {error.ErrorCode}). Debugging services for it are disabled; only ICorDebugProcess::GetID may be called. " +
              "End the session."
            : lost.DetachNotAnswered
            ? $"{operation} refused: the debugger lost the process. It did not answer the requests of a detach within " +
              $"{DebugSession.DetachAnswerBound.TotalSeconds:0} s. {WhyADetachIsNotAnswered} " +
              "No further native call is made. End the session."
            : lost.HaltNotAnswered
            ? $"{operation} refused: the debugger lost the process. It did not halt within {DebugSession.HaltAnswerBound.TotalSeconds:0} s when DrHook asked it to " +
              $"while an evaluation ran. {WhyNoHalt(lost)} No further native call is made. End the session."
            : lost.ThreadAtNoInstruction is { } thread
            ? $"{operation} refused: the debugger lost the process. {thread.Says} No further native call is made. End the session."
            : $"{operation} refused: the debugger lost the process. It has ended, as the operating system shows it, and " +
              $"mscordbi delivered no ExitProcess within {DebugSession.ExitDeliveryBound.TotalSeconds:0} s. {WhyNoLongerWait} " +
              "No further native call is made. End the session.")
    {
        Operation = operation;
        Error = lost.DebuggerError;
    }

    /// <summary>The refused operation.</summary>
    public string Operation { get; }

    /// <summary>What <c>DebuggerError</c> reported; null when the loss was the undelivered exit or the unanswered detach.</summary>
    public DebuggerErrorInfo? Error { get; }
}

/// <summary>Raised when an operation that would call ICorDebug is asked of a session whose target has ended, as the
/// operating system shows it (finding 140). The operation was not attempted. <see cref="DebugSession.End"/> and
/// <see cref="DebugSession.WaitForStop(TimeSpan)"/> tell the end, and <see cref="DebugSession.TargetExitWithin"/> how it
/// came.</summary>
public sealed class TargetEndedException : InvalidOperationException
{
    public TargetEndedException(string operation)
        : base($"{operation} refused: the target has ended. End the session.") => Operation = operation;

    /// <summary>The refused operation.</summary>
    public string Operation { get; }
}

/// <summary>Outcome of a function evaluation.</summary>
public enum EvalStatus
{
    /// <summary>The eval completed; the result value was returned.</summary>
    Completed,
    /// <summary>The evaluated code threw an exception.</summary>
    ThrewException,
    /// <summary>The evaluated code did not return within the limit, and the abort DrHook asked for ended it: its thread is
    /// back where the eval began, and the session is at that stop again (ADR-020 D3). What the code was doing is in the
    /// session's log.</summary>
    Aborted,
    /// <summary>The evaluated code did not return within the limit, and the abort did not end it: the eval is held, its
    /// thread in that code, and the target is halted (<see cref="DebugSession.HeldEvaluation"/>, ADR-020 D4).</summary>
    Held,
    /// <summary>The runtime refused the eval at its setup; the session's log gives the HRESULT (ADR-020 D1).</summary>
    Refused,
    /// <summary>The target ended while the eval ran.</summary>
    TargetEnded,
    /// <summary>A chain of members, <c>order.Customer.Name</c>, met a null before its end, and no <c>?.</c> there.</summary>
    NullOnTheWay,
    /// <summary>The eval could not be set up: the method or member did not resolve, or the stop names no thread (a Pause
    /// stop, the entry-module hold), or an eval is held on the stop's thread.</summary>
    SetupFailed,
}

/// <summary>Immutable snapshot of a stop's locals/arguments for a conditional-breakpoint predicate.</summary>
internal sealed class EvalContext : IEvalContext
{
    public EvalContext(IReadOnlyList<LocalValue> locals, IReadOnlyList<ArgumentValue> arguments)
    {
        Locals = locals;
        Arguments = arguments;
    }

    public IReadOnlyList<LocalValue> Locals { get; }
    public IReadOnlyList<ArgumentValue> Arguments { get; }
}
