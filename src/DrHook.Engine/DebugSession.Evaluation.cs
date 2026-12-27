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
public sealed partial class DebugSession
{
    /// <summary>How long the session waits for the target to halt when an eval has not returned, and again when an abort
    /// has not ended it. A pause of a running target answered within milliseconds in probe 138.</summary>
    private static readonly TimeSpan EvalHaltBound = TimeSpan.FromSeconds(5);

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
        DateTimeOffset deadline = DateTimeOffset.UtcNow + limit;
        _pump.Resume();
        while (true)
        {
            TimeSpan remaining = deadline - DateTimeOffset.UtcNow;
            StopInfo? stop = remaining > TimeSpan.Zero ? _pump.WaitForStop(remaining) : null;
            if (stop is null) return Unreturned(eval, thread, threadId, expression, limit);
            if (EndOfEval(stop, threadId) is { } ended) return ended;
            if (stop.EndsSession) return TargetEnded(expression);
            PassOver(stop, threadId);
        }
    }

    /// <summary>The eval on <paramref name="threadId"/> has ended at <paramref name="stop"/>, or null.</summary>
    private EvalStatus? EndOfEval(StopInfo stop, int threadId)
    {
        if (stop.Reason is not (StopReason.EvalComplete or StopReason.EvalException)) return null;
        if (RuntimeNavigation.ThreadId(_pump.StopThread) != threadId) return null;
        return stop.Reason == StopReason.EvalComplete ? EvalStatus.Completed : EvalStatus.ThrewException;
    }

    private EvalStatus TargetEnded(string expression)
    {
        _evalEnd = $"{expression}: the target ended while it was evaluated";
        return EvalStatus.TargetEnded;
    }

    /// <summary>The eval did not return within <paramref name="limit"/>. Halt the target and read where the eval's thread
    /// is; ask for an abort and follow it to the eval's end; if it does not end, halt the target again and hold the eval.</summary>
    private EvalStatus Unreturned(nint eval, nint thread, int threadId, string expression, TimeSpan limit)
    {
        StopInfo? halted = Halt(threadId);
        if (halted is not null && EndOfEval(halted, threadId) is { } justInTime) return justInTime;
        if (halted is { EndsSession: true }) return TargetEnded(expression);
        IReadOnlyList<string> stack = halted is null ? Array.Empty<string>() : FrameLocationsOf(thread).Select(f => f.Display).ToArray();

        int abortHr = Eval.Abort(eval);
        if (halted is not null) _pump.Resume();
        DateTimeOffset until = DateTimeOffset.UtcNow + EvalAbortBound;
        while (true)
        {
            TimeSpan remaining = until - DateTimeOffset.UtcNow;
            StopInfo? stop = remaining > TimeSpan.Zero ? _pump.WaitForStop(remaining) : null;
            if (stop is null) break;
            if (EndOfEval(stop, threadId) is not null) return Aborted(expression, limit, threadId, stack);
            if (stop.EndsSession) return TargetEnded(expression);
            // The abort raises its exception on the eval's thread; its stops are the abort's own, not the target's.
            if (stop.Reason == StopReason.Exception && RuntimeNavigation.ThreadId(_pump.StopThread) == threadId) { _pump.Resume(); continue; }
            PassOver(stop, threadId);
        }

        StopInfo? again = Halt(threadId);
        if (again is not null && EndOfEval(again, threadId) is not null) return Aborted(expression, limit, threadId, stack);
        if (again is { EndsSession: true }) return TargetEnded(expression);

        HeldEvaluation info = new(expression, limit, threadId, stack, DateTimeOffset.UtcNow, Halted: again is not null, AbortHResult: abortHr);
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
    /// stop it halted at: the pause, the eval's own end if that came first, or the target's end; null if none came within
    /// <see cref="EvalHaltBound"/>. A pause still queued behind another stop is dropped, not served later.</summary>
    private StopInfo? Halt(int evalThreadId)
    {
        _pump.RequestPause();
        DateTimeOffset until = DateTimeOffset.UtcNow + EvalHaltBound;
        while (true)
        {
            TimeSpan remaining = until - DateTimeOffset.UtcNow;
            StopInfo? stop = remaining > TimeSpan.Zero ? _pump.WaitForStop(remaining) : null;
            if (stop is null || stop.Reason == StopReason.Pause || stop.EndsSession || EndOfEval(stop, evalThreadId) is not null)
            {
                if (stop is not null) _pump.AnswerPauses();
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
            _pump.Resume();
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
        else
        {
            string kind = stop.Reason switch
            {
                StopReason.Breakpoint => FindBreakpointEntry(_pump.LastBreakpointPointer) is { } entry ? $"breakpoint {entry.Info.Id}" : "a breakpoint since removed",
                StopReason.BreakpointWithoutPlace => FindBreakpointEntry(_pump.LastBreakpointPointer) is { } without ? $"breakpoint {without.Info.Id}, which has no place in code just compiled," : "a breakpoint since removed",
                StopReason.Step => "a step's end",
                StopReason.Break => "Debugger.Break()",
                StopReason.Exception => $"an exception ({stop.ExceptionKind})",
                StopReason.Pause => "a pause",
                _ => stop.Reason.ToString(),
            };
            string at = thread == 0 ? "" : FrameLocationsOf(thread).FirstOrDefault() is { } top ? $" at {top.Display}" : "";
            string what = $"{kind} on thread {threadId}{at}";
            if (stop.Reason == StopReason.Step) // of the step under way: the end of one given up is no stop (IsCurrentStep)
            {
                _stepEndPassedOver = (stop, thread, what);
                if (threadId == evalThreadId) { _pump.Resume(); return; } // it ended where the evaluation began: the stop there is its stop
            }
            lock (_passedOver)
            {
                int known = _passedOver.FindIndex(p => p.What == what);
                if (known >= 0) _passedOver[known] = (what, _passedOver[known].Times + 1);
                else if (_passedOver.Count < PassedOverPlaces) _passedOver.Add((what, 1));
                else _passedOverElsewhere++;
            }
        }
        _pump.Resume();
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
/// held. <paramref name="Halted"/> is false when the target did not halt to show where, and runs on.</summary>
public sealed record HeldEvaluation(string Expression, TimeSpan Limit, int ThreadId, IReadOnlyList<string> Stack,
    DateTimeOffset Since, bool Halted, int AbortHResult)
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
    public string Describe() => Halted
        ? $"{Expression} did not return within {Limit.TotalSeconds:0.#} s: thread {ThreadId} is held in {(Stack.Count == 0 ? "code whose frames could not be read" : WhereIn(Stack))}. " +
          "DrHook asked the runtime to abort it, and it did not end, so the evaluation is held there and the target is halted. " +
          "It ends if that code returns, which a resume may let it do; ICorDebug cannot detach while it is held."
        : $"{Expression} did not return within {Limit.TotalSeconds:0.#} s, and the target did not halt within 5 s to show where: " +
          $"thread {ThreadId} is held in it. DrHook asked the runtime to abort it, and it did not end; ICorDebug cannot detach while it is held.";
}
