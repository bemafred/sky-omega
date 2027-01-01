using SkyOmega.DrHook.Engine.Interop;

namespace SkyOmega.DrHook.Engine;

// ADR-020: the one way a func-eval runs, and what the session does when the target does not return from one.
//
// Every eval, a condition's getter as much as a render capture's call, is set up by its caller (CreateEval, then
// CallFunction, NewObject or NewString) and then run here: the target is continued, and the session waits for the eval's
// end. A stop of another thread that comes first is passed over and told (D7). An eval that does not return within its
// limit is a finding about the target (D2): the session halts the target, reads where the eval's thread is, and asks the
// runtime to abort it. An abort that ends the eval brings its thread back where the eval began (D3); one that does not
// leaves the eval held, the target halted and the session knowing it (D4), and a held eval refuses a detach (D5).
// A target that does not halt when the session asks it to is lost (HaltAnswerBound): nothing more can be asked of it.
public sealed partial class DebugSession
{
    /// <summary>How long an abort is followed to the eval's end. In probe 138 an abort that ended an eval did so about 0.5 s
    /// after it was asked, on all three platforms: the runtime waits 0.5 s for the thread before it answers.</summary>
    private static readonly TimeSpan EvalAbortBound = TimeSpan.FromSeconds(2);

    private sealed class HeldEval(nint eval, nint thread, HeldEvaluation info)
    {
        public nint Eval { get; } = eval;
        public nint Thread { get; } = thread;
        public HeldEvaluation Info { get; } = info;
    }

    /// <summary>How many different stops <see cref="TakePassedOverStops"/> names; more are counted together.</summary>
    private const int PassedOverPlaces = 32;

    private volatile HeldEval? _held;
    private string? _evalEnd;
    private readonly List<(string What, int Times)> _passedOver = new();
    private int _passedOverElsewhere;
    private readonly List<(string What, int Times)> _othersRan = new();
    private int _othersRanElsewhere;
    private string _evaluated = ""; // the expression of the evaluation that runs
    private string? _heldEnd;

    /// <summary>The thread the stop's frames and variables are read from: the stop's own, or, at a halt, which names none,
    /// the held evaluation's. 0 when neither is known. An evaluation needs the stop's own thread, not this one.</summary>
    private nint ThreadAtStop
    {
        get
        {
            nint stopThread = _pump.StopThread;
            return stopThread != 0 ? stopThread : _held is { } held && _pump.IsParked ? held.Thread : 0;
        }
    }

    /// <summary>An evaluation that did not return within its limit and that the runtime did not abort (ADR-020 D4), or
    /// null. While one is held its thread stays in the evaluated code, the session refuses to detach (ICorDebug refuses
    /// while an evaluation is outstanding), and a stop says when the evaluation ends. It ends when the evaluated code
    /// returns, which a resume of the target may let it do; killing the target ends it too.</summary>
    public HeldEvaluation? HeldEvaluation => _held?.Info;

    /// <summary>What the last evaluation that did not end as asked found: a getter that did not return and where it was,
    /// whether the abort ended it, or the runtime's refusal with its HRESULT. Read it when an eval returns
    /// <see cref="EvalStatus.Aborted"/>, <see cref="EvalStatus.Held"/>, <see cref="EvalStatus.Refused"/> or
    /// <see cref="EvalStatus.TargetEnded"/>; a condition's fault carries it by itself.</summary>
    public string? EvaluationFinding => _evalEnd;

    /// <summary>The stops of other threads that came while an evaluation ran, passed over (continued) and told here once
    /// (ADR-020 D7): which stop, on which thread, where, and how many times. A breakpoint in a loop is hit many times in
    /// one evaluation, so the same stop at the same place is one entry with its count, and beyond
    /// <see cref="PassedOverPlaces"/> entries the rest are counted in one. An evaluation is asked for, not a run, and a
    /// session holds one stop at a time.</summary>
    public IReadOnlyList<string> TakePassedOverStops()
    {
        lock (_passedOver)
        {
            List<string> told = new();
            foreach ((string what, int times) in _passedOver)
                told.Add($"{what}, passed over {(times == 1 ? "" : $"{times} times ")}while an evaluation ran");
            if (_passedOverElsewhere > 0) told.Add($"{_passedOverElsewhere} more at other places, passed over while an evaluation ran");
            if (_heldEnd is { } heldEnd) told.Add(heldEnd);
            _passedOver.Clear();
            _passedOverElsewhere = 0;
            _heldEnd = null;
            return told;
        }
    }

    /// <summary>The evaluations for which the program's other threads had to run, told here once (ADR-023, decision 7): which
    /// expression, why, and how many times. An evaluation runs alone, with the other threads standing still; where the evaluated
    /// code needs another thread they run, and the program has then gone on while it was looked at. The same expression for the
    /// same reason is one entry with its count, and beyond <see cref="PassedOverPlaces"/> entries the rest are counted in one.</summary>
    public IReadOnlyList<string> TakeOthersRan()
    {
        lock (_othersRan)
        {
            List<string> told = new();
            foreach ((string what, int times) in _othersRan)
                told.Add($"{what}{(times == 1 ? "" : $", {times} times")}");
            if (_othersRanElsewhere > 0) told.Add($"{_othersRanElsewhere} more evaluations of other expressions, for which the other threads ran");
            _othersRan.Clear();
            _othersRanElsewhere = 0;
            return told;
        }
    }

    private void CountOthersRan(string why)
    {
        string what = $"{_evaluated}: {why}";
        lock (_othersRan)
        {
            int known = _othersRan.FindIndex(p => p.What == what);
            if (known >= 0) _othersRan[known] = (what, _othersRan[known].Times + 1);
            else if (_othersRan.Count < PassedOverPlaces) _othersRan.Add((what, 1));
            else _othersRanElsewhere++;
        }
    }

    /// <summary>The eval's setup was refused by the runtime: told with its HRESULT, not as a setup failure.</summary>
    private EvalStatus Refused(string expression, int hr)
    {
        _evalEnd = $"{expression}: the runtime refused to evaluate it (HRESULT 0x{hr:X8})";
        return EvalStatus.Refused;
    }

    /// <summary>Run an eval its caller has set up on the stop's thread, and wait for its end. Returns
    /// <see cref="EvalStatus.Completed"/> or <see cref="EvalStatus.ThrewException"/> when it ends within
    /// <paramref name="limit"/>; otherwise what <see cref="Unreturned"/> found. <paramref name="expression"/> names it in
    /// what the session tells.</summary>
    private EvalStatus RunEval(nint eval, string expression, TimeSpan limit)
    {
        _evalEnd = null;
        nint thread = _pump.StopThread;
        int threadId = RuntimeNavigation.ThreadId(thread);
        DateTimeOffset began = DateTimeOffset.UtcNow, deadline = began + limit;
        _evaluated = expression;
        OthersStandStill(thread);
        _pump.Evaluate();
        while (true)
        {
            Standing others = _others;
            DateTimeOffset until = others.How switch { Others.StandStill => others.Since + _alone, Others.StandAtStops => others.Since + EvalBesideStops, _ => deadline };
            if (until > deadline) until = deadline;
            TimeSpan remaining = until - DateTimeOffset.UtcNow;
            StopInfo? stop = remaining > TimeSpan.Zero ? _pump.WaitForStop(remaining) : null;
            // .NET can have told of the evaluated code's wait meanwhile, on the pump's worker: the others run since then, and the time they have counts from then.
            if (stop is null && _others != others) continue;
            if (stop is null && until < deadline && (stop = Halt(threadId)).Reason == StopReason.Pause)
            {
                // The target is halted: how the others stand is settled now, and is read again, for .NET's word can have come before the halt.
                others = _others;
                Others? next = NextFor(others.How, DateTimeOffset.UtcNow - others.Since, _alone);
                if (next == Others.StandAtStops)
                {
                    OthersStandAtStops();
                    CountOthersRan($"the other threads ran, for it had not ended alone in {_alone.TotalMilliseconds:F0} ms{WhereItWaits(thread)}");
                }
                else if (next == Others.Run)
                {
                    OthersRun();
                    CountOthersRan($"the threads that stood at a stop ran too, for it had not ended in another {EvalBesideStops.TotalSeconds:F0} s{WhereItWaits(thread)}");
                }
                _pump.Evaluate();
                continue;
            }
            if (stop is null) return Unreturned(eval, thread, threadId, expression, limit);
            if (EndOfEval(stop, threadId) is { } ended)
            {
                if (_others.How == Others.StandStill) TellOfDependencies(false);
                _others = new Standing(Others.Run, DateTimeOffset.UtcNow);
                AllMayRun();
                return ended;
            }
            if (stop.EndsSession) return TargetEnded(expression);
            PassOver(stop, threadId);
        }
    }

    /// <summary>What the program's other threads do while an evaluation runs: they stand still; or they run, and each that comes to a stop of its own stands there until the
    /// evaluation is over; or they run, and their stops are passed over.</summary>
    internal enum Others { StandStill, StandAtStops, Run }

    /// <summary>How the other threads stand, and since when. One object, for the pump's worker changes it (<see cref="OthersNeeded"/>) while the evaluation's caller waits.</summary>
    private sealed record Standing(Others How, DateTimeOffset Since);

    private volatile Standing _others = new(Others.Run, DateTimeOffset.MinValue);

    /// <summary>What becomes of the other threads when an evaluation has not ended and they have stood as <paramref name="standing"/> for <paramref name="stoodFor"/>;
    /// null while their time is not over. Each time counts from when they came to stand so: the time beside stops from when the others began to run, whether
    /// .NET told of a wait at once or the time alone went by (until 2026-12-31 it counted from the evaluation's start when .NET had told, and the kept stops were passed
    /// over 200 ms after that start: Build and test 52957971696, macOS arm64).</summary>
    internal static Others? NextFor(Others standing, TimeSpan stoodFor, TimeSpan alone) => standing switch
    {
        Others.StandStill when stoodFor >= alone => Others.StandAtStops,
        Others.StandAtStops when stoodFor >= EvalBesideStops => Others.Run,
        _ => null,
    };

    /// <summary>How long an evaluation runs alone. The evaluated code may need another thread, a lock it holds or work it does, and not every such wait is told
    /// (<see cref="OthersNeeded"/>).</summary>
    internal static readonly TimeSpan EvalAlone = TimeSpan.FromMilliseconds(200);
    private TimeSpan _alone = EvalAlone;

    /// <summary>For the tests and probes: this session's evaluations run alone for <paramref name="time"/>, in place of <see cref="EvalAlone"/>. With no time
    /// at all each is halted at once and the other threads run beside it, which a machine does of itself only where an evaluation is given no 200 ms.
    /// Before the first evaluation.</summary>
    internal void EvaluationsRunAloneFor(TimeSpan time) => _alone = time;

    /// <summary>How long then beside threads that stand at a stop: the evaluated code may need one of those.</summary>
    internal static readonly TimeSpan EvalBesideStops = TimeSpan.FromSeconds(1);

    private int _evaluating; // the thread that runs the evaluation

    private void OthersStandStill(nint thread)
    {
        _others = new Standing(Others.StandStill, DateTimeOffset.UtcNow);
        _evaluating = RuntimeNavigation.ThreadId(thread);
        if (_controller.SetAllThreadsDebugState(ThreadSuspend, thread) is < 0 and int hr) ToldOfThreads("suspend", hr);
        TellOfDependencies(true);
    }

    private void OthersStandAtStops()
    {
        _others = new Standing(Others.StandAtStops, DateTimeOffset.UtcNow);
        TellOfDependencies(false);
        AllMayRun();
        // The evaluation's own thread can have a stop kept too: a step that ended at the breakpoint whose condition is evaluated.
        foreach (nint thread in _pump.ThreadsKept.Where(t => RuntimeNavigation.ThreadId(t) != _evaluating))
            if (RuntimeNavigation.StandStill(thread) is < 0 and int hr) ToldOfThreads("suspend one", hr);
        if (_alsoHere is not null) SetStepBreakpointsAgain(); // a breakpoint is judged: the step under way goes on beside it
    }

    // The last resort: the evaluated code waits, maybe for a thread at a stop. Its stop is told as passed over.
    private void OthersRun()
    {
        _others = new Standing(Others.Run, DateTimeOffset.UtcNow);
        _pump.GiveUpKept((stop, thread, breakpoint) =>
        {
            string what = $"{Named(stop, breakpoint)} on thread {RuntimeNavigation.ThreadId(thread)}{Where(thread)}";
            if (stop.Reason == StopReason.Step) _stepEndPassedOver = (stop, thread, what);
            else if (stop.Reason == StopReason.Breakpoint)
            {
                // The step had reached its end there, and the breakpoint at the same place is not judged now: the step's end is what is left of the stop.
                StopInfo? ended;
                lock (_stepGate) ended = _stepsEnded ? null : _stepBreakpoints.AfterDecline(thread);
                if (ended is not null) _stepEndPassedOver = (ended, thread, what);
            }
            CountPassedOver(what);
        });
        AllMayRun();
    }

    private nint _dependency; // ICorDebugClass of the notification below, owned; 0 until the first evaluation, and when .NET has none

    /// <summary>Have .NET tell when the program is about to wait for another thread, or no longer. Only during an evaluation: each notification halts the program, and an async call
    /// sends one when it first waits (<c>AsyncTaskMethodBuilder.GetStateMachineBox</c>).</summary>
    private void TellOfDependencies(bool tell)
    {
        if (_dependency == 0)
        {
            nint core = RuntimeNavigation.FindModule(_pProcess, "System.Private.CoreLib");
            if (core == 0) return;
            _dependency = RuntimeNavigation.ClassOf(core, MetadataResolver.ResolveTypeToken(core, "CrossThreadDependencyNotification", MetadataResolver.ResolveTypeToken(core, "System.Diagnostics.Debugger")));
            RuntimeNavigation.Release(core);
            if (_dependency == 0) return;
        }
        if (RuntimeNavigation.EnableNotification(_pProcess, _dependency, tell) is < 0 and int hr) ToldOfThreads(tell ? "tell of dependencies" : "no longer tell of dependencies", hr);
    }

    private void AllMayRun()
    {
        if (_controller.SetAllThreadsDebugState(ThreadRun, 0) is < 0 and int hr) ToldOfThreads("run", hr);
    }

    private const int ThreadRun = 0, ThreadSuspend = 1; // CorDebugThreadState

    /// <summary>The evaluated code is about to wait for another thread, and .NET says so (<c>Debugger.NotifyOfCrossThreadDependency</c>). On the pump's worker, before its Continue.</summary>
    private void OthersNeeded()
    {
        if (_others.How != Others.StandStill) return;
        OthersStandAtStops();
        CountOthersRan("the other threads ran, for .NET said that the evaluated code was about to wait for another thread");
    }

    private void ToldOfThreads(string state, int hr) => _sink.OnAnomaly(new EngineAnomaly(
        DateTimeOffset.UtcNow, AnomalyKind.UnexpectedHResult, "mcp-request", $"SetAllThreadsDebugState ({state}, an evaluation)",
        Observed: $"HRESULT 0x{hr:X8}", Expected: "S_OK", Context: new Dictionary<string, string> { ["hresult"] = $"0x{hr:X8}" }));

    /// <summary>The eval on <paramref name="threadId"/> has ended at <paramref name="stop"/>, or null.</summary>
    private EvalStatus? EndOfEval(StopInfo stop, int threadId)
    {
        if (stop.Reason is not (StopReason.EvalComplete or StopReason.EvalException)) return null;
        if (RuntimeNavigation.ThreadId(_pump.StopThread) != threadId) return null;
        return stop.Reason == StopReason.EvalComplete ? EvalStatus.Completed : EvalStatus.ThrewException;
    }

    private EvalStatus TargetEnded(string expression)
    {
        _evalEnd = _pump.LostStop is not { } lost ? $"{expression}: the target ended while it was evaluated"
            : lost.HaltNotAnswered ? $"{expression}: the debugger lost the target while it was evaluated. It did not halt within {HaltAnswerBound.TotalSeconds:0} s when DrHook asked it to. {DebuggerLostException.WhyNoHalt(lost)}"
            : lost.ThreadAtNoInstruction is { } thread ? $"{expression}: the debugger lost the target while it was evaluated. {thread.Says}"
            : $"{expression}: the debugger lost the target while it was evaluated";
        return EvalStatus.TargetEnded;
    }

    /// <summary>The eval did not return within <paramref name="limit"/>. Halt the target and read where the eval's thread
    /// is; ask for an abort and follow it to the eval's end; if it does not end, halt the target again and hold the eval.</summary>
    private EvalStatus Unreturned(nint eval, nint thread, int threadId, string expression, TimeSpan limit)
    {
        StopInfo halted = Halt(threadId);
        if (EndOfEval(halted, threadId) is { } justInTime) return justInTime;
        if (halted.EndsSession) return TargetEnded(expression);
        IReadOnlyList<string> stack = FrameLocationsOf(thread).Select(f => f.Display).ToArray();

        OthersRun();
        int abortHr = Eval.Abort(eval);
        _pump.Evaluate();
        DateTimeOffset until = DateTimeOffset.UtcNow + EvalAbortBound;
        while (true)
        {
            TimeSpan remaining = until - DateTimeOffset.UtcNow;
            StopInfo? stop = remaining > TimeSpan.Zero ? _pump.WaitForStop(remaining) : null;
            if (stop is null) break;
            if (EndOfEval(stop, threadId) is not null) return Aborted(expression, limit, threadId, stack);
            if (stop.EndsSession) return TargetEnded(expression);
            // The abort raises its exception on the eval's thread; its stops are the abort's own, not the target's.
            if (stop.Reason == StopReason.Exception && RuntimeNavigation.ThreadId(_pump.StopThread) == threadId) { _pump.Evaluate(); continue; }
            PassOver(stop, threadId);
        }

        StopInfo again = Halt(threadId);
        if (EndOfEval(again, threadId) is not null) return Aborted(expression, limit, threadId, stack);
        if (again.EndsSession) return TargetEnded(expression);

        HeldEvaluation info = new(expression, limit, threadId, stack, DateTimeOffset.UtcNow, AbortHResult: abortHr);
        RuntimeNavigation.AddRef(eval);
        RuntimeNavigation.AddRef(thread);
        _held = new HeldEval(eval, thread, info);
        _evalEnd = info.Describe();
        return EvalStatus.Held;
    }

    private EvalStatus Aborted(string expression, TimeSpan limit, int threadId, IReadOnlyList<string> stack)
    {
        string where = stack.Count == 0 ? "" : $": it was in {HeldEvaluation.WhereIn(stack)}";
        _evalEnd = $"{expression} did not return within {limit.TotalSeconds:0.#} s{where}. DrHook aborted it, and thread {threadId} is back where the evaluation began.";
        return EvalStatus.Aborted;
    }

    /// <summary>Halt the running target with a pause, passing over the stops of other threads that come first. Returns the
    /// stop it halted at: the pause, the eval's own end if that came first, or the session's end. A target that has not halted within
    /// <see cref="HaltAnswerBound"/> is lost, and that is the session's end: the request is .NET's <c>Stop</c>, which waits for the target without a bound
    /// of its own, and whatever is asked next waits behind it. Until 2026-12-31 the session went on after 5 s as if the target ran, and the abort it
    /// asked for then never returned (Build and test 52989088502, Windows arm64). A pause still queued behind another stop is dropped, not served later.</summary>
    private StopInfo Halt(int evalThreadId)
    {
        _pump.RequestPause();
        long asked = System.Diagnostics.Stopwatch.GetTimestamp();
        while (true)
        {
            TimeSpan remaining = HaltAnswerBound - System.Diagnostics.Stopwatch.GetElapsedTime(asked);
            StopInfo? stop = remaining > TimeSpan.Zero ? _pump.WaitForStop(remaining) : null;
            if (stop is null)
            {
                _pump.LoseByUnansweredHalt(ProcessId, HaltAnswerBound, ThreadAtNoInstruction.In(ProcessId));
                return _pump.LostStop!; // this loss, or one that came first
            }
            if (stop.Reason == StopReason.Pause || stop.EndsSession || EndOfEval(stop, evalThreadId) is not null)
            {
                _pump.AnswerPauses();
                return stop;
            }
            PassOver(stop, evalThreadId);
        }
    }

    /// <summary>Continue a stop that came while an eval ran, and tell it (ADR-020 D7). A held eval that ends meanwhile is
    /// told as ended.</summary>
    private void PassOver(StopInfo stop, int evalThreadId)
    {
        nint thread = _pump.StopThread;
        int threadId = RuntimeNavigation.ThreadId(thread);
        if (_held is { } held && threadId == held.Info.ThreadId && stop.Reason == StopReason.Exception)
        {
            // The held eval's code is returning, and the abort raises its exception: the abort's own stops.
            _pump.Evaluate();
            return;
        }
        if (_held is { } ended && threadId == ended.Info.ThreadId && stop.Reason is StopReason.EvalComplete or StopReason.EvalException)
        {
            string heldEnd = EndHeld(stop);
            lock (_passedOver) _heldEnd = heldEnd;
        }
        else if (_alsoHere is { } alsoHere && stop.Reason == StopReason.Breakpoint && threadId == evalThreadId && FindBreakpointEntry(_pump.LastBreakpointPointer) is { } here
                 && Frames.WalkManagedFrames(thread).All(f => f.Method != Frames.EvaluationFrame))
        {
            alsoHere.Add(here); // queued behind the hit under judgment, and the evaluated code has not begun: the same stop (NextSurfacedStop)
        }
        else if (_others.How != Others.Run && threadId != evalThreadId && threadId != 0)
        {
            // It is told to stand still itself, also while all the others were: a thread made since then was not among them, a new worker of the pool for one, and ran on
            // from its kept stop (probe 171 on omega-windows, 2026-12-28: one thread's stop kept ten times, and the condition judged on a thread that had ended).
            if (RuntimeNavigation.StandStill(thread) is < 0 and int hr) ToldOfThreads("suspend one", hr);
            _pump.Keep(); // it stands where it stopped, and has its turn there when the evaluation is over
            return;
        }
        else
        {
            string what = $"{Named(stop, _pump.LastBreakpointPointer)} on thread {threadId}{Where(thread)}";
            if (stop.Reason == StopReason.Step) // of the step under way: the end of one given up is no stop (IsCurrentStep)
            {
                _stepEndPassedOver = (stop, thread, what);
                if (threadId == evalThreadId) { _pump.Evaluate(); return; } // it ended where the evaluation began: the stop there is its stop
            }
            CountPassedOver(what);
        }
        _pump.Evaluate();
    }

    private string Named(StopInfo stop, nint breakpoint) => stop.Reason switch
    {
        StopReason.Breakpoint => FindBreakpointEntry(breakpoint) is { } entry ? $"breakpoint {entry.Info.Id}" : "a breakpoint since removed",
        StopReason.BreakpointWithoutPlace => FindBreakpointEntry(breakpoint) is { } without ? $"breakpoint {without.Info.Id}, which has no place in code just compiled," : "a breakpoint since removed",
        StopReason.Step => "a step's end",
        StopReason.Break => "Debugger.Break()",
        StopReason.Exception => $"an exception ({stop.ExceptionKind})",
        StopReason.Pause => "a pause",
        _ => stop.Reason.ToString(),
    };

    /// <summary>What the evaluated code waits in when a limit has gone by, on its thread. With the target synchronized.</summary>
    private static string WhereItWaits(nint thread) =>
        StoodIn(Frames.WalkManagedFrames(thread).TakeWhile(f => f.Method != Frames.EvaluationFrame).Select(f => f.Method).ToList());

    /// <summary>The newest four methods of the evaluated code, and the one it began in (of the <see cref="Frames.MostWalked"/> read), whatever lies between: .NET's own waits can be four methods
    /// deep or more, and the getter is the name that helps. Until 2027-01-01 it was the newest four alone, and a getter halted deep in Thread.Sleep
    /// was not named (Build and test 53178101893).</summary>
    internal static string StoodIn(IReadOnlyList<string> newestFirst) => newestFirst.Count switch
    {
        0 => "",
        <= 5 => $"; it stood in {string.Join(" < ", newestFirst)}",
        _ => $"; it stood in {string.Join(" < ", newestFirst.Take(4))} < … < {newestFirst[^1]}",
    };

    private string Where(nint thread) => thread == 0 ? "" : FrameLocationsOf(thread).FirstOrDefault() is { } top ? $" at {top.Display}" : "";

    private void CountPassedOver(string what)
    {
        lock (_passedOver)
        {
            int known = _passedOver.FindIndex(p => p.What == what);
            if (known >= 0) _passedOver[known] = (what, _passedOver[known].Times + 1);
            else if (_passedOver.Count < PassedOverPlaces) _passedOver.Add((what, 1));
            else _passedOverElsewhere++;
        }
    }

    /// <summary>The held eval has ended at <paramref name="stop"/>: its thread is back where it began. Release it and say
    /// so.</summary>
    private string EndHeld(StopInfo stop)
    {
        HeldEval held = _held!;
        _held = null;
        RuntimeNavigation.Release(held.Eval);
        RuntimeNavigation.Release(held.Thread);
        TimeSpan after = DateTimeOffset.UtcNow - held.Info.Since;
        string how = stop.Reason == StopReason.EvalComplete ? "ended" : "ended in an exception";
        return $"The held evaluation of {held.Info.Expression} {how}, {after.TotalSeconds:0.#} s after it was held: the abort DrHook asked for took effect when it returned, and thread {held.Info.ThreadId} is back where the evaluation began.";
    }

    /// <summary>The frames of <paramref name="pThread"/>, top first, as <see cref="GetStackFrameLocations"/> gives the stop
    /// thread's.</summary>
    private List<FrameLocation> FrameLocationsOf(nint pThread)
    {
        List<FrameLocation> result = new();
        foreach (Interop.FrameInfo frame in Frames.WalkManagedFrames(pThread))
        {
            SourceLocation? loc = frame.IlOffset >= 0 && frame.ModulePath.Length > 0
                ? SymbolsFor(frame.ModulePath)?.TryGetLine(frame.Token, frame.IlOffset)
                : null;
            result.Add(loc is { } l
                ? new FrameLocation($"{frame.Method} @ {Path.GetFileName(l.File)}:{l.Line}", l.File, l.Line)
                : new FrameLocation(frame.Method, null, null));
        }
        return result;
    }
}

/// <summary>An evaluation that did not return within its limit, which the runtime did not abort (ADR-020 D4): what was
/// evaluated, the limit, the thread it holds, that thread's frames when the target was halted (top first), and when it was
/// held. The target is halted. Until 2026-12-31 a <c>Halted</c> said whether it was: a target that does not halt is now lost
/// (<see cref="DebugSession.HaltAnswerBound"/>).</summary>
public sealed record HeldEvaluation(string Expression, TimeSpan Limit, int ThreadId, IReadOnlyList<string> Stack,
    DateTimeOffset Since, int AbortHResult)
{
    /// <summary>Where in the evaluated code a thread is, from its frames: those down to the first with a source line, joined
    /// from the newest. The frames below the evaluation's start are the code it interrupted, and are left out.</summary>
    public static string WhereIn(IReadOnlyList<string> stack)
    {
        List<string> evaluated = stack.TakeWhile(f => f != Frames.EvaluationFrame).ToList();
        int located = evaluated.FindIndex(f => f.Contains(" @ ", StringComparison.Ordinal));
        return string.Join(" ← ", evaluated.Take(located >= 0 ? located + 1 : 4));
    }

    /// <summary>What a reply says of it.</summary>
    public string Describe() =>
        $"{Expression} did not return within {Limit.TotalSeconds:0.#} s: thread {ThreadId} is held in {(Stack.Count == 0 ? "code whose frames could not be read" : WhereIn(Stack))}. " +
        "DrHook asked the runtime to abort it, and it did not end, so the evaluation is held there and the target is halted. " +
        "It ends if that code returns, which a resume may let it do; ICorDebug cannot detach while it is held.";
}
