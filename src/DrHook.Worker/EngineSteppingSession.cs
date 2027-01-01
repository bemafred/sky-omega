// EngineSteppingSession — a debug session as the MCP tools run it: the session's tools, their JSON results, the braid
// and the debug-state publisher (ADR-012), over SkyOmega.DrHook.Engine.DebugSession. It runs in drhook-worker, the
// debugger's own process (ADR-016 6.7): drhook-mcp starts a worker per session and relays the session's tools to it,
// and the worker forwards every record its sinks get (anomalies, logpoint output, console output) to drhook-mcp, whose
// buffers the drain tools read. The integration suite drives it in its own process.
//
// It replaced SteppingSessionManager (the netcoredbg-DAP-backed one in src/DrHook/Stepping/, retired at 1.8.2), and
// moved from DrHook.Mcp into the worker on 2026-11-21.
//
// One session at a time. drhook_attach / drhook_launch create the session; drhook_stop, drhook_detach and drhook_kill
// end it; other tools require IsActive.
//
// JSON shapes preserved at the TOP-LEVEL key level (status, operation, step, currentState,
// stoppedReason, hypothesis, prompt, metrics). Inner shapes (currentState, variables) carry
// engine-derived data — richer than the old DAP-via-JSON shape, but the top-level keys are
// compatible so existing MCP consumers don't break. The `metrics` block is currently a stub
// (the EventPipe-based gathering used by the old session manager is a separate concern that the
// snapshot tool already serves directly).
//
// Phase 3 close (finding 51): retires the netcoredbg dependency from the stepping path. The snapshot
// and processes tools' EventPipe code moved into DrHook.Engine (finding 52), and src/DrHook/ was
// retired at 1.8.2.

using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Engine.Interop;
using SkyOmega.DrHook.Engine.Monitoring;
using SkyOmega.DrHook.Engine.Transport;
using SkyOmega.DrHook.Viz;
using SkyOmega.DrHook.Wire;

namespace SkyOmega.DrHook.Worker;

public sealed class EngineSteppingSession : IDisposable
{
    private DebugSession? _session;
    // Owned targets that ran on after their session's end (ADR-016 6.2): their ended sessions, so drhook_kill can still end them
    // through DebugSession.KillLeftRunningTarget, which checks each target's identity. Pruned as they end.
    private readonly List<DebugSession> _leftRunning = new();
    private string _sessionHypothesis = "";
    private string _targetVersion = "unknown";
    private int _stepCount;
    private int _targetPid;
    // _launchedProcess removed (finding 64) — DebugSession.Launch now acquires its own
    // Process handle and kill-firsts internally on Dispose. EngineSteppingSession no
    // longer manages target lifecycle directly.
    // What is armed is the engine's to say: DebugSession.ListBreakpoints and ListExceptionFilters, each entry by its kind.
    // Until 2026-12-15 this session kept maps of its own beside them, by file:line, by function name and by id. They
    // drifted: a second breakpoint at a key replaced the first's id there, so drhook_break_clear left the first armed
    // (DrHook audit, item 10; before it, ADR-013's finale finding and the audit's item 4).

    // Per-breakpoint-id presentation Specs — the string form the agent originally supplied. The
    // substrate compiles Spec → BreakpointPolicy (delegates); the MCP layer keeps the Spec around
    // so list/inspection tools can show the agent what they configured rather than opaque
    // delegate references. ADR-010 Increment 6 deliverable 2.
    private readonly Dictionary<int, BreakpointPolicySpec> _policySpecs = new();

    // The session's recent records, read for the snapshots the publisher sends (Peek): substrate anomalies (ADR-007
    // Phase 1), logpoint output and a launched debuggee's console output (ADR-011 D3). The drain tools read drhook-mcp's
    // copies, which get every record through the records sink given to the constructor (ADR-016 6.7). _sink fans every
    // channel to all of them: the surface-agnostic seam (ADR-011 D5).
    private readonly BoundedAnomalySink _anomalies = new(BoundedAnomalySink.SessionCapacity);
    private readonly BoundedLogSink _logs = new(BoundedLogSink.SessionCapacity);
    private readonly BoundedConsoleSink _console = new(BoundedConsoleSink.SessionCapacity);

    // ADR-012 Phase 2: the debug-state transport — a 4th sink on the composite. It observes the live delta
    // stream via the fan-out (no-ops while not running), and the session driver pushes a fresh snapshot after
    // each stop (PublishTransportSnapshot). Human-launched views connect to the rendezvous socket. Started per
    // session (StartTransport, on attach/launch), stopped in CleanupSession; killing a view never affects the
    // session, and the driver owns snapshot capture so there is no transport<->stepping race.
    private readonly DebugStateServer _transport = new(WireRendezvous.DefaultSocketPath());
    private readonly IDebugEventSink _sink;

    // The CURRENT stop: recorded at the single stop chokepoint (PublishTransportSnapshot) — independent of whether
    // the transport bound — and cleared at every release (Resume / step), so it means "stopped NOW", not "stopped
    // at some point". drhook_snapshot_image renders null as "running"; drhook_capture_visual and the UI-liveness
    // job require a real stop (func-eval needs a synchronized target).
    private StopInfo? _lastStop;

    // A target that runs with no request waiting for its next stop: after a continue that did not wait, or a wait that
    // ran out of time. The worker watches it between requests (WatchWhileRunning), on the thread that runs them, so the
    // stops the session resumes by itself (a logpoint, a hit of a removed breakpoint, a handled exception with no
    // filter armed) are resumed, and the target runs as the continue said. A stop for the operator that comes then is
    // held, and the next continue, step or pause reports it instead of acting. Until 2026-12-15 nobody waited: the target
    // stayed held at the first such stop, while the reply and the views said it ran (DrHook audit, item 1).
    private bool _watching;
    private StopInfo? _heldStop;

    // The monitor beside the session (ADR-019): the target's GC events, summarized in every reply that carries metrics. Null
    // when it could not be opened, and then _monitorWhyNot says why. _stoppedAt is when the target last stopped, for the
    // summary to wait for the events from before it (GcMonitor.BatchArrival).
    private GcMonitor? _monitor;
    private string? _monitorWhyNot;
    private long? _stoppedAt;

    /// <summary>How long opening the monitor may take. It took up to 51 ms on omega (probes 131 and 132); at a launch the
    /// target's runtime is held meanwhile, for at most 15 s (DbgShim).</summary>
    private static readonly TimeSpan MonitorOpenBound = TimeSpan.FromSeconds(5);

    /// <summary>How long a session's end waits for the monitor's last events, which the runtime sends as it exits.</summary>
    private static readonly TimeSpan MonitorEndBound = TimeSpan.FromSeconds(1);

    // The UI-liveness plan to verify with when this session leaves its target running, set by a SUCCESSFUL
    // drhook_capture_visual whose framework the dispatcher-drain job is validated for (Avalonia — probe 88). Null =
    // no check owed. The post-capture UI-thread hang (1 in 41, root cause unreproduced) appeared AFTER detach, so
    // the release paths queue a job while still stopped and read the verdict once the target runs free.
    private UiLivenessPlan? _uiLivenessPlan;

    /// <summary>How long a released target's UI thread gets to drain the liveness job. Basis (probe 88, 2026-10-03):
    /// an idle Avalonia app drained within the first 50 ms poll; managed and native hangs never drained. 3 s
    /// leaves room for a busy UI thread to finish the job it is running first.</summary>
    private static readonly TimeSpan UiLivenessDrainTimeout = TimeSpan.FromSeconds(3);

    // Reused source-window reader for the image projection's source-on-step pane (an internal bounded cache, like
    // the console view's). Reading source from disk is sound — the MCP server is co-located with the target.
    private readonly SourceWindowReader _sourceReader = new();

    /// <summary>A session whose records also go to <paramref name="records"/> as they happen: every anomaly, logpoint
    /// record and console chunk, the engine's and the session's own. drhook-worker forwards them to drhook-mcp.</summary>
    public EngineSteppingSession(IDebugEventSink records)
    {
        _sink = new CompositeEventSink(_anomalies, _logs, _console, _transport, records);
    }

    public bool IsActive => _session is not null;

    /// <summary>The active session's target, 0 without one.</summary>
    public int TargetPid => _targetPid;

    /// <summary>Whether the active session launched its target (Owned) rather than attached to it.</summary>
    public bool OwnsTarget => _session?.OwnsTarget ?? false;

    /// <summary>Raised as soon as the session has a target, before it runs to its breakpoint: its PID, its start time
    /// (<see cref="DebugSession.TargetStart"/>, null on Windows) and whether the session owns it. drhook-worker tells
    /// drhook-mcp, which needs the target's identity if it must discard the worker (ADR-016 6.7).</summary>
    public event Action<int, long?, bool>? TargetKnown;

    /// <summary>Raised from the one place where a stop is recorded (<see cref="PublishTransportSnapshot"/>): the stop, or
    /// null when the target was released to run, and the stop's top frame when it could be read.</summary>
    public event Action<StopInfo?, string?>? StopRecorded;

    /// <summary>Why this session's debugger is lost ("DebuggerError", "ExitNotDelivered", "DetachNotAnswered", "HaltNotAnswered" or "ThreadAtNoInstruction", ADR-016 6.8), whether
    /// the session is still open or has just ended on the loss; null while the debugger is usable.</summary>
    public string? DebuggerLostCause => _lostCause ?? CauseOf(_session?.End);
    private string? _lostCause;

    private static string? CauseOf(StopInfo? end) =>
        end is not { Reason: StopReason.DebuggerLost } ? null
        : end.DebuggerError is not null ? "DebuggerError"
        : end.DetachNotAnswered ? "DetachNotAnswered" : end.HaltNotAnswered ? "HaltNotAnswered"
        : end.ThreadAtNoInstruction is not null ? "ThreadAtNoInstruction" : "ExitNotDelivered";

    /// <summary>True while the session waits for its target (a stop, or an evaluation's end); otherwise it does debugger
    /// work. Read from any thread, for drhook-mcp's health requests (ADR-016 6.8).</summary>
    public bool WaitingForTarget => _session?.IsWaitingForTarget ?? false;

    /// <summary>The <see cref="Stopwatch"/> timestamp at which the session last started or ended a wait for its target;
    /// 0 without a session.</summary>
    public long WaitingChangedAt => _session?.WaitingChangedAt ?? 0;

    /// <summary>True while an owned target left running at its session's end (ADR-016 6.2) is still running: drhook_kill can
    /// end it through this session. Read from the operating system.</summary>
    public bool HoldsLeftRunningTarget
    {
        get
        {
            lock (_leftRunning)
            {
                _leftRunning.RemoveAll(s => s.TargetHasExited);
                return _leftRunning.Count > 0;
            }
        }
    }

    // ─── ADR-012 Phase 2 transport plumbing ─────────────────────────────────────────────────────

    /// <summary>Start the debug-state transport for this session — BEST-EFFORT. A bind failure (stale socket,
    /// permissions) must NEVER break debugging: surface it as an anomaly (drained by drhook_drain_anomalies)
    /// and continue without a live view.</summary>
    private void StartTransport()
    {
        try
        {
            _transport.Start();
        }
        catch (Exception ex)
        {
            _sink.OnAnomaly(new EngineAnomaly(DateTimeOffset.UtcNow, AnomalyKind.UnexpectedHResult, "mcp-request",
                "DebugStateServer.Start",
                Observed: $"{ex.GetType().Name}: {ex.Message}",
                Expected: "transport listener bound to the rendezvous socket",
                Context: null));
        }
    }

    /// <summary>Record the current stop and push a fresh self-contained snapshot to connected views. This is the
    /// single stop chokepoint, so it also records <see cref="_lastStop"/> for on-demand capture
    /// (drhook_snapshot_image) — done BEFORE the transport guard, so it holds even when no view/socket is running.
    /// Pushing to views is BEST-EFFORT — a transport fault must never break a debug response. The DRIVER (this MCP
    /// request thread) owns the capture, so views only ever receive immutable snapshots/deltas: there is no
    /// transport↔stepping race (ADR-012 Phase 2). The stream tails are read non-destructively (Peek) so the drain
    /// tools still see them.</summary>
    private void PublishTransportSnapshot(StopInfo? stop)
    {
        _lastStop = stop; // track the current stop regardless of transport state (on-demand image capture)
        _stoppedAt = stop is null ? null : Stopwatch.GetTimestamp();
        if (StopRecorded is { } recorded)
        {
            string? where = null;
            if (stop is { EndsSession: false } && _session is not null)
            {
                try { where = _session.GetStackFrames() is { Count: > 0 } frames ? frames[0] : null; }
                catch (Exception) { /* the stop is still recorded, without its place */ }
            }
            recorded(stop, where);
        }
        if (_session is null || !_transport.IsRunning) return;
        try { _transport.PublishSnapshot(_session.CaptureState(stop, _console.Peek(), _logs.Peek(), _anomalies.Peek())); }
        catch { /* transport is best-effort; never break a debug response */ }
    }

    // A resumed target that is back at a stop within this time is not shown as running. A step normally completes
    // well inside it, and a view told "running" for every step would empty its stack, source and locals panes and
    // fill them again each time.
    private static readonly TimeSpan RunningNotice = TimeSpan.FromMilliseconds(250);

    /// <summary>How long a launch, an attach, a continue and a step wait for the target's next stop. Past it they answer, and the target runs
    /// on, watched: the limit says only that no stop came, and nothing of whether one will. A test sets a shorter one.</summary>
    internal TimeSpan StopWait { get; init; } = TimeSpan.FromMinutes(2);

    // What a launch and an attach answer when their breakpoint was not hit in that time. Until 2026-12-28 a launch ended the program instead, and said only that
    // the time was out: a program that goes on after its exit request ran on, and no reply told of it.
    private string SayNotHitYet(int id, string sourceFile, int line)
    {
        _watching = true;
        string unbound = _session!.ListBreakpoints().Any(b => b.Id == id && b is PendingLineBreakpointInfo)
            ? $" It has not bound: no module loaded so far has code at or after line {line} of {sourceFile} in its PDB; check the path.{SayIfSymbolsAreOfAnotherBuild()}"
            : "";
        return $"The breakpoint at {sourceFile}:{line} was not hit within {StopWait.TotalMinutes:0.##} minutes.{unbound}{SayWhatOptimizingHid()} The target, process {_targetPid}, runs on, watched: " +
               $"drhook_continue waits for its next stop, drhook_pause halts it.{SayIfWaitingOnDebugger()}";
    }

    /// <summary>Whether a target runs that the worker watches between requests (<see cref="_watching"/>).</summary>
    public bool Watching => _watching;

    /// <summary>Watch a running target for at most <paramref name="slice"/>: the session resumes the stops it resumes by
    /// itself, and a stop for the operator is held for the next continue, step or pause. Run between requests, on the
    /// thread that runs them, so the session has one caller.</summary>
    public void WatchWhileRunning(TimeSpan slice)
    {
        if (!_watching || _session is null) return;
        StopInfo? stop;
        try { stop = _session.WaitForStop(slice); }
        catch (Exception ex)
        {
            _watching = false;
            _sink.OnAnomaly(new EngineAnomaly(
                DateTimeOffset.UtcNow, AnomalyKind.WorkerException, "drhook-worker", "WatchWhileRunning",
                Observed: $"{ex.GetType().Name}: {ex.Message}",
                Expected: "the running target's next stop, or none within the slice; the watching ends here",
                Context: new Dictionary<string, string> { ["exceptionType"] = ex.GetType().FullName ?? ex.GetType().Name }));
            return;
        }
        if (stop is null) return;
        _watching = false;
        _heldStop = stop;
        if (!stop.EndsSession) PublishTransportSnapshot(stop);
    }

    /// <summary>The end of a session that is over before <paramref name="operation"/> begins, as its result: the target
    /// ended while it ran with no request waiting for it, or it was killed at a stop, or an evaluation ended it. The
    /// operation does nothing, and the session is torn down. Null while the session goes on, or without one. Asked before
    /// every session tool runs (<see cref="SessionTools"/>). Until 2026-12-23 only a continue, a step, a pause or a stop told
    /// an end that came while the target ran: a launch was refused as "already active", an inspection found nothing, and a
    /// new breakpoint crashed the debugger (finding 140).</summary>
    public string? ReportEnd(string operation, string? hypothesis)
    {
        if (_session is not { } session) return null;
        StopInfo? end = _heldStop is { EndsSession: true } ? _heldStop : session.End;
        // Ended while it ran, with its exit not delivered yet: the wait gives the exit, or the debugger's loss at the bound.
        if (end is null && session.TargetHasExited) end = session.WaitForStop(2 * DebugSession.ExitDeliveryBound);
        if (end is not { EndsSession: true }) return null;
        EmitHypothesis(hypothesis, HypothesisLens.Navigation);
        return RenderSessionEnd(operation, end,
            ended => $"{ended} before this {operation}, which did nothing: the session is over. Drain drhook_drain_log / drhook_drain_console for any final output; start the next session with drhook_launch or drhook_attach.",
            hypothesis);
    }

    /// <summary>Report the stop held while the target ran (<see cref="_heldStop"/>) as <paramref name="operation"/>'s
    /// result: the operation did nothing, and the target is at that stop.</summary>
    private string ReportHeldStop(string operation, StopInfo held, string? hypothesis)
    {
        _heldStop = null;
        JsonObject result = new()
        {
            ["operation"] = operation,
            ["step"] = _stepCount,
            ["assemblyVersion"] = _targetVersion,
            ["stoppedReason"] = MapStopReason(held),
            ["currentState"] = BuildCurrentState(),
            ["metrics"] = MeasureTarget(),
        };
        if (hypothesis is not null) result["hypothesis"] = hypothesis;
        DescribeEvaluations(result, held);
        result["prompt"] = $"A {MapStopReason(held)} stop came while the target ran with no request waiting, so this {operation} did nothing: the target is at that stop now. {(held.Detail is { } detail ? detail + " " : "")}Inspect it, or step or continue from it.";
        return Render(result);
    }

    /// <summary>Do <paramref name="act"/>, a change of the breakpoints, with the watched target halted, and let it run on
    /// (<see cref="DebugSession.WhileHalted"/>). A stop of the target's own that comes first is held, as any that comes
    /// while it runs watched. Until 2026-12-23 the change was made while the target ran (finding 141).</summary>
    private string WhileHalted(string operation, Func<Task<string>> act)
    {
        _watching = false;
        string reply = "";
        StopInfo? stop = _session!.WhileHalted(TimeSpan.FromSeconds(10), () =>
        {
            try { reply = act().GetAwaiter().GetResult(); }
            catch (Exception ex) { reply = Error($"{operation} failed: {ex.GetType().Name}: {ex.Message}"); }
        });
        if (stop is null)
        {
            _watching = true;
            return Error($"The target did not halt within 10 s, so this {operation} did nothing. The pause stays asked, and the target is watched: drhook_continue (waiting) or drhook_pause reports the stop when it comes.{SayIfWaitingOnDebugger()}");
        }
        if (stop.EndsSession) return ReportEnd(operation, hypothesis: null)!;
        if (stop.Reason == StopReason.Pause) { _watching = true; return reply; }
        _heldStop = stop;
        PublishTransportSnapshot(stop);
        return reply;
    }

    /// <summary>Wait for the resumed target's next stop, as <see cref="DebugSession.WaitForStop(TimeSpan, CancellationToken)"/>
    /// does, and tell the views that it runs when it has not stopped again within <see cref="RunningNotice"/>. Without
    /// this a view keeps showing the stop the target left, for as long as the target runs. The running snapshot reads
    /// no target state: no frame is walked, and the breakpoints and their counts are the debugger's own records.
    /// This is the wait whose length the target sets (a launch or attach to its breakpoint, a continue, a step), so it
    /// is the one the request's token ends: the worker cancels it when its end is asked for (ADR-016 6.7, finding 116),
    /// and the request fails with <see cref="OperationCanceledException"/>'s message.</summary>
    private StopInfo? WaitForStopShowingRunning(CancellationToken ct)
    {
        StopInfo? stop = _session!.WaitForStop(RunningNotice, ct);
        if (stop is not null) return stop;
        PublishTransportSnapshot(null);
        // No stop in all that time: a target that runs, or one that can neither halt nor end (finding 180), which is told as what it is.
        return _session.WaitForStop(StopWait - RunningNotice, ct) ?? _session.LookForAThreadAtNoInstruction();
    }

    /// <summary>Render the CURRENT debug-state to a PNG (drhook_snapshot_image): capture the live state, map it to
    /// the wire shape, project it to text through the SHARED <see cref="DebugStateTextRenderer"/> (the same one the
    /// console view uses — so the image is exactly what a view shows, never a forked render), then rasterize. Pure
    /// (engine + viz, no MCP types); the tool layer wraps the bytes in an image content block. Returns null
    /// <c>Png</c> with an explanatory <c>Caption</c> when there is no session or capture fails.</summary>
    public (byte[]? Png, string Caption) RenderCurrentStateImage(string? hypothesis)
    {
        if (_session is null) return (null, "No active stepping session. Launch or attach first.");
        EmitHypothesis(hypothesis, HypothesisLens.Inspection);
        try
        {
            // CaptureState reads the live frame/locals/args; _lastStop supplies the stop reason and the "stopped"
            // flag (null → rendered as running). Same thread as drhook_locals reads on — the established pattern.
            WireSnapshot wire = DebugStateWireMapper.ToWire(
                _session.CaptureState(_lastStop, _console.Peek(), _logs.Peek(), _anomalies.Peek()));

            var text = new StringWriter();
            DebugStateTextRenderer.RenderSnapshot(text, wire, _stepCount, _sourceReader);
            byte[] png = TextImageRenderer.RenderToPng(text.ToString());

            string stop = wire.Position.Stop is { } s ? $", {s}" : "";
            string hint = hypothesis is not null ? $" — hypothesis: {hypothesis}" : "";
            return (png, $"debug-state image: pid={wire.Session.Pid} {wire.Session.Execution}{stop}{hint}");
        }
        catch (Exception ex) { return (null, $"Snapshot image failed: {ex.Message}"); }
    }

    /// <summary>Capture the live GUI debuggee's OWN rendered window to a PNG (drhook_capture_visual) by driving
    /// <see cref="DebugSession.TryEvalRenderCapture"/> at the current stop — cooperation-free, func-evaluating the
    /// target's own render APIs (nothing is added to the target). The debuggee writes the PNG to a temp path (same
    /// machine + user as the server), which we read back and return, then delete. Requires an active session
    /// STOPPED on the thread that should run the render — the operator breaks at a UI-thread site (a timer tick, an
    /// event handler) and continues to it first. Framework type/method names default to Avalonia; override for
    /// WPF/WinUI. Returns null <c>Png</c> with an explanatory <c>Caption</c> (carrying the capture trace) when there
    /// is no session, the target is not stopped, or a step fails.</summary>
    public (byte[]? Png, string Caption) CaptureVisual(
        string? hypothesis, int width, int height,
        string appModule, string appType, string currentGetter, string windowGetterChain,
        string gfxModule, string pixelSizeType, string bitmapType, string renderMethod, string saveMethod)
    {
        if (_session is null) return (null, "No active stepping session. Attach/launch, then break on the UI thread first.");
        if (_lastStop is null) return (null, "Not stopped — drhook_capture_visual needs an active stop on the UI thread (break at a UI-thread site, continue to it, then call this).");
        if (_session.HeldEvaluation is { } held)
            return (null, $"{held.Describe()} A capture is refused while the evaluation is held: its thread is in the evaluated code, and the session is at the halt, which names no thread to run the capture on.{WaysOnFromAHeldEvaluation()}");
        if (_session.StoppedThreadId is null)
            return (null, "This stop names no thread to run the capture on: every thread is halted, and none of the program's own stopped it. " +
                          "Break at a UI-thread site (a timer tick, an event handler), continue to it, then call this.");
        if (width <= 0 || height <= 0) return (null, $"Invalid capture size {width}x{height} — width and height must be positive.");
        EmitHypothesis(hypothesis, HypothesisLens.Inspection);

        string outputPath = Path.Combine(Path.GetTempPath(), $"drhook-capture-{_targetPid}-{_stepCount}.png");
        try { if (File.Exists(outputPath)) File.Delete(outputPath); } catch { /* best effort */ }

        string[] chain = windowGetterChain.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var plan = new RenderCapturePlan(
            appModule, appType, currentGetter, chain,
            gfxModule, pixelSizeType, bitmapType, renderMethod, saveMethod,
            width, height, outputPath);

        string hint = hypothesis is not null ? $" — hypothesis: {hypothesis}" : "";
        EvalStatus status;
        string trace;
        try { status = _session.TryEvalRenderCapture(plan, TimeSpan.FromSeconds(30), out trace); }
        catch (Exception ex) { return (null, $"Visual capture threw: {ex.GetType().Name}: {ex.Message}{hint}"); }

        if (status != EvalStatus.Completed)
        {
            try { if (File.Exists(outputPath)) File.Delete(outputPath); } catch { /* best effort */ }
            if (_session.EvaluationFinding is { } finding && status is not EvalStatus.SetupFailed)
                return (null, $"Visual capture did not complete: {status} (trace: {trace}). {finding}{WaysOnFromAHeldEvaluation()}{hint}");
            return (null, $"Visual capture did not complete: {status} (trace: {trace}){hint}. " +
                          "Stopped on the UI thread? And do the framework type/module names match this app?");
        }

        byte[] png;
        try { png = File.ReadAllBytes(outputPath); }
        catch (Exception ex) { return (null, $"Capture saved but unreadable at {outputPath}: {ex.Message}{hint}"); }
        finally { try { File.Delete(outputPath); } catch { /* best effort */ } }

        // Owe a liveness verdict when the target is released (Avalonia only — the validated dispatcher shape).
        if (appModule.StartsWith("Avalonia", StringComparison.Ordinal)) _uiLivenessPlan = UiLivenessPlan.Avalonia;
        return (png, $"debuggee visual capture: pid={_targetPid}, {width}x{height}, {png.Length} bytes, trace={trace}{hint}");
    }

    // ─── Session lifecycle ────────────────────────────────────────────────────────────────────

    /// <summary>drhook_attach. Without <paramref name="sourceFile"/> and <paramref name="line"/> the target is halted at once, where each of its
    /// threads is (ADR-018): a program that hangs reaches no breakpoint (finding 148).</summary>
    public Task<string> AttachAsync(int pid, string? sourceFile, int? line, string hypothesis, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sourceFile) != line is null)
            return Task.FromResult(Error("sourceFile and line belong together: give both, to run to a breakpoint, or neither, to halt the program at once."));
        if (IsActive) return Task.FromResult(Error("A stepping session is already active. Use drhook_stop first."));
        ResetOutputBuffers(); // new session — drains reflect only this session

        try
        {
            try { _targetVersion = Process.GetProcessById(pid).MainModule?.FileVersionInfo.FileVersion ?? "unknown"; }
            catch { _targetVersion = "unknown"; }

            _sessionHypothesis = hypothesis;
            _stepCount = 0;
            _targetPid = pid;

            // The monitor first: a runtime that a debugger holds does not answer, and without the monitor an attach to a
            // target that starts threads as it collects can fail for want of a synchronized stop (finding 132).
            OpenMonitor(pid);
            _session = DebugSession.AttachHeld(pid, _sink);
            _lostCause = null;
            TargetKnown?.Invoke(pid, _session.TargetStart, false);
            StartTransport(); // a view can now connect; it gets its first snapshot at the first stop below
            EmitHypothesis(hypothesis, HypothesisLens.Navigation); // the session's own hypothesis opens the braid
            // The attach holds the target until the breakpoint is set, so nothing it does after the attach is missed (finding
            // 135). Until 2026-12-21 this waited 5 s for a stop of the target's own first, and until 2026-12-22 it asked for a
            // pause after the attach, which came too late on a loaded machine: a target that waits for a debugger and then
            // works once had its work missed.
            StopInfo? setup = _session.WaitForStop(TimeSpan.FromSeconds(10));

            // The target must be synchronized before ICorDebug inspection (SetBreakpointAtLine ->
            // EnumerateAppDomains). If the attached process exited or never broke within the window,
            // enumerating on an unsynchronized/exited CordbProcess faults inside mscordbi and crashes
            // the server. Guard: return a clean status rather than crash.
            if (setup is null)
            {
                CleanupSession();
                return Task.FromResult(Error(
                    $"The attached process did not reach a synchronized stop within 10s, so {(line is null ? "it could not be halted" : $"the breakpoint at {sourceFile}:{line} could not be armed safely")}. The target may be running without yielding a debugger stop."));
            }
            if (setup.EndsSession)
                return Task.FromResult(RenderSessionEnd("attach", setup,
                    end => $"{end} during attach setup{(line is null ? "" : $", before the breakpoint at {sourceFile}:{line} could be armed")}. Drain drhook_drain_log / drhook_drain_console for any output; start the next session with drhook_launch or drhook_attach.",
                    hypothesis));

            if (sourceFile is null || line is not { } at) return Task.FromResult(HaltTheAttached(pid, hypothesis));

            // Set the initial breakpoint and run to it.
            int id = TrackSourceBreakpoint(sourceFile, at, out string whyNot);
            if (id == 0) return Task.FromResult(Error($"Could not set a breakpoint at {sourceFile}:{line}: {whyNot} The process is attached, and held: set another breakpoint with drhook_break_source and go on with drhook_continue, or let the process go with drhook_detach."));

            // The next stop is the attach's: the breakpoint, or one of the target's own before it, such as its Debugger.Break().
            _lastStop = null; // released — no current stop until the next one arrives
            _session.Resume();
            StopInfo? stop = WaitForStopShowingRunning(ct);
            if (stop is null) return Task.FromResult(Error(SayNotHitYet(id, sourceFile, at)));
            if (stop.EndsSession)
                return Task.FromResult(RenderSessionEnd("attach", stop,
                    end => $"{end} before reaching the breakpoint at {sourceFile}:{line}. Drain drhook_drain_log / drhook_drain_console for any output; start the next session with drhook_launch or drhook_attach.",
                    hypothesis));

            PublishTransportSnapshot(stop);

            JsonObject result = new()
            {
                ["status"] = "attached",
                ["lockedRuntime"] = DebugSession.ProcessRuntimeMajor is { } major ? $".NET {major}" : "unspecified",
                ["pid"] = pid,
                ["assemblyVersion"] = _targetVersion,
                ["breakpoint"] = new JsonObject { ["file"] = sourceFile, ["line"] = line },
                ["hypothesis"] = hypothesis,
                ["stoppedReason"] = MapStopReason(stop),
                ["currentState"] = BuildCurrentState(),
                ["metrics"] = MeasureTarget(),
                ["monitor"] = DescribeMonitor(),
                ["prompt"] = stop.Reason == StopReason.Breakpoint
                    ? $"Attached and stopped at breakpoint. Compare state with hypothesis: \"{hypothesis}\""
                    : stop.Reason == StopReason.BreakpointWithoutPlace
                    ? $"Attached, and stopped ({MapStopReason(stop)}). {stop.Detail} Compare state with hypothesis: \"{hypothesis}\""
                    : $"Attached, and stopped ({MapStopReason(stop)}) before the breakpoint at {sourceFile}:{line}, which is set: drhook_continue runs on towards it. Compare state with hypothesis: \"{hypothesis}\""
            };
            return Task.FromResult(Render(result));
        }
        catch (Exception ex)
        {
            CleanupSession();
            return Task.FromResult(Error($"Failed to launch stepping session: {ex.Message}"));
        }
    }

    // An attach with no breakpoint. The hold at the attach comes before mscordbi has told of the target's threads and modules, so the target is let go and
    // halted again at once, and they are known.
    private string HaltTheAttached(int pid, string hypothesis)
    {
        _lastStop = null;
        _session!.Resume();
        _session.Pause();
        StopInfo? halted = _session.WaitForStop(TimeSpan.FromSeconds(30)) ?? _session.LookForAThreadAtNoInstruction();
        if (halted is null)
        {
            _watching = true;
            return Error($"Attached to process {pid}, and it did not halt within 30 s. It runs on, watched: drhook_pause asks again, drhook_detach lets it go.{SayIfWaitingOnDebugger()}");
        }
        if (halted.EndsSession)
            return RenderSessionEnd("attach", halted, end => $"{end} while it was being halted. Start the next session with drhook_launch or drhook_attach.", hypothesis);
        PublishTransportSnapshot(halted);
        return Render(new JsonObject
        {
            ["status"] = "attached",
            ["lockedRuntime"] = DebugSession.ProcessRuntimeMajor is { } major ? $".NET {major}" : "unspecified",
            ["pid"] = pid,
            ["assemblyVersion"] = _targetVersion,
            ["breakpoint"] = null,
            ["hypothesis"] = hypothesis,
            ["stoppedReason"] = MapStopReason(halted),
            ["currentState"] = BuildCurrentState(),
            ["metrics"] = MeasureTarget(),
            ["monitor"] = DescribeMonitor(),
            ["prompt"] = "Attached, and every thread is halted where it was. drhook_threads shows each one, its stack, and the lock it waits for with its holder; " +
                         $"drhook_locals reads the variables of the thread and frame you name. drhook_continue lets the program run on. Compare with hypothesis: \"{hypothesis}\"",
        });
    }

    /// <summary>drhook_threads (ADR-018): every thread at this stop, its stack, and the lock it waits for with the thread that holds it.</summary>
    public Task<string> ThreadsAsync(string? hypothesis, CancellationToken ct)
    {
        if (_session is null) return Task.FromResult(Error("No active stepping session."));
        if (_watching) return Task.FromResult(Error("The target is running: its threads are read at a stop. drhook_pause halts it where it is; drhook_snapshot shows the threads of a program that runs."));
        EmitHypothesis(hypothesis, HypothesisLens.Inspection);
        try
        {
            ThreadsAtStop all = _session.GetThreads();
            int? own = _session.StoppedThreadId;
            Dictionary<int, StoppedThread> byId = all.Threads.ToDictionary(t => t.Id);
            string Named(int id) => byId.TryGetValue(id, out StoppedThread? t) && t.Name is { } name ? $"{id} \"{name}\"" : $"{id}";
            JsonArray threads = new();
            foreach (StoppedThread t in all.Threads)
            {
                JsonObject thread = new() { ["thread"] = t.Id, ["managedId"] = t.ManagedId, ["name"] = t.Name };
                if (t.Id == own) thread["stoppedHere"] = true;
                if (t.Awaits is { } awaited)
                {
                    JsonObject waits = new() { ["kind"] = awaited.Kind };
                    if (awaited.Type is { } type) waits["type"] = type;
                    if (awaited.Variables.Count > 0)
                    {
                        waits["variables"] = new JsonArray(awaited.Variables.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray());
                        waits["frame"] = awaited.Frame;
                        waits["certain"] = awaited.Certain;
                    }
                    if (awaited.HeldBy is { } holder) waits["heldBy"] = new JsonObject { ["thread"] = holder, ["name"] = byId.TryGetValue(holder, out StoppedThread? h) ? h.Name : null };
                    else if (awaited.Kind != "pulse") waits["heldBy"] = "not known: it was let go just then, or the runtime did not tell";
                    thread["waitsFor"] = waits;
                }
                thread["stack"] = new JsonArray(t.Frames.Take(MaxFramesShown).Select(f => (JsonNode)JsonValue.Create(f.Display)!).ToArray());
                if (t.Frames.Count > MaxFramesShown) thread["framesOmitted"] = t.Frames.Count - MaxFramesShown;
                threads.Add(thread);
            }
            JsonObject result = new() { ["threadCount"] = all.Threads.Count, ["threads"] = threads };
            if (all.WithoutManagedCode > 0) result["withoutManagedCode"] = all.WithoutManagedCode;
            if (all.Omitted > 0) result["threadsOmitted"] = all.Omitted;
            string found = $"{all.Threads.Count} threads with managed code.";
            if (all.Deadlocks.Count > 0)
            {
                result["deadlocks"] = new JsonArray(all.Deadlocks.Select(circle => (JsonNode)new JsonArray(circle.Select(id => (JsonNode)JsonValue.Create(id)!).ToArray())).ToArray());
                found = string.Join(" ", all.Deadlocks.Select(circle => "DEADLOCK: " + string.Join(", ", circle.Select((id, i) => $"thread {Named(id)} waits for a lock that {Named(circle[(i + 1) % circle.Count])} holds")) + "."));
            }
            if (hypothesis is not null) result["hypothesis"] = hypothesis;
            result["prompt"] = $"{found} drhook_locals with a thread and a frame, its index in that stack, reads the variables there." +
                               (hypothesis is null ? "" : $" Compare with hypothesis: \"{hypothesis}\"");
            return Task.FromResult(Render(result));
        }
        catch (Exception ex) { return Task.FromResult(Error($"The threads could not be read: {ex.Message}")); }
    }

    /// <summary>The most frames drhook_threads shows of one thread; the rest are counted.</summary>
    private const int MaxFramesShown = 32;

    public Task<string> LaunchAsync(
        string program, string[] args, string? cwd,
        string sourceFile, int line, string hypothesis,
        Dictionary<string, string>? env,
        CancellationToken ct)
    {
        if (IsActive) return Task.FromResult(Error("A stepping session is already active. Use drhook_stop first."));
        ResetOutputBuffers(); // new session — drains reflect only this session (buffers survive a session's END, reset at its START)

        _sessionHypothesis = hypothesis;
        _targetVersion = "launched";
        _stepCount = 0;

        try
        {
            // ADR-011 Layer 2: tell the engine the entry assembly so it holds at that module's load
            // (modules loaded, before main) and we arm the breakpoint there — so launch works on
            // targets that don't self-stop (no Debugger.Break needed). env overrides are merged onto
            // the inherited environment by the POSIX spawn (BuildChildEnv) — Owned/launch only.
            // The monitor opens while dbgshim holds the target's runtime, before its first collection (ADR-019, probe 131).
            _session = DebugSession.Launch(program, args, cwd, _sink, entryModule: DeriveEntryModule(program, args), env: env, whileRuntimeHeld: OpenMonitor);
            StartTransport(); // a view can now connect; it gets its first snapshot at the first stop below
            EmitHypothesis(hypothesis, HypothesisLens.Navigation); // the session's own hypothesis opens the braid

            // Capture the launched PID for status reporting. DebugSession.Launch (finding 64)
            // now owns the Process handle internally and kill-firsts on Dispose — no separate
            // _launchedProcess management here.
            _targetPid = _session.ProcessId;
            _lostCause = null;
            TargetKnown?.Invoke(_targetPid, _session.TargetStart, true);

            // Setup stop (Debugger.Break() in user code, or the attach-before-main initial stop).
            StopInfo? setup = _session.WaitForStop(TimeSpan.FromSeconds(10));

            string? launchedAgain = _session.UnansweredLaunch is { } first
                ? $"The first launch, process {first}, gave the debugger no answer, or loaded no module, within {DebugSession.LaunchAnswerBound.TotalSeconds:0} s. None of the program's code had run in it. " +
                  "It was ended, and this is the second launch. The .NET runtime is known to do so, rarely, at the start of a debugged process (findings 125 and 171); whether it was that is not known."
                : null;
            string? heldTooShort = _session.StartupHoldRanOut
                ? $"The program's runtime was held at its start for the debugger, for {DebugSession.StartupHold.TotalSeconds:0} s, and let go before the debugger had attached. The program may have run by then, so a breakpoint early in it may have been passed."
                : null;

            // The process MUST be synchronized (stopped) before any ICorDebug inspection. If it ran
            // to completion or never stopped within the setup window, SetBreakpointAtLine ->
            // EnumerateAppDomains would run on an exited/unsynchronized CordbProcess and fault inside
            // mscordbi (null-deref at 0x2a8), taking the whole server down. A debugger must not crash
            // because the debuggee finished — return a clean status instead.
            if (setup is null)
            {
                DebugSession givenUp = _session;
                CleanupSession();
                // A program that is no .NET application of its own starts, and the debugger has it. Here the debugger got no answer.
                if (_lostCause == "DetachNotAnswered")
                    return Task.FromResult(Error(
                        $"The launched process gave the debugger no answer: no first stop within 10 s, and none within {DebugSession.DetachAnswerBound.TotalSeconds:0} s when the debugger let it go. " +
                        $"The debugger was not told that the program's own assembly had loaded, which comes before any of its code.{SayWhatBecameOf(givenUp)} Why it did not answer is not known: the .NET runtime is known to do so, rarely, " +
                        $"at the start of a debugged process (finding 125: about 1 in 1,200 launches where it was seen), and so does a process that something holds. Launch it again.{(launchedAgain is null ? "" : $" {launchedAgain}")}"));
                return Task.FromResult(Error(
                    $"The launched process did not stop before the breakpoint at {sourceFile}:{line} could be set. A launch is held at the load of the program's own assembly, and that did not come within 10 s: check that the program or its .dll argument is the .NET application itself, not a script or a launcher that starts it.{SayWhatBecameOf(givenUp)}"));
            }
            if (setup.EndsSession)
                return Task.FromResult(RenderSessionEnd("launch", setup,
                    end => $"{end} during launch setup (the 10 s setup window), before the breakpoint at {sourceFile}:{line} could be armed. Drain drhook_drain_log / drhook_drain_console for any output; start the next session with drhook_launch or drhook_attach.",
                    hypothesis));

            int id = TrackSourceBreakpoint(sourceFile, line, out string whyNot);
            if (id == 0)
            {
                DebugSession unset = _session;
                CleanupSession();
                return Task.FromResult(Error($"Could not set a breakpoint at {sourceFile}:{line}: {whyNot}{SayWhatBecameOf(unset)}"));
            }

            _lastStop = null; // released — no current stop until the next one arrives
            _session.Resume();
            StopInfo? stop = WaitForStopShowingRunning(ct);
            if (stop is null) return Task.FromResult(Error($"{SayNotHitYet(id, sourceFile, line)} drhook_stop ends it.{(launchedAgain is null ? "" : $" {launchedAgain}")}{(heldTooShort is null ? "" : $" {heldTooShort}")}"));
            if (stop.EndsSession)
                return Task.FromResult(RenderSessionEnd("launch", stop,
                    end => $"{end} before reaching the breakpoint at {sourceFile}:{line}. Drain drhook_drain_log / drhook_drain_console for any output; start the next session with drhook_launch or drhook_attach.",
                    hypothesis));

            PublishTransportSnapshot(stop);

            JsonObject result = new()
            {
                ["status"] = "launched",
                ["lockedRuntime"] = DebugSession.ProcessRuntimeMajor is { } major ? $".NET {major}" : "unspecified",
                ["program"] = program,
                ["args"] = new JsonArray(args.Select(a => (JsonNode)JsonValue.Create(a)!).ToArray()),
                ["assemblyVersion"] = _targetVersion,
                ["pid"] = _targetPid,
                ["breakpoint"] = new JsonObject { ["file"] = sourceFile, ["line"] = line },
                ["hypothesis"] = hypothesis,
                ["stoppedReason"] = MapStopReason(stop),
                ["currentState"] = BuildCurrentState(),
                ["metrics"] = MeasureTarget(),
                ["monitor"] = DescribeMonitor(),
                ["prompt"] = stop.Reason == StopReason.Breakpoint
                    ? $"Launched and stopped at breakpoint. Compare state with hypothesis: \"{hypothesis}\""
                    : stop.Reason == StopReason.BreakpointWithoutPlace
                    ? $"Launched, and stopped ({MapStopReason(stop)}). {stop.Detail} Compare state with hypothesis: \"{hypothesis}\""
                    : $"Launched, and stopped ({MapStopReason(stop)}) before the breakpoint at {sourceFile}:{line}, which is set: drhook_continue runs on towards it. Compare state with hypothesis: \"{hypothesis}\""
            };
            if (launchedAgain is not null) result["launchedAgain"] = launchedAgain;
            if (heldTooShort is not null) result["startupHoldRanOut"] = heldTooShort;
            return Task.FromResult(Render(result));
        }
        catch (LaunchFailedException failed)
        {
            CleanupSession();
            JsonObject failure = new()
            {
                ["step"] = failed.Step,
                ["reason"] = failed.Reason,
                ["hresult"] = $"0x{failed.HResult:X8}",
            };
            if (failed.ProcessId is int failedPid) failure["pid"] = failedPid;
            if (failed.TargetExit is { } exit) failure["targetExit"] = TargetExitToJson(exit);
            if (failed.ProcessId is not null)
            {
                failure["stdout"] = failed.Stdout;
                failure["stderr"] = failed.Stderr;
            }
            return Task.FromResult(Render(new JsonObject
            {
                ["status"] = "error",
                ["message"] = $"Failed to launch program: {failed.Message}",
                ["launchFailure"] = failure,
            }));
        }
        catch (Exception ex)
        {
            DebugSession? failed = _session; // null when the launch itself failed, which leaves no process behind
            CleanupSession();
            return Task.FromResult(Error($"Failed to launch program: {ex.Message}{(failed is null ? "" : SayWhatBecameOf(failed))}"));
        }
    }

    // What became of a launched program whose session DrHook ended itself: read after CleanupSession, for the reply that says why it did.
    private static string SayWhatBecameOf(DebugSession ended) =>
        ended.DetachRefused is { } refused
            ? $" ICorDebug refused to detach (0x{refused:X8}), so process {ended.ProcessId} can be left halted: end it through the operating system."
            : ended.TargetLeftRunning
            ? $" Process {ended.ProcessId} was let go and asked to exit ({ended.ExitRequest}), and still ran {ended.NaturalExitTimeout.TotalSeconds:0.#} s later, so it is left running: end it with drhook_kill, or let it finish."
            : ended.TargetExitWithin(TargetExitWait) is { } exit
            ? $" Process {ended.ProcessId} was ended with the session: it {exit.Description}."
            : $" Process {ended.ProcessId} had not ended {TargetExitWait.TotalSeconds:0} s after the session's end.";

    // drhook_stop — the normal session end (ADR-016 6.2). Owned: Dispose detaches, then asks the target to exit
    // (DebugSession.ExitRequest: SIGTERM, or CTRL+BREAK on Windows, ADR-016 6.4). A target still running after the bound is left running,
    // never killed as cleanup: it is kept here for drhook_kill. Borrowed: Dispose detaches, target left running.
    // Dispatches internally via DebugSession._ownsTarget.
    public Task<string> StopAsync(string hypothesis, CancellationToken ct)
    {
        if (!IsActive) return Task.FromResult(Error("No active stepping session."));
        EmitHypothesis(hypothesis, HypothesisLens.Navigation); // why the session is ended: the braid's last line

        bool owned = _session!.OwnsTarget;
        int pid = _targetPid;
        // ADR-020 D5 (b): ICorDebug cannot detach while an evaluation is held, and a borrowed target is not DrHook's to
        // end, so its stop is refused and the session goes on. A launched one is killed by the teardown (DebugSession.Dispose).
        HeldEvaluation? held = _session.HeldEvaluation;
        if (held is not null && !owned) return Task.FromResult(RefuseEndingWithAHeldEvaluation("stop", held));
        // Borrowed stop leaves the target running — owe the same liveness verdict as drhook_detach. Owned stop ends it.
        (DispatcherDrainSentinel? sentinel, string? livenessNote) = owned ? (null, null) : QueueUiLivenessJob();
        if (!owned && _session.HeldEvaluation is { } heldByTheJob) { sentinel?.Dispose(); return Task.FromResult(RefuseEndingWithAHeldEvaluation("stop", heldByTheJob)); }
        DebugSession session = _session;
        int steps = _stepCount;
        string sessionHypothesis = _sessionHypothesis;
        JsonObject summary = new()
        {
            ["status"] = "stopped",
            ["hypothesis"] = hypothesis,
            ["mode"] = owned ? "owned" : "borrowed",
            ["disposition"] = owned
                ? $"Owned: detached, then the target asked to exit ({session.ExitRequest}, after the detach, ADR-016 6.2)"
                : "Borrowed: detached, target left running",
            ["totalSteps"] = steps,
            ["sessionHypothesis"] = sessionHypothesis,
            ["assemblyVersion"] = _targetVersion,
        };

        CleanupSession();
        string ending = "Borrowed: target left running";
        if (held is not null)
            summary["disposition"] = $"Owned: killed, since an evaluation is held in it and ICorDebug cannot detach while it is (ADR-020): {held.Describe()}";
        if (session.DetachRefused is { } refused)
        {
            summary["status"] = "detachRefused";
            summary["pid"] = pid;
            summary["disposition"] = $"{(owned ? "Owned" : "Borrowed")}: ICorDebug refused to detach (0x{refused:X8}), so the target can be left halted where it was, and nothing resumes it. End it through the operating system, by its pid.";
            ending = $"the detach was refused; target {pid} can be left halted";
        }
        else if (owned && session.TargetLeftRunning)
        {
            // ADR-016 6.2: not killed. CleanupSession has kept it, so drhook_kill can end it after this session is gone.
            summary["pid"] = pid;
            summary["targetLeftRunning"] = true;
            summary["disposition"] = $"Owned: detached, then asked to exit ({session.ExitRequest}); still running {session.NaturalExitTimeout.TotalSeconds:0.#} s later, so left running, not killed (ADR-016 6.2). End it with drhook_kill, or let it finish.";
            ending = $"Owned: target {pid} did not exit on {session.ExitRequest} and is left running; drhook_kill ends it";
        }
        else if (owned)
        {
            TargetExit exit = session.TargetExitWithin(TargetExitWait)
                ?? TargetExit.Unknown($"it had not ended {TargetExitWait.TotalSeconds:0} s after the session's teardown");
            summary["targetExit"] = TargetExitToJson(exit);
            ending = $"Owned: the target {exit.Description}";
        }
        if (CauseOf(session.End) is { } lost)
        {
            summary["status"] = "debuggerLost";
            summary["cause"] = lost;
            summary["pid"] = pid;
            summary["disposition"] = LostWhileEnding(session.End!, pid, owned);
            ending = "the debugger was lost";
        }
        summary["prompt"] = $"Session ended after {steps} step{(steps == 1 ? "" : "s")} ({ending}). " +
                            $"Did the observations confirm or challenge the hypothesis: \"{sessionHypothesis}\"?";
        if (sentinel is not null || livenessNote is not null) summary["uiLiveness"] = ReadUiLivenessVerdict(sentinel, livenessNote, pid);
        return Task.FromResult(Render(summary));
    }

    // drhook_detach — disconnect and LEAVE THE TARGET RUNNING (deliberate). Borrowed: Dispose's Borrowed
    // path detaches without killing. Owned (F-010-2, probes 62/62b): DetachLeaveRunning runs the clean
    // detach (deactivate breakpoints -> Quiesce -> Detach -> Terminate), skipping the kill the Owned
    // Dispose branch issues; the launched target reparents (launchd/PPID=1 on macOS) and keeps running.
    public Task<string> DetachAsync(string hypothesis, CancellationToken ct)
    {
        if (!IsActive) return Task.FromResult(Error("No active stepping session."));
        EmitHypothesis(hypothesis, HypothesisLens.Navigation); // why the session is ended: the braid's last line

        bool owned = _session!.OwnsTarget;
        int pid = _targetPid;
        DebugSession session = _session;
        // ADR-020 D5 (b): a detach is refused while an evaluation is held, launched target or attached.
        if (session.HeldEvaluation is { } held) return Task.FromResult(RefuseEndingWithAHeldEvaluation("detach", held));
        (DispatcherDrainSentinel? sentinel, string? livenessNote) = QueueUiLivenessJob();
        if (session.HeldEvaluation is { } heldByTheJob) { sentinel?.Dispose(); return Task.FromResult(RefuseEndingWithAHeldEvaluation("detach", heldByTheJob)); }
        if (owned)
        {
            // Owned leave-running: explicitly detach-without-kill. Sets DebugSession._disposed, so the
            // CleanupSession -> Dispose below is the idempotent no-op + state reset (the KillAsync pattern).
            try { _session.DetachLeaveRunning(); }
            catch (Exception ex) { sentinel?.Dispose(); return Task.FromResult(Error($"Detach (leave-running) failed: {ex.GetType().Name}: {ex.Message}")); }
        }

        JsonObject summary = new()
        {
            ["status"] = "detached",
            ["hypothesis"] = hypothesis,
            ["mode"] = owned ? "owned" : "borrowed",
            ["disposition"] = owned
                ? "detached, launched target left running un-debugged (substrate reaps it when it exits; reparents to launchd only if the debugger exits first)"
                : "detached, attached target left running un-debugged",
            ["totalSteps"] = _stepCount,
            ["sessionHypothesis"] = _sessionHypothesis,
            ["assemblyVersion"] = _targetVersion,
            ["prompt"] = $"Detached after {_stepCount} step{(_stepCount == 1 ? "" : "s")}; the {(owned ? "launched" : "attached")} target keeps running. " +
                         $"Did the observations confirm or challenge the hypothesis: \"{_sessionHypothesis}\"?"
        };
        CleanupSession();
        if (session.DetachRefused is { } refused)
        {
            summary["status"] = "detachRefused";
            summary["pid"] = pid;
            summary["disposition"] = $"ICorDebug refused to detach (0x{refused:X8}), so the target can be left halted where it was, and nothing resumes it. End it through the operating system, by its pid.";
            summary["prompt"] = $"The detach from target {pid} was refused, and it can be left halted. Drain drhook_drain_anomalies for the record.";
        }
        if (CauseOf(session.End) is { } lost)
        {
            summary["status"] = "debuggerLost";
            summary["cause"] = lost;
            summary["pid"] = pid;
            summary["disposition"] = LostWhileEnding(session.End!, pid, owned);
            summary["prompt"] = $"The debugger was lost while it detached from target {pid}. Drain drhook_drain_anomalies for the record.";
        }
        if (sentinel is not null || livenessNote is not null) summary["uiLiveness"] = ReadUiLivenessVerdict(sentinel, livenessNote, pid);
        return Task.FromResult(Render(summary));
    }

    // The debugger can be lost while the session ends: what drhook_stop and drhook_detach say then. drhook-mcp discards this worker next, so
    // an owned target is ended, and an attached one meets the end of a debugger that has not detached from it (finding 106).
    private static string LostWhileEnding(StopInfo end, int pid, bool owned) =>
        (end.DetachNotAnswered
            ? $"Target {pid} did not answer the debugger's requests to detach within {DebugSession.DetachAnswerBound.TotalSeconds:0} s. {DebuggerLostException.WhyADetachIsNotAnswered}"
            : end.HaltNotAnswered
            ? $"Target {pid} did not halt within {DebugSession.HaltAnswerBound.TotalSeconds:0} s when DrHook asked it to while an evaluation ran. {DebuggerLostException.WhyNoHalt(end)}"
            : end.ThreadAtNoInstruction is { } thread
            ? $"Target {pid} can neither halt nor end. {thread.Says}"
            : $"The debugger lost target {pid} while the session ended ({CauseOf(end)}).") +
        (owned ? " DrHook launched it, so it is ended through the operating system."
         : OperatingSystem.IsWindows() ? " DrHook only attached to it, but Windows ends a process with the debugger that is attached to it."
         : " DrHook only attached to it, so it is left as it is, still attached: once nothing else holds it, it runs to its next debug event and is held there. " +
           "It cannot be debugged again until it restarts.");

    // drhook_kill — forced termination (anomaly path, ADR-016 6.3). The active session: DebugSession.Abandon stops the
    // target, kills it while stopped through the OS (while running if it does not stop within the bound), then tears
    // down; owned and borrowed alike (F-010-1). Without one: a target left running at its session's end (ADR-016 6.2), by its pid
    // when there is more than one.
    public Task<string> KillAsync(string hypothesis, int? leftRunningPid, CancellationToken ct)
    {
        if (!IsActive) return Task.FromResult(KillLeftRunning(hypothesis, leftRunningPid));
        EmitHypothesis(hypothesis, HypothesisLens.Navigation); // why the session is ended: the braid's last line

        bool owned = _session!.OwnsTarget;
        int steps = _stepCount, pid = _targetPid;
        string hyp = _sessionHypothesis, ver = _targetVersion;
        DebugSession session = _session;
        AbandonOutcome outcome;
        try { outcome = _session.Abandon(); }
        catch (Exception ex) { return Task.FromResult(Error($"Kill (Abandon) failed: {ex.GetType().Name}: {ex.Message}")); }
        CleanupSession(); // Abandon already disposed; CleanupSession's Dispose is the idempotent no-op + state reset.
        TargetExit exit = session.TargetExitWithin(TargetExitWait)
            ?? TargetExit.Unknown($"it had not ended {TargetExitWait.TotalSeconds:0} s after the kill");

        string how = outcome switch
        {
            AbandonOutcome.KilledWhileStopped => "was stopped first, then killed through the OS while stopped (ADR-016 6.3)",
            AbandonOutcome.KilledWhileRunning => $"did not stop within {DebugSession.DefaultAbandonStopBound.TotalSeconds:0.#} s, so it was killed while running and attached; the debugger may be left hung (findings 100, 105)",
            AbandonOutcome.TargetAlreadyEnded => "had already ended; nothing was sent",
            _ => "the session had already ended; nothing was done",
        };
        return Task.FromResult(Render(new JsonObject
        {
            ["status"] = "killed",
            ["hypothesis"] = hypothesis,
            ["mode"] = owned ? "owned" : "borrowed",
            ["pid"] = pid,
            ["killedWhile"] = outcome switch
            {
                AbandonOutcome.KilledWhileStopped => "stopped",
                AbandonOutcome.KilledWhileRunning => "running",
                _ => "not killed",
            },
            ["targetExit"] = TargetExitToJson(exit),
            ["disposition"] = $"{(owned ? "Owned" : "Borrowed")}: the target {how}",
            ["totalSteps"] = steps,
            ["sessionHypothesis"] = hyp,
            ["assemblyVersion"] = ver,
            ["prompt"] = $"Target {pid} killed after {steps} step{(steps == 1 ? "" : "s")}: it {exit.Description}. Reason given: \"{hypothesis}\". " +
                         $"drhook_kill is an anomaly path; a well-behaved target ends via drhook_stop."
        }));
    }

    // drhook_kill with no active session: end a target left running at its session's end (ADR-016 6.2). Its identity is checked
    // before the kill (DebugSession.KillLeftRunningTarget); one that has ended meanwhile is reported, not signalled.
    private string KillLeftRunning(string hypothesis, int? pid)
    {
        DebugSession session;
        lock (_leftRunning)
        {
            _leftRunning.RemoveAll(s => s.TargetHasExited);
            LeftRunningChoice choice = LeftRunningChoice.Among(_leftRunning.ConvertAll(s => s.ProcessId), pid);
            if (choice.Refusal is { } refusal) return Error(refusal);
            session = _leftRunning.Find(s => s.ProcessId == choice.Pid)!;
        }
        bool sent;
        try { sent = session.KillLeftRunningTarget(); }
        catch (Exception ex) { return Error($"Kill of left-running target {session.ProcessId} failed: {ex.GetType().Name}: {ex.Message}"); }
        lock (_leftRunning) _leftRunning.Remove(session);
        TargetExit exit = session.TargetExitWithin(TargetExitWait)
            ?? TargetExit.Unknown($"it had not ended {TargetExitWait.TotalSeconds:0} s after the kill");

        return Render(new JsonObject
        {
            ["status"] = sent ? "killed" : "already ended",
            ["hypothesis"] = hypothesis,
            ["mode"] = "owned",
            ["pid"] = session.ProcessId,
            ["killedWhile"] = sent ? "detached" : "not killed",
            ["targetExit"] = TargetExitToJson(exit),
            ["disposition"] = sent
                ? "Owned: a target left running at its session's end, killed through the OS after its identity was checked; no debugger was attached (ADR-016 6.2)"
                : "Owned: a target left running at its session's end had already ended; nothing was sent",
            ["prompt"] = $"Target {session.ProcessId}, left running at its session's end: it {exit.Description}. Reason given: \"{hypothesis}\"."
        });
    }

    // ─── Step operations ──────────────────────────────────────────────────────────────────────

    public Task<string> StepOverAsync(string? hypothesis, CancellationToken ct) => StepOperation("stepOver", s => s.StepOver(), hypothesis, ct);
    public Task<string> StepIntoAsync(string? hypothesis, CancellationToken ct) => StepOperation("stepIn", s => s.StepInto(), hypothesis, ct);
    public Task<string> StepOutAsync(string? hypothesis, CancellationToken ct)  => StepOperation("stepOut", s => s.StepOut(), hypothesis, ct);

    public Task<string> ContinueAsync(string? hypothesis, bool waitForBreakpoint, CancellationToken ct)
    {
        if (_session is null) return Task.FromResult(Error("No active stepping session. Use drhook_launch or drhook_attach first."));
        EmitHypothesis(hypothesis, HypothesisLens.Navigation);
        try
        {
            if (_heldStop is { } held) return Task.FromResult(ReportHeldStop("continue", held, hypothesis));
            // A target already running is not resumed again: a Continue sent to it would wait in the pump's queue and
            // release the next stop the moment it came (DrHook audit, item 2).
            if (!_watching)
            {
                _lastStop = null; // released — no current stop until the next one arrives
                _session.Resume();
            }
            if (!waitForBreakpoint)
            {
                _watching = true; // the worker watches it between requests
                PublishTransportSnapshot(null); // the views show it running
                return Task.FromResult(Render(new JsonObject
                {
                    ["operation"] = "continue",
                    ["status"] = "running",
                    ["assemblyVersion"] = _targetVersion,
                    ["prompt"] = "Process resumed without waiting. Logpoints log, and the stops DrHook resumes by itself are resumed, while it runs. Use drhook_pause to interrupt or drhook_continue with waitForBreakpoint=true to block on a stop; a stop that comes first is held, and either reports it."
                }));
            }
            _watching = false;
            StopInfo? stop = WaitForStopShowingRunning(ct);
            if (stop is null)
            {
                _watching = true;
                return Task.FromResult(Error($"Timed out waiting for a stop, after {StopWait.TotalMinutes:0.##} minutes. The target runs on, watched: drhook_continue waits again, drhook_pause halts it.{SayWhatOptimizingHid()}{SayIfWaitingOnDebugger()}" +
                    (_session.HeldEvaluation is { } still ? $" The evaluation of {still.Expression} has not ended: thread {still.ThreadId} is still in its code, and while it is drhook_detach is refused." : "")));
            }

            // The debuggee can run to completion during continue (e.g. a suspend=none logpoint that
            // fires to the end of the program) — report the exit + tear down rather than walk a dead
            // process for a frame (finding 77).
            if (stop.EndsSession)
                return Task.FromResult(RenderSessionEnd("continue", stop,
                    end => $"{end} — no further stops, the session is over. Drain drhook_drain_log / drhook_drain_console for any final output; start the next session with drhook_launch or drhook_attach.",
                    hypothesis));

            PublishTransportSnapshot(stop);

            JsonObject result = new()
            {
                ["operation"] = "continue",
                ["step"] = _stepCount,
                ["assemblyVersion"] = _targetVersion,
                ["stoppedReason"] = MapStopReason(stop),
                ["currentState"] = BuildCurrentState(),
                ["metrics"] = MeasureTarget(),
            };
            if (hypothesis is not null) result["hypothesis"] = hypothesis;
            DescribeEvaluations(result, stop);
            string reached = stop.Detail is { } detail
                ? $"Continued to a stop. {detail}{WaysOnFromAHeldEvaluation()}"
                : "Continued to a stop.";
            result["prompt"] = hypothesis is not null
                ? $"{reached} Compare state with hypothesis: \"{hypothesis}\""
                : $"{reached} Describe what you observe at the new location.";
            return Task.FromResult(Render(result));
        }
        catch (Exception ex) { return Task.FromResult(Error($"Continue failed: {ex.Message}")); }
    }

    public Task<string> PauseAsync(string? hypothesis, CancellationToken ct)
    {
        if (_session is null) return Task.FromResult(Error("No active stepping session."));
        EmitHypothesis(hypothesis, HypothesisLens.Navigation);
        try
        {
            if (_heldStop is { } held) return Task.FromResult(ReportHeldStop("pause", held, hypothesis));
            // At a stop the target is halted already. A pause asked there would queue behind the stop and halt the
            // target the moment it is next resumed, ending the next step or continue at a Pause stop (audit, item 3).
            if (!_watching)
                return Task.FromResult(Error("The target is at a stop, not running: drhook_pause halts a running target. Inspect this stop, or step or continue from it."));
            _watching = false;
            _session.Pause();
            // A pause without an answer: the target may come to its halt later, or may be unable to (finding 180), which is told as what it is.
            StopInfo? stop = _session.WaitForStop(TimeSpan.FromSeconds(10)) ?? _session.LookForAThreadAtNoInstruction();
            if (stop is null)
            {
                _watching = true; // the pause stays asked: the watching holds its stop when it comes
                return Task.FromResult(Error($"Pause timed out: the target did not halt within 10 s. The pause stays asked, and the target is watched: drhook_continue (waiting) or drhook_pause again reports the stop when it comes.{SayIfWaitingOnDebugger()}"));
            }
            if (stop.EndsSession)
                return Task.FromResult(RenderSessionEnd("pause", stop,
                    end => $"{end} before the pause could synchronize — no stop to report; the session is over. Drain drhook_drain_log / drhook_drain_console for any final output; start the next session with drhook_launch or drhook_attach.",
                    hypothesis));

            PublishTransportSnapshot(stop);

            JsonObject result = new()
            {
                ["operation"] = "pause",
                ["assemblyVersion"] = _targetVersion,
                ["stoppedReason"] = MapStopReason(stop),
                ["currentState"] = BuildCurrentState(),
                ["metrics"] = MeasureTarget(),
            };
            if (hypothesis is not null) result["hypothesis"] = hypothesis;
            DescribeEvaluations(result, stop);
            // A Pause halts every thread, and no thread stopped the process: its stop has no location, stack or locals,
            // and nothing to step. A stop that came before the Pause is that stop, with its thread.
            result["prompt"] = stop.Reason == StopReason.Pause
                ? "Execution halted: every thread stopped where it was, and no one thread stopped it, so this stop has no location, stack or locals, and cannot be stepped. drhook_continue resumes; drhook_threads shows each thread, its stack and what it waits for; to stop on a thread, set a breakpoint and continue to it."
                : $"A {MapStopReason(stop)} stop came before the pause. {(stop.Detail is { } detail ? detail + " " : "")}Inspect it with drhook_locals or step from it.";
            return Task.FromResult(Render(result));
        }
        catch (Exception ex) { return Task.FromResult(Error($"Pause failed: {ex.Message}")); }
    }

    private Task<string> StepOperation(string operationName, Action<DebugSession> step, string? hypothesis, CancellationToken ct)
    {
        if (_session is null) return Task.FromResult(Error("No active stepping session. Use drhook_launch or drhook_attach first."));
        EmitHypothesis(hypothesis, HypothesisLens.Navigation);
        try
        {
            if (_heldStop is { } held) return Task.FromResult(ReportHeldStop(operationName, held, hypothesis));
            if (_watching)
                return Task.FromResult(Error($"The target is running: a step starts from a stop. drhook_pause halts it, or drhook_continue waits for its next stop."));
            // ADR-020 D4: the held evaluation's thread is in the evaluated code, and the session is at the halt, which names
            // no thread to step.
            if (_session.HeldEvaluation is { } heldEvaluation)
                return Task.FromResult(Error($"{heldEvaluation.Describe()} A step is refused while the evaluation is held: its thread is in the evaluated code, and the session is at the halt, which names no thread to step.{WaysOnFromAHeldEvaluation()}"));
            step(_session); // a step the stop cannot take is refused here, and the target stays at the stop
            _stepCount++;
            _lastStop = null; // released — no current stop until the step completes
            StopInfo? stop = WaitForStopShowingRunning(ct);
            if (stop is null)
            {
                _watching = true;
                return Task.FromResult(Error($"The step did not complete within {StopWait.TotalMinutes:0.##} minutes. The target runs on, watched: drhook_continue waits for its next stop, drhook_pause halts it.{SayIfWaitingOnDebugger()}"));
            }
            if (stop.EndsSession)
                return Task.FromResult(RenderSessionEnd(operationName, stop,
                    end => $"{end} during {operationName} — no further stops, the session is over. Drain drhook_drain_log / drhook_drain_console for any final output; start the next session with drhook_launch or drhook_attach.",
                    hypothesis));

            PublishTransportSnapshot(stop);

            JsonObject result = new()
            {
                ["operation"] = operationName,
                ["step"] = _stepCount,
                ["assemblyVersion"] = _targetVersion,
                ["stoppedReason"] = MapStopReason(stop),
                ["currentState"] = BuildCurrentState(),
            };
            if (hypothesis is not null) result["hypothesis"] = hypothesis;
            result["metrics"] = MeasureTarget();
            DescribeEvaluations(result, stop);
            // Another stop can come before the step's end, such as a breakpoint inside the call it steps over (finding 137).
            string ended = stop.Reason == StopReason.Step
                ? $"Step {_stepCount} complete ({operationName})."
                : $"Step {_stepCount} ({operationName}) did not complete: a {MapStopReason(stop)} stop came first. The next continue or step gives up the unfinished one.";
            if (stop.Detail is { } detail)
                ended += $" {detail}{WaysOnFromAHeldEvaluation()}";
            result["prompt"] = hypothesis is not null
                ? $"{ended} Compare state with hypothesis: \"{hypothesis}\""
                : $"{ended} Describe what you observe.";
            return Task.FromResult(Render(result));
        }
        catch (Exception ex) { return Task.FromResult(Error($"{operationName} failed: {ex.Message}")); }
    }

    // ─── Breakpoints ─────────────────────────────────────────────────────────────────────────

    public Task<string> SetBreakpointAsync(string sourceFile, int line, string? condition, int? hitCount, string? logMessage, string? suspend, CancellationToken ct, string? hitMode = null)
    {
        if (_session is null) return Task.FromResult(Error("No active stepping session."));
        if (_watching) return Task.FromResult(WhileHalted("break_source", () => SetBreakpointAsync(sourceFile, line, condition, hitCount, logMessage, suspend, ct, hitMode)));

        if (ReadPolicy(condition, hitCount, hitMode, logMessage, suspend, _session.Compile, out BreakpointPolicySpec? spec, out BreakpointPolicy? policy) is { } wrong)
            return Task.FromResult(Error(wrong));

        int id = TrackSourceBreakpoint(sourceFile, line, out string whyNot, policy, spec);
        if (id == 0) return Task.FromResult(Error($"Could not set a breakpoint at {sourceFile}:{line}: {whyNot}"));

        // Set where a statement starts, maybe a later line than asked; or pending, when no loaded module's PDB names the
        // file. Until 2026-12-15 both were reported "added" at the line asked for (DrHook audit, item 9).
        BreakpointInfo set = _session.ListBreakpoints().First(b => b.Id == id);
        JsonObject result = new()
        {
            ["status"] = set is PendingLineBreakpointInfo ? "pending" : "added",
            ["type"] = "source",
            ["file"] = sourceFile,
            ["line"] = line,
            ["id"] = id,
        };
        if (set is LineBreakpointInfo moved && moved.BoundLine != line) result["boundLine"] = moved.BoundLine;
        if (set.MayBeOptimized) result["mayBeOptimized"] = true;
        if (spec is not null && RenderPolicy(spec) is { } policyJson) result["policy"] = policyJson;
        string attached = policy is not null ? ", policy attached" : "";
        result["prompt"] = set switch
        {
            PendingLineBreakpointInfo =>
                $"No loaded module's PDB names {sourceFile}, so the breakpoint is pending (id={id}{attached}): it binds when a module " +
                "built from that file loads. A wrong path never binds; drhook_break_list lists the breakpoint under pending until it binds." + SayIfSymbolsAreOfAnotherBuild(),
            LineBreakpointInfo { BoundLine: var bound } when bound != line =>
                $"No statement starts at line {line}, so the breakpoint is at line {bound} of {sourceFile}, where the next one does " +
                $"(id={id}{attached}). Use drhook_continue to run to it.",
            _ => $"Breakpoint added at {sourceFile}:{line} (id={id}{attached}). Use drhook_continue to run to it.",
        } + SayIfMayBeOptimized(set);
        return Task.FromResult(Render(result));
    }

    public Task<string> SetFunctionBreakpointAsync(string functionName, string? condition, int? hitCount, string? logMessage, string? suspend, CancellationToken ct, string? hitMode = null)
    {
        if (_session is null) return Task.FromResult(Error("No active stepping session."));
        if (_watching) return Task.FromResult(WhileHalted("break_function", () => SetFunctionBreakpointAsync(functionName, condition, hitCount, logMessage, suspend, ct, hitMode)));

        if (ReadPolicy(condition, hitCount, hitMode, logMessage, suspend, _session.Compile, out BreakpointPolicySpec? spec, out BreakpointPolicy? policy) is { } wrong)
            return Task.FromResult(Error(wrong));

        int id = _session.SetFunctionBreakpoint(functionName, out string whyNot, policy);
        if (id == 0) return Task.FromResult(Error($"No breakpoint was set at {functionName}: {whyNot}"));
        if (spec is not null) _policySpecs[id] = spec;
        FunctionBreakpointInfo set = _session.ListBreakpoints().OfType<FunctionBreakpointInfo>().First(b => b.Id == id);
        string[] methods = set.Methods.ToArray();

        JsonObject result = new()
        {
            ["status"] = "added",
            ["type"] = "function",
            ["function"] = functionName,
            ["methods"] = new JsonArray(methods.Select(m => (JsonNode)m).ToArray()),
            ["id"] = id,
        };
        if (set.MayBeOptimized) result["mayBeOptimized"] = true;
        if (spec is not null && RenderPolicy(spec) is { } policyJson) result["policy"] = policyJson;
        result["prompt"] = $"Function breakpoint set at the entry of {(methods.Length == 1 ? methods[0] : $"{methods.Length} methods")} (id={id}{(policy is not null ? ", policy attached" : "")}). Use drhook_continue to run to it.{SayIfMayBeOptimized(set)}";
        return Task.FromResult(Render(result));
    }

    public Task<string> SetExceptionBreakpointAsync(string typeName, string? phase, string? condition, int? hitCount, string? logMessage, string? suspend, CancellationToken ct, string? hitMode = null)
    {
        if (_session is null) return Task.FromResult(Error("No active stepping session."));
        ArgumentNullException.ThrowIfNull(typeName);

        if (ParsePhase(phase) is not { } phaseFilter)
            return Task.FromResult(Error($"Unknown phase '{phase}': use 'any', 'first-chance', 'user-first-chance', 'catch-handler-found' or 'unhandled'."));

        if (ReadPolicy(condition, hitCount, hitMode, logMessage, suspend, _session.CompileForExceptions, out BreakpointPolicySpec? spec, out BreakpointPolicy? policy) is { } wrong)
            return Task.FromResult(Error(wrong));

        int id = _session.ArmExceptionFilter(typeName, phaseFilter, policy);
        if (spec is not null) _policySpecs[id] = spec;

        JsonObject result = new()
        {
            ["status"] = "added",
            ["type"] = "exception",
            ["typeName"] = typeName,
            ["phase"] = phaseFilter.ToString(),
            ["id"] = id,
        };
        if (spec is not null && RenderPolicy(spec) is { } policyJson) result["policy"] = policyJson;
        result["prompt"] = $"Exception filter armed (id={id}, type=\"{typeName}\", phase={phaseFilter}" +
            (policy is not null ? ", policy attached" : "") +
            $"). Use drhook_break_remove with this id to remove.";

        return Task.FromResult(Render(result));
    }

    /// <summary>Parse the MCP-facing phase string into a substrate <see cref="ExceptionStopKind"/>.
    /// Accepts the substrate's own enum names with kebab-case spelling, plus the DAP alias
    /// 'user-unhandled' (mapped to <see cref="ExceptionStopKind.Unhandled"/> per DAP convention).
    /// None / 'any' map to <see cref="ExceptionStopKind.None"/> (substrate wildcard). Null for any other: until 2026-12-23 a
    /// misspelled phase was taken as 'any'.</summary>
    private static ExceptionStopKind? ParsePhase(string? phase) => phase?.ToLowerInvariant() switch
    {
        null or "" or "any"      => ExceptionStopKind.None,
        "first-chance"           => ExceptionStopKind.FirstChance,
        "user-first-chance"      => ExceptionStopKind.UserFirstChance,
        "catch-handler-found"    => ExceptionStopKind.CatchHandlerFound,
        "unhandled"              => ExceptionStopKind.Unhandled,
        "user-unhandled"         => ExceptionStopKind.Unhandled, // DAP alias
        _                        => null,
    };

    /// <summary>The policy a breakpoint tool was given, of any kind of breakpoint: none when no field was, or what is wrong with it.</summary>
    private static string? ReadPolicy(string? condition, int? hitCount, string? hitMode, string? logMessage, string? suspend, Func<BreakpointPolicySpec, BreakpointPolicy> compile,
        out BreakpointPolicySpec? spec, out BreakpointPolicy? policy)
    {
        spec = null;
        policy = null;
        if (hitCount is < 1) return $"hitCount is the ordinal of a hit, from 1; {hitCount} is none.";
        if (hitMode is not null && hitCount is null) return "hitMode says how hitCount counts, and no hitCount was given.";
        HitCountMode? mode = hitMode?.ToLowerInvariant() switch
        {
            null or "equals" => HitCountMode.Equals,
            "at-least" or "atleast" => HitCountMode.AtLeast,
            "every" or "multiple" => HitCountMode.Multiple,
            _ => null,
        };
        if (mode is null) return $"Unknown hitMode '{hitMode}': use 'equals' (the Nth hit alone), 'at-least' (the Nth and all after it) or 'every' (each Nth).";
        if (suspend?.ToLowerInvariant() is not (null or "all" or "none")) return $"Unknown suspend '{suspend}': use 'all' (stop) or 'none' (log and go on).";
        if (condition is null && hitCount is null && logMessage is null && suspend is null) return null;
        spec = new BreakpointPolicySpec(condition, hitCount is { } n ? new HitCountGate(mode.Value, n) : null, logMessage, ParseSuspend(suspend));
        try { policy = compile(spec); }
        catch (Exception ex) { return $"Policy compile failed: {ex.GetType().Name}: {ex.Message}"; }
        return null;
    }

    private static SuspendPolicy ParseSuspend(string? suspend) => suspend?.ToLowerInvariant() switch
    {
        "none" => SuspendPolicy.None,
        _      => SuspendPolicy.All,
    };

    /// <summary>Remove a breakpoint or exception filter by its substrate-assigned id: the engine's lists say which kind
    /// the id names, and it is removed by <see cref="DebugSession.RemoveBreakpoint"/> or
    /// <see cref="DebugSession.RemoveExceptionFilter"/>. An id they do not list is refused. ADR-010 Increment 6
    /// deliverable 3 — by-ID canonical.</summary>
    public Task<string> RemoveByIdAsync(int id, CancellationToken ct)
    {
        if (_session is null) return Task.FromResult(Error("No active stepping session."));
        if (_watching) return Task.FromResult(WhileHalted("break_remove", () => RemoveByIdAsync(id, ct)));

        JsonObject result = new() { ["status"] = "removed", ["id"] = id };
        BreakpointInfo? breakpoint = _session.ListBreakpoints().FirstOrDefault(b => b.Id == id);
        switch (breakpoint)
        {
            case LineBreakpointInfo line:
                result["type"] = "source";
                result["file"] = line.FilePath;
                result["line"] = line.Line;
                _session.RemoveBreakpoint(id);
                break;
            case PendingLineBreakpointInfo pending:
                result["type"] = "source";
                result["file"] = pending.FilePath;
                result["line"] = pending.Line;
                _session.RemoveBreakpoint(id);
                break;
            case FunctionBreakpointInfo function:
                result["type"] = "function";
                result["function"] = function.Function;
                _session.RemoveBreakpoint(id);
                break;
            default:
                if (!_session.ListExceptionFilters().Any(f => f.Id == id))
                    return Task.FromResult(Error($"No breakpoint has id={id}. Use drhook_break_list to discover armed ids."));
                result["type"] = "exception";
                _session.RemoveExceptionFilter(id);
                break;
        }
        _policySpecs.Remove(id);
        return Task.FromResult(Render(result));
    }

    public string ListBreakpoints()
    {
        if (_session is null) return Error("No active stepping session.");

        // Source + function breakpoints are pattern-matched out of substrate's ListBreakpoints —
        // the engine is authoritative for both descriptor and hit count. The MCP layer's policy-spec
        // dictionary supplies the string form for policy display.
        JsonArray source = new();
        JsonArray function = new();
        JsonArray pending = new();
        foreach (BreakpointInfo info in _session.ListBreakpoints())
        {
            int hits = _session.GetBreakpointHits(info.Id);
            JsonObject? policyJson = _policySpecs.TryGetValue(info.Id, out BreakpointPolicySpec? spec) ? RenderPolicy(spec) : null;
            switch (info)
            {
                case LineBreakpointInfo line:
                    JsonObject sourceEntry = new()
                    {
                        ["id"] = line.Id,
                        ["file"] = line.FilePath,
                        ["line"] = line.Line,
                        ["module"] = line.ModuleSubstring,
                        ["hits"] = hits,
                    };
                    if (line.BoundLine != line.Line) sourceEntry["boundLine"] = line.BoundLine;
                    if (line.MayBeOptimized) sourceEntry["mayBeOptimized"] = true;
                    if (line.WithoutPlace) sourceEntry["withoutPlace"] = true;
                    if (policyJson is not null) sourceEntry["policy"] = policyJson;
                    source.Add(sourceEntry);
                    break;
                case PendingLineBreakpointInfo waiting:
                    // Not bound: no loaded module's PDB names the file (DrHook audit, item 9).
                    JsonObject pendingEntry = new()
                    {
                        ["id"] = waiting.Id,
                        ["file"] = waiting.FilePath,
                        ["line"] = waiting.Line,
                    };
                    if (policyJson is not null) pendingEntry["policy"] = policyJson;
                    pending.Add(pendingEntry);
                    break;
                case FunctionBreakpointInfo func:
                    JsonObject funcEntry = new()
                    {
                        ["id"] = func.Id,
                        ["function"] = func.Function,
                        ["methods"] = new JsonArray(func.Methods.Select(m => (JsonNode)m).ToArray()),
                        ["hits"] = hits,
                    };
                    if (func.MayBeOptimized) funcEntry["mayBeOptimized"] = true;
                    if (func.WithoutPlace) funcEntry["withoutPlace"] = true;
                    if (policyJson is not null) funcEntry["policy"] = policyJson;
                    function.Add(funcEntry);
                    break;
            }
        }

        // Exception filters: substrate's ListExceptionFilters has the canonical {id, typeName,
        // phase}; hit count is per-filter via GetExceptionFilterHits.
        JsonArray exception = new();
        foreach (ExceptionFilterInfo filter in _session.ListExceptionFilters())
        {
            int hits = _session.GetExceptionFilterHits(filter.Id);
            JsonObject entry = new()
            {
                ["id"] = filter.Id,
                ["typeName"] = filter.TypeName,
                ["phase"] = filter.PhaseFilter.ToString(),
                ["hits"] = hits,
            };
            if (_policySpecs.TryGetValue(filter.Id, out BreakpointPolicySpec? spec))
            {
                JsonObject? policyJson = RenderPolicy(spec);
                if (policyJson is not null) entry["policy"] = policyJson;
            }
            exception.Add(entry);
        }

        return Render(new JsonObject
        {
            ["status"] = "ok",
            ["source"] = source,
            ["function"] = function,
            ["exception"] = exception,
            ["pending"] = pending,
            ["count"] = source.Count + function.Count + exception.Count + pending.Count,
        });
    }

    /// <summary>Render a <see cref="BreakpointPolicySpec"/> as JSON for breakpoint-list output —
    /// the string form an agent supplied at Arm time, not the engine-compiled delegate form. Returns
    /// null if the spec has no policy fields (the breakpoint arms with no policy).</summary>
    private static JsonObject? RenderPolicy(BreakpointPolicySpec spec)
    {
        if (spec.Condition is null && spec.HitCount is null && spec.LogMessage is null && spec.Suspend == SuspendPolicy.All)
            return null;
        JsonObject json = new();
        if (spec.Condition is not null)  json["condition"] = spec.Condition;
        if (spec.HitCount is { } gate)   json["hitCount"] = new JsonObject { ["mode"] = gate.Mode.ToString(), ["value"] = gate.Value };
        if (spec.LogMessage is not null) json["logMessage"] = spec.LogMessage;
        json["suspend"] = spec.Suspend.ToString();
        return json;
    }

    public Task<string> ClearBreakpointsAsync(string? category, CancellationToken ct)
    {
        if (_session is null) return Task.FromResult(Error("No active stepping session."));
        if (_watching) return Task.FromResult(WhileHalted("break_clear", () => ClearBreakpointsAsync(category, ct)));

        // Until 2026-12-15 a category other than the three exact names cleared nothing and said "cleared" (DrHook audit,
        // item 10). Case is not a reason to refuse one.
        string chosen = category?.ToLowerInvariant() ?? "all";
        if (chosen is not ("all" or "source" or "function" or "exception"))
            return Task.FromResult(Error($"Unknown category '{category}': use 'source', 'function' or 'exception', or omit it to clear all."));
        bool clearSource    = chosen is "all" or "source";
        bool clearFunction  = chosen is "all" or "function";
        bool clearException = chosen is "all" or "exception";

        // Every breakpoint the engine lists, by its kind, pending ones included.
        int sourceCleared = 0, functionCleared = 0, exceptionCleared = 0;
        foreach (BreakpointInfo breakpoint in _session.ListBreakpoints())
        {
            bool source = breakpoint is LineBreakpointInfo or PendingLineBreakpointInfo;
            if (source ? !clearSource : !clearFunction) continue;
            if (!_session.RemoveBreakpoint(breakpoint.Id)) continue;
            _policySpecs.Remove(breakpoint.Id);
            if (source) sourceCleared++;
            else functionCleared++;
        }
        if (clearException)
        {
            foreach (ExceptionFilterInfo filter in _session.ListExceptionFilters())
            {
                if (!_session.RemoveExceptionFilter(filter.Id)) continue;
                _policySpecs.Remove(filter.Id);
                exceptionCleared++;
            }
        }

        return Task.FromResult(Render(new JsonObject
        {
            ["status"] = "cleared",
            ["category"] = chosen,
            ["sourceCleared"] = sourceCleared,
            ["functionCleared"] = functionCleared,
            ["exceptionCleared"] = exceptionCleared,
        }));
    }

    // ─── Variables ────────────────────────────────────────────────────────────────────────────

    public Task<string> InspectVariablesAsync(int depth, string? hypothesis, CancellationToken ct, int? thread = null, int frame = 0)
    {
        if (_session is null) return Task.FromResult(Error("No active stepping session."));
        if (NothingToRead(thread, frame) is { } why) return Task.FromResult(Error(why));
        EmitHypothesis(hypothesis, HypothesisLens.Inspection);
        try
        {
            IReadOnlyList<LocalValue> locals = _session.GetLocals(depth, thread, frame);
            IReadOnlyList<ArgumentValue> args = _session.GetArguments(depth, thread, frame);

            JsonArray vars = new();
            foreach (LocalValue l in locals)
                vars.Add(LocalValueToJson(l));
            foreach (ArgumentValue a in args)
                vars.Add(ArgumentValueToJson(a));

            JsonObject result = new()
            {
                ["step"] = _stepCount,
                ["assemblyVersion"] = _targetVersion,
                ["variableCount"] = vars.Count,
                ["variables"] = vars,
                ["metrics"] = MeasureTarget(),
            };
            if (hypothesis is not null) result["hypothesis"] = hypothesis;
            // Whose variables these are. At a held evaluation's halt they are those of the thread it holds, in the code it called
            // (ADR-020 D4).
            string inspected = $"Step {_stepCount} variables inspected.";
            if (thread is not null || frame != 0)
            {
                result["thread"] = thread ?? _session.StoppedThreadId;
                result["frameIndex"] = frame;
            }
            if (_session.GetStackFrames(thread) is { Count: > 0 } frames)
            {
                result["frame"] = frames[frame];
                if (_session.HeldEvaluation is { } held) inspected += $" The evaluation of {held.Expression} is held, and these are the variables of {frames[frame]}.";
            }
            if (_heldStop is { } untold)
                inspected += $" The target has stopped ({MapStopReason(untold)}) since the last reply, while it ran with no request waiting, and these are the variables there. The next continue, step or pause tells that stop, and does nothing else.";
            result["prompt"] = hypothesis is not null
                ? $"{inspected} Compare values with hypothesis: \"{hypothesis}\""
                : $"{inspected} Describe what you observe.";
            return Task.FromResult(Render(result));
        }
        catch (Exception ex) { return Task.FromResult(Error($"Variable inspection failed: {ex.Message}")); }
    }

    /// <summary>Lazy-expand one level of a variable at the current stop (drhook_expand). <paramref name="target"/>
    /// is a variable's name as drhook_locals shows it, or a name of the compiler's own (<see cref="DebugSession.Expand"/>); <paramref name="path"/>
    /// is the child node names to walk into first (field names or "[i]"). Bounded per call — the
    /// navigable substitute for deep inspection.</summary>
    public Task<string> ExpandAsync(string target, IReadOnlyList<string> path, string? hypothesis, CancellationToken ct, int? thread = null, int frame = 0, bool evaluateDisplay = false)
    {
        if (_session is null) return Task.FromResult(Error("No active stepping session."));
        if (NothingToRead(thread, frame) is { } why) return Task.FromResult(Error(why));
        EmitHypothesis(hypothesis, HypothesisLens.Inspection);
        try
        {
            string? evaluated = null, notEvaluated = null;
            if (evaluateDisplay)
            {
                EvalStatus status = _session.TryEvalDisplay(target, path, TimeSpan.FromSeconds(10), out evaluated, out notEvaluated, thread, frame);
                // The variables are no longer there to read, or are those of the code that has not returned.
                if (status is EvalStatus.Held or EvalStatus.TargetEnded)
                    return Task.FromResult(Error($"The display was not evaluated ({status}): {notEvaluated}{WaysOnFromAHeldEvaluation()}"));
            }
            IReadOnlyList<FieldValue> children = _session.Expand(target, path, thread, frame);

            JsonObject result = new()
            {
                ["target"] = target,
                ["path"] = new JsonArray(path.Select(p => (JsonNode)JsonValue.Create(p)!).ToArray()),
            };
            // The node itself, when it is a value: an element past those that are shown is seen here alone.
            if (_session.ReadAt(target, path, thread, frame) is { } node)
                foreach ((string key, JsonNode? of) in ArgumentValueToJson(node).AsObject().ToArray())
                    if (key is "value" or "string" or "typeName" or "count" or "display" or "displayNotEvaluated") result[key] = of?.DeepClone();
            if (evaluated is not null)
            {
                result.Remove("displayNotEvaluated");
                result["display"] = evaluated;
            }
            if (notEvaluated is not null) result["displayFailed"] = notEvaluated;
            JsonArray shown = FieldsToJson(children);
            result["childCount"] = shown.Count;
            result["children"] = shown;
            if (hypothesis is not null) result["hypothesis"] = hypothesis;
            if (children.Count == 0)
            {
                (string said, bool found) = WhyNoChildren(target, path, thread, frame);
                if (!found) return Task.FromResult(Error(said));
                result["prompt"] = said;
            }
            else
                result["prompt"] = "Expanded one level. To go deeper, append a child name (or '[i]') to the path and call drhook_expand again.";
            return Task.FromResult(Render(result));
        }
        catch (Exception ex) { return Task.FromResult(Error($"Expand failed: {ex.Message}")); }
    }

    /// <summary>Why there are no variables to read now, or null: the target runs, or it is at a stop that names no thread. A
    /// held evaluation's halt has its thread.</summary>
    private string? NothingToRead(int? thread, int frame)
    {
        if (_watching)
            return "The target is running: variables are read at a stop. drhook_continue waits for its next stop; to stop on a thread, set a breakpoint first.";
        if (thread is null && _session!.StoppedThreadId is null)
            return "This stop names no thread, so say whose variables to read: drhook_threads shows every thread and its stack, and thread and frame choose among them.";
        if (thread is null && frame == 0) return null;
        // Asked of a thread or a frame that is not there, the engine gives no variables: that is told as what it is.
        IReadOnlyList<string> frames;
        try { frames = _session!.GetStackFrames(thread); }
        catch (ArgumentException ex) { return $"{ex.Message} drhook_threads shows those there are."; }
        if (frame < 0 || frame >= frames.Count)
            return $"There is no frame {frame}: the thread's stack has {frames.Count} frames, from 0, the newest, to {frames.Count - 1}. drhook_threads shows them.";
        return null;
    }

    /// <summary>What an expansion with no children found, and whether what it was asked for is there at all: the names are walked one by
    /// one, so that a wrong one is told with those there are.</summary>
    private (string Said, bool Found) WhyNoChildren(string target, IReadOnlyList<string> path, int? thread, int frame)
    {
        string[] names = [.. _session!.GetLocals(0, thread, frame).Select(l => l.Name), .. _session.GetArguments(0, thread, frame).Select(a => a.Name)];
        if (!names.Contains(target) && _session.ReadAt(target, [], thread, frame) is null)
            return ($"There is no variable '{target}' at this stop. There are: {string.Join(", ", names)}.", false);

        // Asked by the names one by one: an element past those that are shown is there too.
        ArgumentValue v = default;
        string at = target;
        for (int i = 0; i <= path.Count; i++)
        {
            if (_session.ReadAt(target, path.Take(i).ToArray(), thread, frame) is { } found)
            {
                v = found;
                if (i > 0) at = $"{at}/{path[i - 1]}";
                continue;
            }
            if (i == 0) break; // a variable that cannot be read here
            IReadOnlyList<FieldValue> children = _session.Expand(target, path.Take(i - 1).ToArray(), thread, frame);
            string partly = v.Count > DebugSession.MaxEntriesSearched && !path[i - 1].StartsWith("[#", StringComparison.Ordinal) && children.Count > 0 ? $" Only its first {DebugSession.MaxEntriesSearched} entries were looked through." : "";
            return ($"'{at}' has no child '{path[i - 1]}'.{partly} {(children.Count == 0 ? "It has none." : $"It has: {string.Join(", ", children.Take(20).Select(c => c.Name))}{(children.Count > 20 ? $", and {(v.Count ?? children.Count) - 20} more" : "")}.")}", false);
        }
        if (v.ElementType == 0) return ($"'{at}' is not available at this stop, as in optimized code that no longer keeps it.", true);
        if (v.StringValue is { } text) return ($"'{at}' is the text \"{text}\", a value with no children.", true);
        if (v.RawValue is { } raw) return ($"'{at}' is {ValueText.Of(raw, v.EnumMember)}, a value with no children.", true);
        return (v.IsNull ? $"'{at}' is null." : $"'{at}' is a {v.TypeName ?? "value"} with no fields or elements.", true);
    }

    // ─── Helpers ──────────────────────────────────────────────────────────────────────────────

    // The launch breakpoint is armed at the entry assembly's load (ADR-011 Layer 2 hold-gate).
    // Identify the entry assembly: the first .dll among the args (dotnet exec X.dll / dotnet X.dll),
    // else the program's own stem (a native apphost). Returns the simple name the engine matches the
    // loaded module against; an unmatched value just means no hold fires (the launch guard covers it).
    private static string? DeriveEntryModule(string program, string[] args)
    {
        foreach (string a in args)
            if (a.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                return System.IO.Path.GetFileNameWithoutExtension(a);
        return System.IO.Path.GetFileNameWithoutExtension(program);
    }

    // A new session's drains must reflect only that session. The console / log / anomaly buffers
    // intentionally survive a session's END for a final drain (see RenderProcessExited), so reset
    // them at the next session's START. Finding: console output bled across sessions (2026-06-02 dogfood).
    private void ResetOutputBuffers()
    {
        _console.Reset();
        _logs.Reset();
        _anomalies.Reset();
    }

    /// <summary>The response for a stop-handler whose target exited instead of reaching the
    /// expected stop — ran to completion during continue/step/pause, or exited before a
    /// launch/attach breakpoint. Tears down the now-dead session (IsActive clears, so the next
    /// launch/attach works) while the adapter-level log / console / anomaly buffers survive for a
    /// final drain. No frame is read; there is none after exit (finding 77). <paramref name="note"/>
    /// is the per-operation prompt; <paramref name="operation"/> labels which call surfaced the exit.</summary>
    /// <summary>Report a stop that ends the session (<see cref="StopInfo.EndsSession"/>) and tear the session down.
    /// <paramref name="exitNote"/> is the operation's own wording for <see cref="StopReason.ProcessExited"/>. For
    /// <see cref="StopReason.DebuggerLost"/> the report carries DebuggerError's codes, and the target's state as the OS
    /// sees it after teardown (an owned target is killed by it; a borrowed one is left as it is).</summary>
    // How long a session's end waits for the target's exit record. On an exit the record is already read: the exit
    // watch's waitid returns when the target turns zombie, before mscordbi's PAL reaps it and delivers ExitProcess. On
    // drhook_stop the wait follows Dispose, which has already waited out the natural-exit window.
    private static readonly TimeSpan TargetExitWait = TimeSpan.FromSeconds(2);

    // exitNote: the result's prompt, given the end's opening sentence ("The debuggee exited with code 3").
    private string RenderSessionEnd(string operation, StopInfo stop, Func<string, string> exitNote, string? hypothesis)
    {
        string version = _targetVersion;
        int pid = _session?.ProcessId ?? 0;
        bool owned = _session?.OwnsTarget ?? false;
        TargetExit? exit = stop.Reason == StopReason.ProcessExited || stop.ExitNotDelivered ? _session?.TargetExitWithin(TargetExitWait) : null;
        _lostCause ??= CauseOf(stop);
        // A breakpoint still pending at the end never bound. Until 2026-12-15 a launch at a misspelled path ran the target to its
        // end and said only that it ended (DrHook audit, item 9).
        PendingLineBreakpointInfo[] neverBound = _session?.ListBreakpoints().OfType<PendingLineBreakpointInfo>().ToArray() ?? [];
        string ofAnotherBuild = SayIfSymbolsAreOfAnotherBuild(), hidden = SayWhatOptimizingHid();
        // The session's last picture: exited, with how (the record was waited for just above), or debugger lost.
        // Published before the teardown, which stops the transport; the transport sends it before it closes the views.
        PublishTransportSnapshot(stop);
        // The collections since the last reply, up to the target's own end: the runtime sends its last events as it exits.
        JsonObject? lastCollections = stop.Reason == StopReason.ProcessExited ? SummarizeCollections(atTheEnd: true) : null;
        CleanupSession();
        JsonObject ended = new()
        {
            ["operation"] = operation,
            ["assemblyVersion"] = version,
            ["stoppedReason"] = MapStopReason(stop),
        };
        if (stop.Reason == StopReason.DebuggerLost && stop.DebuggerError is { } error)
        {
            string targetState;
            try { targetState = System.Diagnostics.Process.GetProcessById(pid).HasExited ? "exited" : "running"; }
            catch (ArgumentException) { targetState = "exited"; }
            ended["debuggerError"] = new JsonObject
            {
                ["errorHR"] = $"0x{error.ErrorHResult:X8}",
                ["errorCode"] = error.ErrorCode,
            };
            ended["target"] = new JsonObject { ["pid"] = pid, ["owned"] = owned, ["state"] = targetState };
            ended["prompt"] =
                $"The debugger lost the process: mscordbi sent DebuggerError (errorHR 0x{error.ErrorHResult:X8}, errorCode {error.ErrorCode}), " +
                "so debugging services for it are disabled and the session is over. Per the ICorDebug documentation nothing but " +
                "ICorDebugProcess::GetID was called afterwards: no Detach, no Terminate, no Release (the debugger's references are kept for " +
                $"the life of this server). The target (pid {pid}) is {targetState}" +
                (owned ? ", ended with the OS since DrHook owned it." : ", left as it is since DrHook only attached to it.") +
                " Drain drhook_drain_anomalies for the DebuggerError record.";
        }
        else if (stop.Reason == StopReason.DebuggerLost && stop.HaltNotAnswered)
        {
            // ADR-023: the target did not halt when the session asked it to while an evaluation ran. CleanupSession has ended an owned target through the
            // operating system; an attached one is as LostWhileEnding says.
            ended["haltNotAnswered"] = new JsonObject { ["boundMs"] = (int)DebugSession.HaltAnswerBound.TotalMilliseconds };
            if (stop.ThreadAtNoInstruction is { } stands)
                ended["threadAtNoInstruction"] = new JsonObject { ["osThreadId"] = stands.OsThreadId, ["address"] = $"0x{stands.Address:X}" };
            ended["target"] = new JsonObject { ["pid"] = pid, ["owned"] = owned };
            if (stop.Detail is { } found) ended["evaluation"] = found;
            ended["prompt"] =
                $"The debugger lost the process: the target (pid {pid}) did not halt within {DebugSession.HaltAnswerBound.TotalSeconds:0} s when DrHook asked it to, " +
                $"while an evaluation ran. {DebuggerLostException.WhyNoHalt(stop)} " +
                "The session is over. Nothing more was asked of the debugger, for it would have waited behind that request: no Detach, no Terminate." +
                (owned ? " DrHook launched the target, so it is ended through the operating system."
                 : OperatingSystem.IsWindows() ? " DrHook only attached to it, but Windows ends a process with the debugger that is attached to it."
                 : " DrHook only attached to it, so it is left as it is, still attached: it cannot be debugged again until it restarts.") +
                " Drain drhook_drain_anomalies for the HaltNotAnswered record.";
        }
        else if (stop.Reason == StopReason.DebuggerLost && stop.ThreadAtNoInstruction is { } thread)
        {
            // Finding 180: no stop came within the wait, and a thread of the target runs where there is no instruction. Nothing was asked of .NET to
            // find it. CleanupSession has ended an owned target through the operating system; an attached one is as LostWhileEnding says.
            ended["threadAtNoInstruction"] = new JsonObject { ["osThreadId"] = thread.OsThreadId, ["address"] = $"0x{thread.Address:X}" };
            ended["target"] = new JsonObject { ["pid"] = pid, ["owned"] = owned };
            ended["prompt"] =
                $"The debugger lost the process: no stop came within the wait, and the target (pid {pid}) can neither halt nor end. {thread.Says} " +
                "The session is over. Nothing more was asked of the debugger, for a request for the target's halt would never return: no Stop, no Detach, no Terminate." +
                (owned ? " DrHook launched the target, so it is ended through the operating system."
                 : " DrHook only attached to it, but Windows ends a process with the debugger that is attached to it.") +
                " Drain drhook_drain_anomalies for the ThreadAtNoInstruction record.";
        }
        else if (stop.Reason == StopReason.DebuggerLost)
        {
            // ADR-016 6.8: the target has ended, as the OS shows it (that is the verdict's premise), and mscordbi did not
            // deliver its exit within the bound. How it ended is the operating system's to say, and it is asked.
            TargetExit known = exit ?? TargetExit.Unknown($"no exit record within {TargetExitWait.TotalSeconds:0} s of the exit");
            ended["exitNotDelivered"] = new JsonObject { ["boundMs"] = (int)DebugSession.ExitDeliveryBound.TotalMilliseconds };
            ended["target"] = new JsonObject { ["pid"] = pid, ["owned"] = owned, ["state"] = "exited" };
            ended["targetExit"] = TargetExitToJson(known);
            ended["prompt"] =
                $"The debugger lost the process: the target (pid {pid}) {known.Description}, as the operating system tells it, and mscordbi " +
                $"delivered no ExitProcess within {DebugSession.ExitDeliveryBound.TotalSeconds:0} s. {DebuggerLostException.WhyNoLongerWait} " +
                "The session is over. No native call was made afterwards: no " +
                "Detach, no Terminate, no Release (the debugger's references are kept for the life of this process). Drain " +
                "drhook_drain_anomalies for the ExitNotDelivered record.";
        }
        else
        {
            TargetExit known = exit ?? TargetExit.Unknown($"no exit record within {TargetExitWait.TotalSeconds:0} s of the exit");
            ended["targetExit"] = TargetExitToJson(known);
            ended["prompt"] = exitNote($"The debuggee {known.Description}");
            if (stop.Detail is { } detail) ended["prompt"] += $" {detail}.";
        }
        if (lastCollections is not null) ended["metrics"] = new JsonObject { ["gc"] = lastCollections };
        if (neverBound.Length > 0)
        {
            ended["neverBound"] = new JsonArray(neverBound
                .Select(b => (JsonNode)new JsonObject { ["id"] = b.Id, ["file"] = b.FilePath, ["line"] = b.Line }).ToArray());
            ended["prompt"] += $" {(neverBound.Length == 1 ? "This breakpoint" : "These breakpoints")} never bound: " +
                string.Join(", ", neverBound.Select(b => $"{b.FilePath}:{b.Line} (id={b.Id})")) +
                ". No module the target loaded in this session has code at or after that line of that file in its PDB; check the path." +
                ofAnotherBuild;
        }
        ended["prompt"] += hidden;
        if (hypothesis is not null) ended["hypothesis"] = hypothesis;
        return Render(ended);
    }

    // Finding 174. The runtime says of no method that it was built into a caller, and of no breakpoint that it stands in code that is not used any more.
    private const string WhatOptimizingDoes =
        "The code may be optimized, as a Release build's: a hot method is then built into its callers, and a breakpoint in the method is not hit there. " +
        "No hit, or fewer than expected, does not say that the code did not run. It does not happen in a Debug build, nor in a program launched with " + DebugSession.Unoptimized + " in env.";

    private static string SayIfMayBeOptimized(BreakpointInfo set) => set.MayBeOptimized ? $" {WhatOptimizingDoes}" : "";

    /// <summary>Where a wait ended without a hit: that a breakpoint in optimized code was not hit does not say that its code did not run.</summary>
    private string SayWhatOptimizingHid()
    {
        string[] notHit = _session?.ListBreakpoints().Where(b => b is { MayBeOptimized: true, WithoutPlace: false } && _session.GetBreakpointHits(b.Id) == 0).Select(b => b.Id.ToString(CultureInfo.InvariantCulture)).ToArray() ?? [];
        return notHit.Length == 0 ? "" : $" Not hit: breakpoint {string.Join(", ", notHit)}. {WhatOptimizingDoes}";
    }

    /// <summary>Why a breakpoint on a right path does not bind: the module's .pdb is another build's, and not used (finding 151).</summary>
    private string SayIfSymbolsAreOfAnotherBuild() => _session?.SymbolsOfAnotherBuild is { Count: > 0 } others
        ? " " + string.Join(" ", others.OrderBy(o => o.Key, StringComparer.Ordinal).Take(5)
            .Select(o => $"{Path.GetFileName(o.Key)} has no lines: {o.Value} belongs to another build of it. Build it again."))
        : "";

    private static JsonObject TargetExitToJson(TargetExit exit)
    {
        JsonObject node = new()
        {
            ["kind"] = exit.Kind switch
            {
                TargetExitKind.Exited => "exited",
                TargetExitKind.Killed => "killed",
                _ => "unknown",
            },
        };
        if (exit.Code is int code) node["code"] = code;
        if (exit.Signal is int signal)
        {
            node["signal"] = signal;
            if (exit.SignalName is { } name) node["signalName"] = name;
            node["coreDumped"] = exit.CoreDumped;
        }
        if (exit.WhyUnknown is { } why) node["why"] = why;
        // The OS record was collected by another reaper first; the signal is the one DrHook sent (TargetExit.SentByDrHook).
        if (exit.SentByDrHook) node["sentByDrHook"] = true;
        node["description"] = exit.Description;
        return node;
    }

    /// <summary>ADR-020: what the session's evaluations left for this reply. The held evaluation, while one is, with
    /// the ways on, in every stop's reply until it ends; and the stops of other threads that were passed over while an
    /// evaluation ran (D7), each told once. <paramref name="stop"/>'s own detail is the prompt's.</summary>
    private void DescribeEvaluations(JsonObject reply, StopInfo stop)
    {
        if (stop.Detail is { } detail) reply["detail"] = detail;
        if (_session?.HeldEvaluation is { } held)
        {
            reply["heldEvaluation"] = new JsonObject
            {
                ["expression"] = held.Expression,
                ["thread"] = held.ThreadId,
                ["limitSeconds"] = held.Limit.TotalSeconds,
                ["heldForSeconds"] = Math.Round((DateTimeOffset.UtcNow - held.Since).TotalSeconds, 1),
                ["stack"] = new JsonArray(held.Stack.Select(f => (JsonNode)JsonValue.Create(f)!).ToArray()),
                ["description"] = held.Describe(),
                ["waysOn"] = WaysOnFromAHeldEvaluation().Trim(),
            };
        }
        IReadOnlyList<string> passedOver = _session?.TakePassedOverStops() ?? Array.Empty<string>();
        if (passedOver.Count > 0) reply["passedOver"] = new JsonArray(passedOver.Select(p => (JsonNode)JsonValue.Create(p)!).ToArray());
        IReadOnlyList<string> othersRan = _session?.TakeOthersRan() ?? Array.Empty<string>();
        if (othersRan.Count > 0) reply["othersRanForAnEvaluation"] = new JsonArray(othersRan.Select(p => (JsonNode)JsonValue.Create(p)!).ToArray());
    }

    /// <summary>The ways on from a held evaluation (ADR-020 D4, D5), or nothing when none is held.</summary>
    private string WaysOnFromAHeldEvaluation()
    {
        if (_session?.HeldEvaluation is null) return "";
        return _session.OwnsTarget
            ? " The target is halted. drhook_continue runs it, and the evaluation ends if its code returns; drhook_stop kills the target, which DrHook launched; drhook_detach is refused while the evaluation is held."
            : " The target is halted. drhook_continue runs it, and the evaluation ends if its code returns; drhook_kill ends the target; drhook_stop and drhook_detach are refused while the evaluation is held, since ICorDebug cannot detach then and the target is not DrHook's to end.";
    }

    /// <summary>drhook_stop of an attached target, or drhook_detach of any, with an evaluation held (ADR-020 D5 (b)): the
    /// session goes on, and the reply says why and the ways on. Letting the target go without a detach would leave it
    /// frozen at its next debug event on Linux and macOS, and end it on Windows (finding 106, probe 138).</summary>
    private string RefuseEndingWithAHeldEvaluation(string operation, HeldEvaluation held) => Render(new JsonObject
    {
        ["operation"] = operation,
        ["status"] = "refused",
        ["pid"] = _targetPid,
        ["heldEvaluation"] = new JsonObject
        {
            ["expression"] = held.Expression,
            ["thread"] = held.ThreadId,
            ["stack"] = new JsonArray(held.Stack.Select(f => (JsonNode)JsonValue.Create(f)!).ToArray()),
            ["description"] = held.Describe(),
        },
        ["prompt"] = $"drhook_{operation} is refused: {held.Describe()} The session goes on.{WaysOnFromAHeldEvaluation()}",
    });

    private JsonObject BuildCurrentState()
    {
        if (_session is null) return new JsonObject();
        IReadOnlyList<string> frames = _session.GetStackFrames();
        return new JsonObject
        {
            ["thread"] = _session.StoppedThreadId, // null at a Pause, which names none
            ["topFrame"] = frames.Count > 0 ? frames[0] : "(no frame)",
            ["stack"] = new JsonArray(frames.Select(f => (JsonNode)JsonValue.Create(f)!).ToArray()),
        };
    }

    private static string MapStopReason(StopInfo stop) => stop.Reason switch
    {
        StopReason.Breakpoint => "breakpoint",
        StopReason.Step => "step",
        StopReason.Break => "debuggerBreak",
        StopReason.Exception => $"exception:{stop.ExceptionKind}",
        StopReason.EvalComplete => "evalComplete",
        StopReason.EvalException => "evalException",
        StopReason.Pause => "pause",
        StopReason.Attached => "attached",
        StopReason.ConditionError => "conditionError",
        StopReason.BreakpointWithoutPlace => "breakpointWithoutPlace",
        StopReason.ProcessExited => "processExited",
        StopReason.DebuggerLost => "debuggerLost",
        _ => stop.Reason.ToString().ToLowerInvariant(),
    };

    // The previous response's measure of the target, for the deltas; none at a session's start.
    private readonly record struct TargetMeasure(long WorkingSet, long? PrivateBytes, int Threads);
    private TargetMeasure? _previousMeasure;

    /// <summary>The target's process metrics for a response: its working set, private bytes and thread count, each with
    /// its change since the previous response of the session. Read with the BCL's <see cref="System.Diagnostics.Process"/>,
    /// which reads a stopped process as a running one, in 0 to 3 ms on omega (probe 128). Private bytes are what the BCL
    /// gives: <c>VmData</c> on Linux, the committed private bytes on Windows; on macOS it gives none and reads 0, so
    /// they are left out there. The GC heap size and collection counts are not read: at a stop only a func-eval reads
    /// them, and the target's other threads run while one does (finding 128). Until 2026-12-15 every response carried a
    /// placeholder here, since the switch from netcoredbg at 1.8.1 (DrHook audit).</summary>
    private JsonObject MeasureTarget()
    {
        JsonObject metrics = new();
        if (_targetPid <= 0) return metrics;
        try
        {
            using System.Diagnostics.Process target = System.Diagnostics.Process.GetProcessById(_targetPid);
            long workingSet = target.WorkingSet64;
            long? privateBytes = OperatingSystem.IsMacOS() ? null : target.PrivateMemorySize64;
            int threads = target.Threads.Count;
            metrics["workingSetMB"] = Math.Round(workingSet / 1048576.0, 1);
            if (privateBytes is { } bytes) metrics["privateBytesMB"] = Math.Round(bytes / 1048576.0, 1);
            metrics["threadCount"] = threads;
            if (_previousMeasure is { } previous)
            {
                // + 0.0: a small decrease rounds to a negative zero, which JSON writes as -0.
                metrics["deltaWorkingSetMB"] = Math.Round((workingSet - previous.WorkingSet) / 1048576.0, 1) + 0.0;
                if (privateBytes is { } now && previous.PrivateBytes is { } before)
                    metrics["deltaPrivateBytesMB"] = Math.Round((now - before) / 1048576.0, 1) + 0.0;
                metrics["deltaThreadCount"] = threads - previous.Threads;
            }
            _previousMeasure = new TargetMeasure(workingSet, privateBytes, threads);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // ArgumentException: no process has the PID now; InvalidOperationException: it has exited.
            metrics["error"] = $"the target could not be read: {ex.GetType().Name}: {ex.Message}";
        }
        metrics["gc"] = SummarizeCollections(atTheEnd: false);
        return metrics;
    }

    // Called with the target's pid at the one time when its runtime answers and has not collected yet. What goes wrong here
    // is told in the reply and as an anomaly; the debug session goes on without a monitor.
    private void OpenMonitor(int pid)
    {
        _monitor?.Dispose(); // a launch that was not answered is made again (LaunchRepeated): the first target's monitor ends with it
        _monitor = GcMonitor.TryOpen(pid, MonitorOpenBound, out _monitorWhyNot);
        if (_monitor is not null) return;
        _sink.OnAnomaly(new EngineAnomaly(
            DateTimeOffset.UtcNow, AnomalyKind.MonitorNotRunning, "drhook-worker", "GcMonitor.TryOpen",
            Observed: $"no session of GC events on process {pid}: {_monitorWhyNot}",
            Expected: "a session open before the target's first collection under the debugger"));
    }

    private string DescribeMonitor() => _monitor is not null ? $"running: {GcMonitor.Events}" : $"not running: {_monitorWhyNot}";

    // The collections since the previous reply (ADR-019). No collection is reported as zeros; a monitor that does not run is
    // said, so that the two cannot be taken for each other. The generations count as GC.CollectionCount does.
    private JsonObject SummarizeCollections(bool atTheEnd)
    {
        if (_monitor is null) return new JsonObject { ["notMeasured"] = _monitorWhyNot ?? "no monitor" };
        GcSummary gc = atTheEnd ? _monitor.SummarizeAtTheEnd(MonitorEndBound) : _monitor.Summarize(_stoppedAt);
        if (_monitor.Ended is { } ended)
        {
            _sink.OnAnomaly(new EngineAnomaly(
                DateTimeOffset.UtcNow, AnomalyKind.MonitorNotRunning, "drhook-gc-monitor", "GcMonitor.Read",
                Observed: $"the target's GC events ended: {ended}",
                Expected: "events until the session or the target ends"));
            _monitorWhyNot = $"its events ended: {ended}";
            _monitor.Dispose();
            _monitor = null;
            return new JsonObject { ["notMeasured"] = _monitorWhyNot };
        }
        JsonObject summary = new()
        {
            ["gen0"] = gc.Gen0,
            ["gen1"] = gc.Gen1,
            ["gen2"] = gc.Gen2,
            ["pauseMs"] = Math.Round(gc.PauseMs, 1),
            ["longestPauseMs"] = Math.Round(gc.LongestPauseMs, 1),
        };
        if (gc.HeapBytes is { } heap) summary["heapMB"] = Math.Round(heap / 1048576.0, 1);
        if (gc.BackgroundRunning) summary["backgroundRunning"] = true;
        if (gc.DelayedByDebugger > 0)
            summary["waitedOnDebugger"] = new JsonObject { ["collections"] = gc.DelayedByDebugger, ["restarts"] = gc.Restarts };
        if (gc.Late > 0) summary["late"] = gc.Late;
        string? missing = (gc.EventsLost > 0, gc.EndMissing) switch
        {
            (true, _) => $"the target lost {gc.EventsLost} of its GC events, written faster than they could be sent",
            (_, true) => "the target's last GC events did not come",
            _ => null,
        };
        if (missing is not null) summary["incomplete"] = $"{missing}: these numbers are from those that came, so there were at least so many collections";
        return summary;
    }

    // For a reply that a wait ran out of time: a collection that waits on the debugger now is a likely reason (finding 129).
    private string SayIfWaitingOnDebugger() => _monitor?.WaitingOnDebugger is { } wait
        ? string.Create(CultureInfo.InvariantCulture, $" A garbage collection of the target's has been waiting on the debugger for {wait.TotalSeconds:F1} s: a thread that has just started holds it up, as under any .NET debugger (finding 129). It ends by itself.")
        : "";

    private static JsonNode LocalValueToJson(LocalValue l)
    {
        JsonObject node = ValueToJson(new FieldValue(l.Name, l.ElementType, l.RawValue, l.StringValue, l.Fields, l.HasChildren, l.TypeName, l.EnumMember, l.Count, l.Display, l.DisplayTemplate), l.Captured ? "captured" : "local");
        if (!l.IsAvailable) node["notAvailable"] = true;
        return node;
    }

    private static JsonNode ArgumentValueToJson(ArgumentValue a)
    {
        JsonObject node = ValueToJson(new FieldValue(a.Name, a.ElementType, a.RawValue, a.StringValue, a.Fields, a.HasChildren, a.TypeName, a.EnumMember, a.Count, a.Display, a.DisplayTemplate), "argument");
        if (!a.IsAvailable) node["notAvailable"] = true;
        return node;
    }

    // The members that their author hides from a debugger are named, not shown.
    private static JsonArray FieldsToJson(IReadOnlyList<FieldValue> fields)
    {
        string[] hidden = fields.Where(f => f.Hidden).Select(f => f.Name).ToArray();
        JsonArray shown = new(fields.Where(f => !f.Hidden).Select(f => (JsonNode)ValueToJson(f, null)).ToArray());
        if (hidden.Length > 0) shown.Add((JsonNode)new JsonObject { ["name"] = $"[…{hidden.Length} hidden by the type: {string.Join(", ", hidden)}]" });
        return shown;
    }

    private static JsonObject ValueToJson(FieldValue v, string? scope)
    {
        JsonObject node = new();
        if (scope is not null) node["scope"] = scope;
        node["name"] = v.Name;
        node["elementType"] = $"0x{v.ElementType:X2}";
        if (v.RawValue is { } raw) node["value"] = v.EnumMember is null ? RawToJson(raw) : ValueText.Of(raw, v.EnumMember);
        else if (v.IsNull) node["value"] = null;
        if (v.StringValue is not null) node["string"] = v.StringValue;
        if (v.TypeName is not null) node["typeName"] = v.TypeName;
        if (v.Count is { } count) node["count"] = count;
        if (v.Display is not null) node["display"] = v.Display;
        if (v.DisplayTemplate is not null) node["displayNotEvaluated"] = v.DisplayTemplate;
        if (v.HasChildren) node["hasChildren"] = true;
        if (v.Fields is { Count: > 0 } fields) node["fields"] = FieldsToJson(fields);
        return node;
    }

    // JsonValue.Create(object) forces resolver-based serialization (the value's static type is
    // object), which throws against the resolver-less render options ("JsonSerializerOptions ...
    // must specify a TypeInfoResolver setting before being marked as read-only") — the bug that
    // broke drhook_locals. The CLR-typed RawValue is already reified to its boxed primitive
    // (Interop.Variables.ReifyPrimitive), so dispatch to the typed JsonValue.Create overloads
    // (built-in converters, no resolver) — the same path every other primitive in the response
    // takes. Pointers / non-primitives fall back to their string representation.
    private static JsonNode? RawToJson(object raw) => raw switch
    {
        bool b => JsonValue.Create(b),
        string s => JsonValue.Create(s),
        byte v => JsonValue.Create(v),
        sbyte v => JsonValue.Create(v),
        short v => JsonValue.Create(v),
        ushort v => JsonValue.Create(v),
        int v => JsonValue.Create(v),
        uint v => JsonValue.Create(v),
        long v => JsonValue.Create(v),
        ulong v => JsonValue.Create(v),
        float v when float.IsFinite(v) => JsonValue.Create(v), // JSON has no number for the others
        double v when double.IsFinite(v) => JsonValue.Create(v),
        decimal v => JsonValue.Create(v),
        char c => JsonValue.Create(c.ToString()),
        _ => JsonValue.Create(ValueText.Of(raw)),
    };

    /// <summary>Set a source-line breakpoint, and keep its policy's string form for drhook_break_list: the one
    /// registration point every source breakpoint goes through (the launch and attach initial breakpoint, and
    /// drhook_break_source). Returns the substrate id, or 0 if the breakpoint could not be set, and why not.</summary>
    private int TrackSourceBreakpoint(string sourceFile, int line, out string whyNot, BreakpointPolicy? policy = null, BreakpointPolicySpec? spec = null)
    {
        int id = _session!.SetBreakpointAtLine(sourceFile, line, out whyNot, policy);
        if (id != 0 && spec is not null) _policySpecs[id] = spec;
        return id;
    }

    /// <summary>Emit the operator's verbatim hypothesis into the debug-state stream as the prediction half
    /// of the (hypothesis, observation) braid (ADR-012 Phase 3). Stated BEFORE the operation, so it lands in
    /// the timeline immediately before the observation it predicts; no-op for an empty hypothesis or before a
    /// session exists. <c>_sink</c> is the <see cref="CompositeEventSink"/> (transport + bounded sinks), so
    /// this reaches every connected view via the transport's delta broadcast. Append-only by construction —
    /// a correction is the next emitted hypothesis, never an edit.</summary>
    private void EmitHypothesis(string? hypothesis, HypothesisLens lens)
    {
        if (_session is null || string.IsNullOrWhiteSpace(hypothesis)) return;
        _sink.OnHypothesis(new HypothesisRecord(DateTimeOffset.UtcNow, hypothesis, lens));
    }

    private static string Error(string message) => OperatorJson.Error(message);

    // ToJsonString on the JsonNode tree avoids the reflection-based serializer (which is
    // disabled when the host runs trimmed/AOT — e.g., the .NET 10 file-based-app context used
    // by Probe 41). Equivalent output for the JsonObject inputs we use.
    private static string Render(JsonObject obj) => obj.ToJsonString(OperatorJson.Options);

    // Queue the UI-liveness job while the session still holds a stop (finding: the post-capture hang appeared after
    // detach — ADR-012 Q8). Returns the sentinel to read once the target is released, or a note saying why no
    // verdict is possible. (null, null) = no capture this session, so no check is owed.
    private (DispatcherDrainSentinel? Sentinel, string? Note) QueueUiLivenessJob()
    {
        if (_uiLivenessPlan is not { } plan) return (null, null);
        if (_lastStop is null) return (null, "not checked — the target was running at release, so there was no stop to queue the liveness job from");
        DispatcherDrainSentinel sentinel = DispatcherDrainSentinel.Create(_targetPid);
        EvalStatus status;
        string trace;
        try { status = _session!.TryEvalPostLivenessJob(plan, sentinel.Path, TimeSpan.FromSeconds(10), out trace); }
        catch (Exception ex) { sentinel.Dispose(); return (null, $"not checked — queueing the liveness job threw {ex.GetType().Name}: {ex.Message}"); }
        if (status != EvalStatus.Completed) { sentinel.Dispose(); return (null, $"not checked — the liveness job was not queued ({status}, trace={trace})"); }
        return (sentinel, null);
    }

    // The released target's verdict: its UI thread deleted the sentinel (alive) or did not within the drain window
    // (surfaced as the UiThreadUnresponsive anomaly: it hangs, or is busy for longer than that).
    private JsonObject ReadUiLivenessVerdict(DispatcherDrainSentinel? sentinel, string? note, int pid)
    {
        if (sentinel is null) return new JsonObject { ["verdict"] = "not-checked", ["note"] = note };
        using (sentinel)
        {
            if (sentinel.WaitForDrain(UiLivenessDrainTimeout))
                return new JsonObject { ["verdict"] = "alive", ["note"] = "the UI thread drained a queued dispatcher job after release" };
        }
        _sink.OnAnomaly(new EngineAnomaly(
            DateTimeOffset.UtcNow, AnomalyKind.UiThreadUnresponsive, "mcp-request", "ReadUiLivenessVerdict",
            Observed: $"target {pid}: UI thread did not drain the liveness job within {UiLivenessDrainTimeout.TotalSeconds:0} s of release after drhook_capture_visual",
            Expected: "the released target's UI thread executes a queued dispatcher job promptly (probe 88: < 50 ms when idle)",
            Context: new Dictionary<string, string> { ["pid"] = pid.ToString(System.Globalization.CultureInfo.InvariantCulture) }));
        return new JsonObject
        {
            ["verdict"] = "unresponsive",
            ["note"] = $"the UI thread did not drain a queued job within {UiLivenessDrainTimeout.TotalSeconds:0} s. It may hang, or only be busy: DrHook asked once and has let the app go. " +
                       $"If it still does not answer, sample it BEFORE killing it (`sample {pid} 3`): the stuck stack is the only path to the post-capture-hang root cause.",
        };
    }

    private void CleanupSession()
    {
        // Stop the transport FIRST — close the listener + drop view connections before the session is torn
        // down (ADR-012: session-end drops the views; a view drop never affects the session). Best-effort.
        try { _transport.Stop(); } catch { /* never let a transport fault block session cleanup */ }

        if (_session is not null)
        {
            // Finding 64 — substrate-enforced lifecycle: DebugSession.Dispose handles the
            // kill-first protocol internally for Owned (Launched) sessions. Was previously
            // a manual Kill-then-Dispose dance in this method; substrate now owns the
            // ordering. CleanupSession is just a Dispose + bookkeeping reset.
            try
            {
                _session.Dispose();
            }
            catch (Exception ex)
            {
                // EA capture (UnexpectedCleanupException): DebugSession.Dispose threw.
                // The substrate's Interlocked gates (ENG-DS-1) and idempotent native frees mean
                // most exception paths are now structurally avoided, but anything that escapes
                // surfaces here rather than silently disappearing.
                _sink.OnAnomaly(new EngineAnomaly(
                    DateTimeOffset.UtcNow, AnomalyKind.UnexpectedCleanupException, "mcp-request",
                    "CleanupSession.SessionDispose",
                    Observed: $"{ex.GetType().Name}: {ex.Message}",
                    Expected: "DebugSession.Dispose completes cleanly",
                    Context: new Dictionary<string, string> { ["exceptionType"] = ex.GetType().FullName ?? ex.GetType().Name }));
            }
            _lostCause ??= CauseOf(_session.End); // the debugger can be lost while the session ends (DetachNotAnswered)
            // ADR-016 6.2: whoever ended the session, a launched target that did not exit is kept for drhook_kill.
            if (_session.TargetLeftRunning) lock (_leftRunning) _leftRunning.Add(_session);
            _session = null;
        }
        // After the debugger has let go: the runtime does not answer while it is held.
        _monitor?.Dispose();
        _monitor = null;
        _monitorWhyNot = null;
        _stoppedAt = null;
        _policySpecs.Clear(); // ids start again at 1 in the next session's engine
        _stepCount = 0;
        _targetPid = 0;
        _previousMeasure = null;
        _lastStop = null; // no current stop once the session ends (the next session starts fresh)
        _watching = false;
        _heldStop = null;
        _uiLivenessPlan = null;
        _targetVersion = "unknown";
        _sessionHypothesis = "";
    }

    public void Dispose()
    {
        CleanupSession();
        _transport.Dispose();
    }
}
