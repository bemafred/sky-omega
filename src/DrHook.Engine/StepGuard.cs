// What stands beside a step to stop the target if the step does not (ADR-021). On Windows arm64 .NET steps with the
// processor's single-step flag, and some machines lose it now and then: the step's stop never comes and the target runs on,
// in a tight loop past every pause (finding 154). A guard is a breakpoint of DrHook's own at a statement the step can reach.
//
// Every call is made with the target synchronized and the session's step gate held.

using SkyOmega.DrHook.Engine.Interop;

namespace SkyOmega.DrHook.Engine;

/// <summary>A step just armed: the stop's thread, what kind of step, and the stepper.</summary>
internal readonly record struct ArmedStep(nint Thread, ResumeKind Kind, nint Stepper);

/// <summary>What a session sets beside its steps. Chosen when the session starts.</summary>
internal interface IStepGuard
{
    /// <summary>A step was armed, and the target runs next.</summary>
    void Set(ArmedStep step);

    /// <summary>The target runs on with that step still going, after a stop that was not for the caller.</summary>
    void SetAgain();

    /// <summary>The stop of the callback <paramref name="e"/>: <paramref name="stop"/>, or the one a guard makes of it. Null when it is
    /// no stop, and the target runs on.</summary>
    StopInfo? Judge(in CallbackEvent e, StopInfo stop);

    /// <summary>A user's breakpoint on <paramref name="thread"/> has declined its hit. The stop to make all the same, because a guard
    /// had stopped the step at that place and the step's own stop does not follow; or null.</summary>
    StopInfo? AfterDecline(nint thread);

    /// <summary>Nothing of the guard may stay in the target. The step may go on.</summary>
    void TakeAway();

    /// <summary>The step is over, or given up: a hit still to come is no stop. Asks the target nothing.</summary>
    void GiveUp();

    /// <summary>The target has ended: let go of what is held, and ask it nothing.</summary>
    void Forget();
}

/// <summary>Nothing beside a step: every platform but Windows arm64, where no step has been lost.</summary>
internal sealed class NoStepGuard : IStepGuard
{
    public void Set(ArmedStep step) { }
    public void SetAgain() { }
    public StopInfo? Judge(in CallbackEvent e, StopInfo stop) => stop;
    public StopInfo? AfterDecline(nint thread) => null;
    public void TakeAway() { }
    public void GiveUp() { }
    public void Forget() { }
}

/// <summary>Breakpoints at every statement of the method a step over or into starts in, but the one the thread stands at, and of its
/// nearest caller with a PDB. They are gone at every stop the session is told of, so they are in no list, and no evaluation runs into
/// one. <paramref name="hasQueued"/> asks whether another callback of a thread waits behind the present one, and of 0 whether any thread's does
/// (<c>ICorDebugController::HasQueuedCallbacks</c>); <paramref name="refused"/> tells of a request the runtime refused;
/// <paramref name="isLost"/> whether the debugger is lost, and nothing may be asked.</summary>
internal sealed class StatementGuard(Func<string, SymbolReader?> symbolsFor, Func<nint, bool> hasQueued, Action<string, int> refused, Func<bool> isLost) : IStepGuard
{
    /// <summary>What the caller is told at a stop a guard made. It says what was seen: that the machine lost the step cannot be known. On
    /// machines that lose none, a guard ended about 1 step in 100, after a caught exception among others (probe 155).</summary>
    internal const string EndedByGuard =
        "A guard, a breakpoint DrHook sets beside a step on Windows arm64, stopped the target here, and the step's own stop did not come. " +
        "That happens when the machine loses the step, and now and then when it does not (finding 154).";

    internal const string EndedByGuardInto = " A method this step was to go into may have run through.";

    /// <summary>How many hits that are not the step's a step runs on from before its guards are taken away for good. A step over a call
    /// that comes back to the same method, or a method other threads run, hits a guard at every statement, and each hit is a stop of
    /// the whole target. .NET's step goes on alone then, as it does on every other platform. Passing a guard uses the flag too, and a
    /// thread that loses it there is stuck for ever: at about 10 that is as likely as a plain step's loss (finding 169). Until
    /// 2026-12-27 it was 1,000.</summary>
    internal const int HitsRunOnFrom = 10;

    /// <summary><see cref="HitsRunOnFrom"/>, unless a test needs its guards to outlast another thread's hits.</summary>
    internal int RunsOnFrom { get; set; } = HitsRunOnFrom;

    private readonly List<(nint Module, int Token, int Offset)> _places = [];
    private readonly HashSet<nint> _modules = [];             // held while _places names them
    private readonly Dictionary<nint, nint> _set = [];        // the breakpoints in the target, each with the function it holds
    private readonly Dictionary<nint, nint> _takenAway = [];  // others: held while a hit may be queued, which is known by the address
    private int _threadId;                                    // the stepped thread; 0 when no step is guarded
    private int _depth;
    private int _runOnFrom;
    private bool _into;
    private bool _reached;                                    // the thread is at a guard, and what is queued behind the hit has not come

    public void Set(ArmedStep step)
    {
        TakeAway();
        GiveUp();
        ReleasePlaces();
        if (step.Kind is not (ResumeKind.StepOver or ResumeKind.StepInto)) return; // .NET steps out with a breakpoint of its own
        List<FrameInfo> frames = Frames.WalkManagedFrames(step.Thread);
        if (frames.Count == 0 || StatementsOf(frames[0]) is not { Count: > 0 } own) return; // a step of one instruction: no statement to guard
        _threadId = RuntimeNavigation.ThreadId(step.Thread);
        _depth = Frames.Depth(step.Thread);
        _runOnFrom = 0;
        _into = step.Kind == ResumeKind.StepInto;
        Name(step.Thread, 0, frames[0].Token, own.Where(offset => offset != frames[0].IlOffset));
        int caller = frames.FindIndex(1, f => StatementsOf(f).Count > 0);
        if (caller > 0 && (frames[caller].Token, frames[caller].ModulePath) != (frames[0].Token, frames[0].ModulePath))
            Name(step.Thread, caller, frames[caller].Token, StatementsOf(frames[caller]));
        SetAgain();
    }

    public void SetAgain()
    {
        _reached = false;
        if (_threadId == 0 || _set.Count > 0) return;
        if (!hasQueued(0)) Release(_takenAway); // of no thread: no hit of theirs is still to come
        foreach ((nint module, int token, int offset) in _places)
        {
            if (isLost()) return;
            if (Breakpoints.TryCreateAtOffset(module, (uint)token, (uint)offset, out nint function, out nint breakpoint))
                _set[breakpoint] = function;
        }
    }

    public StopInfo? Judge(in CallbackEvent e, StopInfo stop)
    {
        if (e.Kind != CallbackKind.BreakpointHit || !(_set.ContainsKey(e.Breakpoint) || _takenAway.ContainsKey(e.Breakpoint)))
        {
            TakeAway();
            if (e.Kind == CallbackKind.StepComplete) GiveUp(); // the step's own end: the end of another is no stop, and does not come here
            return stop;
        }
        if (_threadId == 0) return null;
        // Another thread's hit, or a deeper frame's: a recursion, or an exception filter, which runs above its own method.
        if (RuntimeNavigation.ThreadId(e.Thread) != _threadId || Frames.Depth(e.Thread) > _depth)
        {
            if (++_runOnFrom >= RunsOnFrom)
            {
                TakeAway();
                GiveUp();
            }
            return null;
        }
        TakeAway();
        // The user's breakpoint and the step's own stop queue behind a guard at the same place, and one of them is the stop.
        // The Continue delivers it, and the target does not run.
        _reached = true;
        return AfterDecline(e.Thread);
    }

    public StopInfo? AfterDecline(nint thread)
    {
        if (!_reached || RuntimeNavigation.ThreadId(thread) != _threadId || hasQueued(thread)) return null;
        GiveUp();
        return new StopInfo(StopReason.Step, Detail: _into ? EndedByGuard + EndedByGuardInto : EndedByGuard, StepEndedByGuard: true);
    }

    public void TakeAway()
    {
        foreach ((nint breakpoint, nint function) in _set)
        {
            if (isLost()) return;
            if (Breakpoints.Deactivate(breakpoint) is < 0 and int hr) refused("Breakpoints.Deactivate (a step's guard)", hr);
            _takenAway[breakpoint] = function;
        }
        _set.Clear();
    }

    public void GiveUp()
    {
        _threadId = 0;
        _reached = false;
    }

    public void Forget()
    {
        GiveUp();
        if (isLost()) return;
        Release(_set);
        Release(_takenAway);
        ReleasePlaces();
    }

    private static void Release(Dictionary<nint, nint> breakpoints)
    {
        foreach ((nint breakpoint, nint function) in breakpoints)
        {
            RuntimeNavigation.Release(breakpoint);
            RuntimeNavigation.Release(function);
        }
        breakpoints.Clear();
    }

    private void ReleasePlaces()
    {
        foreach (nint module in _modules) RuntimeNavigation.Release(module);
        _modules.Clear();
        _places.Clear();
    }

    private void Name(nint thread, int frame, int token, IEnumerable<int> offsets)
    {
        nint module = Frames.ModuleAt(thread, frame);
        if (module == 0) return;
        if (!_modules.Add(module)) RuntimeNavigation.Release(module); // the same module, held already
        _places.AddRange(offsets.Select(offset => (module, token, offset)));
    }

    private IReadOnlyList<int> StatementsOf(FrameInfo frame) =>
        frame is { IlOffset: >= 0, ModulePath.Length: > 0 } && symbolsFor(frame.ModulePath) is { } symbols ? symbols.Statements(frame.Token) : [];
}
