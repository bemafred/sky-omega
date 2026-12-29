// The breakpoints of DrHook's own that a session sets for a step: beside .NET's step, to stop the target if the step does not
// (ADR-021), or in place of it (ADR-024, BreakpointStep.cs). On Windows arm64 .NET steps with the processor's single-step flag, and
// some machines lose it now and then: the step's stop never comes and the target runs on, in a tight loop past every pause
// (finding 154). A guard is a breakpoint of DrHook's own at a statement the step can reach.
//
// Every call is made with the target synchronized and the session's step gate held.

using SkyOmega.DrHook.Engine.Interop;

namespace SkyOmega.DrHook.Engine;

/// <summary>A step just armed: the stop's thread, what kind of step, and the stepper.</summary>
internal readonly record struct ArmedStep(nint Thread, ResumeKind Kind, nint Stepper);

/// <summary>What a session sets in the target for its steps. Chosen when the session starts.</summary>
internal interface IStepBreakpoints
{
    /// <summary>Make the step of <paramref name="kind"/> on <paramref name="thread"/> of breakpoints alone; the target runs next. False
    /// when it is not made so: .NET's step is then armed, and <see cref="Set"/> follows.</summary>
    bool Make(nint thread, ResumeKind kind);

    /// <summary>A step of .NET's was armed, and the target runs next.</summary>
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

    /// <summary>A module has loaded, and the target runs next: a step under way may have places to stop in it.
    /// <paramref name="module"/> is the callback's own reference.</summary>
    void Loaded(nint module);
}

/// <summary>None: .NET's step alone, on every platform but Windows arm64, where no step has been lost.</summary>
internal sealed class NoStepBreakpoints : IStepBreakpoints
{
    public bool Make(nint thread, ResumeKind kind) => false;
    public void Set(ArmedStep step) { }
    public void SetAgain() { }
    public StopInfo? Judge(in CallbackEvent e, StopInfo stop) => stop;
    public StopInfo? AfterDecline(nint thread) => null;
    public void TakeAway() { }
    public void GiveUp() { }
    public void Forget() { }
    public void Loaded(nint module) { }
}

/// <summary>Breakpoints at every statement of the method a step over or into starts in, but the one the thread stands at, and of its
/// nearest caller with a PDB. They are gone at every stop the session is told of, so they are in no list, and no evaluation runs into
/// one. <paramref name="hasQueued"/> asks whether another callback of a thread waits behind the present one, and of 0 whether any thread's does
/// (<c>ICorDebugController::HasQueuedCallbacks</c>); <paramref name="refused"/> tells of a request the runtime refused;
/// <paramref name="isLost"/> whether the debugger is lost, and nothing may be asked.</summary>
internal sealed class StatementGuard(Func<string, SymbolReader?> symbolsFor, Func<nint, bool> hasQueued, Action<string, int> refused, Func<bool> isLost) : IStepBreakpoints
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

    private readonly UnlistedBreakpoints _guards = new(hasQueued, refused, isLost);
    private int _threadId;                                    // the stepped thread; 0 when no step is guarded
    private int _depth;
    private int _runOnFrom;
    private bool _into;
    private bool _reached;                                    // the thread is at a guard, and what is queued behind the hit has not come

    public bool Make(nint thread, ResumeKind kind) => false;

    public void Set(ArmedStep step)
    {
        TakeAway();
        GiveUp();
        _guards.Unname();
        if (step.Kind is not (ResumeKind.StepOver or ResumeKind.StepInto)) return; // .NET steps out with a breakpoint of its own
        List<FrameInfo> frames = Frames.WalkManagedFrames(step.Thread);
        if (frames.Count == 0 || StatementsOf(frames[0]) is not { Count: > 0 } own) return; // a step of one instruction: no statement to guard
        _threadId = RuntimeNavigation.ThreadId(step.Thread);
        _depth = Frames.Depth(step.Thread);
        _runOnFrom = 0;
        _into = step.Kind == ResumeKind.StepInto;
        _guards.Name(step.Thread, 0, frames[0].Token, own.Where(offset => offset != frames[0].IlOffset), _depth);
        int caller = frames.FindIndex(1, f => StatementsOf(f).Count > 0);
        if (caller > 0 && (frames[caller].Token, frames[caller].ModulePath) != (frames[0].Token, frames[0].ModulePath))
            _guards.Name(step.Thread, caller, frames[caller].Token, StatementsOf(frames[caller]), _depth);
        SetAgain();
    }

    public void SetAgain()
    {
        _reached = false;
        if (_threadId != 0) _guards.Set();
    }

    public StopInfo? Judge(in CallbackEvent e, StopInfo stop)
    {
        if (e.Kind != CallbackKind.BreakpointHit || _guards.DepthOf(e.Breakpoint) is null)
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

    public void TakeAway() => _guards.TakeAway();

    public void GiveUp()
    {
        _threadId = 0;
        _reached = false;
    }

    public void Forget()
    {
        GiveUp();
        _guards.Forget();
    }

    public void Loaded(nint module) { } // the guards are in the method the step began in and its caller, which are loaded

    private IReadOnlyList<int> StatementsOf(FrameInfo frame) =>
        frame is { IlOffset: >= 0, ModulePath.Length: > 0 } && symbolsFor(frame.ModulePath) is { } symbols ? symbols.Statements(frame.Token) : [];
}

/// <summary>Breakpoints of DrHook's own that a step has in the target. They are in no list and no reply. Each has the depth of the stepped
/// thread's stack down to which its hit is the step's: a hit in a deeper frame is not. <paramref name="hasQueued"/>,
/// <paramref name="refused"/> and <paramref name="isLost"/> are <see cref="StatementGuard"/>'s.</summary>
internal sealed class UnlistedBreakpoints(Func<nint, bool> hasQueued, Action<string, int> refused, Func<bool> isLost)
{
    // Where they are to be. With a method's token, Held is its module and Offset an IL offset; with none, Held is compiled code and
    // Offset an offset in it.
    private readonly Dictionary<(nint Held, int Token, int Offset), int> _places = [];
    private readonly HashSet<nint> _held = [];                               // held while _places names them
    private readonly HashSet<(nint Held, int Token, int Offset)> _placed = []; // the places that have a breakpoint in the target
    private readonly Dictionary<nint, (nint Function, int Depth)> _set = []; // the breakpoints in the target, each with the function it holds
    private readonly Dictionary<nint, (nint Function, int Depth)> _takenAway = []; // others: held while a hit may be queued, which is known by the address

    /// <summary>Whether any is in the target.</summary>
    public bool AnySet => _set.Count > 0;

    /// <summary>Name the statements at <paramref name="offsets"/> of the method <paramref name="token"/>, which the frame that
    /// <see cref="Frames.WalkManagedFrames"/> gives at <paramref name="frame"/> runs. A place named already keeps its depth.</summary>
    public void Name(nint thread, int frame, int token, IEnumerable<int> offsets, int depth)
    {
        nint module = Frames.ModuleAt(thread, frame);
        if (module == 0) return;
        if (!_held.Add(module)) RuntimeNavigation.Release(module); // the same module, held already
        foreach (int offset in offsets) _places.TryAdd((module, token, offset), depth);
    }

    /// <summary>Name statements of methods of <paramref name="module"/>, each with its depth. The module is the caller's reference: it is
    /// held here, or released.</summary>
    public void NameIn(nint module, IEnumerable<(int Token, int Offset, int Depth)> statements)
    {
        if (!_held.Add(module)) RuntimeNavigation.Release(module);
        foreach ((int token, int offset, int depth) in statements) _places.TryAdd((module, token, offset), depth);
    }

    /// <summary>Name the place in its compiled code at which the frame at <paramref name="frame"/> stands: where the method it called
    /// returns to (probe 174).</summary>
    public void NameWhereItStands(nint thread, int frame, int depth)
    {
        nint code = Frames.CompiledCodeAt(thread, frame, out uint offset);
        if (code == 0) return;
        if (!_held.Add(code)) RuntimeNavigation.Release(code);
        _places.TryAdd((code, 0, (int)offset), depth);
    }

    /// <summary>Set a breakpoint at every place named that has none.</summary>
    public void Set()
    {
        if (_placed.Count == _places.Count) return;
        if (_set.Count == 0 && !hasQueued(0)) Release(_takenAway); // of no thread: no hit of theirs is still to come
        foreach (((nint held, int token, int offset), int depth) in _places)
        {
            if (isLost()) return;
            if (!_placed.Add((held, token, offset))) continue;
            nint function = 0, breakpoint;
            int hr = token == 0
                ? Breakpoints.CreateInCompiledCode(held, (uint)offset, out breakpoint)
                : Breakpoints.Create(held, (uint)token, (uint)offset, out function, out breakpoint);
            if (hr >= 0) _set[breakpoint] = (function, depth);
        }
    }

    /// <summary>The depth of one of these, set or taken away; null for any other breakpoint.</summary>
    public int? DepthOf(nint breakpoint) =>
        _set.TryGetValue(breakpoint, out var set) ? set.Depth : _takenAway.TryGetValue(breakpoint, out var takenAway) ? takenAway.Depth : null;

    /// <summary>None of them stays in the target. The places stay named.</summary>
    public void TakeAway()
    {
        foreach ((nint breakpoint, (nint Function, int Depth) held) in _set)
        {
            if (isLost()) return;
            if (Breakpoints.Deactivate(breakpoint) is < 0 and int hr) refused("Breakpoints.Deactivate (a step's breakpoint)", hr);
            _takenAway[breakpoint] = held;
        }
        _set.Clear();
        _placed.Clear();
    }

    /// <summary>No place is named any more.</summary>
    public void Unname()
    {
        foreach (nint held in _held) RuntimeNavigation.Release(held);
        _held.Clear();
        _places.Clear();
        _placed.Clear();
    }

    /// <summary>The target has ended: let go of what is held, and ask it nothing.</summary>
    public void Forget()
    {
        if (isLost()) return;
        Release(_set);
        Release(_takenAway);
        Unname();
    }

    private static void Release(Dictionary<nint, (nint Function, int Depth)> breakpoints)
    {
        foreach ((nint breakpoint, (nint function, _)) in breakpoints)
        {
            RuntimeNavigation.Release(breakpoint);
            if (function != 0) RuntimeNavigation.Release(function);
        }
        breakpoints.Clear();
    }
}
