// The breakpoints of DrHook's own that a session sets for a step, in place of .NET's (ADR-024, BreakpointStep.cs), and what a session
// that steps with .NET's step has in their place: nothing.
//
// Every call is made with the target synchronized and the session's step gate held.

using SkyOmega.DrHook.Engine.Interop;

namespace SkyOmega.DrHook.Engine;

/// <summary>What a session sets in the target for its steps. Chosen when the session starts.</summary>
internal interface IStepBreakpoints
{
    /// <summary>Make the step of <paramref name="kind"/> on <paramref name="thread"/> of breakpoints alone; the target runs next. False
    /// when it is not made so: .NET's step is then armed.</summary>
    bool Make(nint thread, ResumeKind kind);

    /// <summary>The target runs on with the step still going, after a stop that was not for the caller. The threads of
    /// <paramref name="standing"/> do not run on: each stands at a stop that has its turn later, or runs the evaluation its own stop
    /// asked for (ADR-023). A step that has reached its end on one of them has reached it still.</summary>
    void SetAgain(IReadOnlyCollection<int> standing);

    /// <summary>The stop of the callback <paramref name="e"/>: <paramref name="stop"/>, or the step's end if it is a hit of one of the
    /// step's breakpoints. Null when it is no stop, and the target runs on.</summary>
    StopInfo? Judge(in CallbackEvent e, StopInfo stop);

    /// <summary>A user's breakpoint on <paramref name="thread"/> has declined its hit. The stop to make all the same, because the step
    /// ended at that place; or null.</summary>
    StopInfo? AfterDecline(nint thread);

    /// <summary>Nothing of the step may stay in the target. The step may go on.</summary>
    void TakeAway();

    /// <summary>The step is over, or given up: a hit still to come is no stop. Asks the target nothing.</summary>
    void GiveUp();

    /// <summary>The target has ended: let go of what is held, and ask it nothing.</summary>
    void Forget();

    /// <summary>A module has loaded, and the target runs next: a step under way may have places to stop in it.
    /// <paramref name="module"/> is the callback's own reference.</summary>
    void Loaded(nint module);
}

/// <summary>None: .NET's step alone, on every platform but Windows arm64.</summary>
internal sealed class NoStepBreakpoints : IStepBreakpoints
{
    public bool Make(nint thread, ResumeKind kind) => false;
    public void SetAgain(IReadOnlyCollection<int> standing) { }
    public StopInfo? Judge(in CallbackEvent e, StopInfo stop) => stop;
    public StopInfo? AfterDecline(nint thread) => null;
    public void TakeAway() { }
    public void GiveUp() { }
    public void Forget() { }
    public void Loaded(nint module) { }
}

/// <summary>Breakpoints of DrHook's own that a step has in the target. They are in no list and no reply. Each has the depth of the stepped
/// thread's stack down to which its hit is the step's: a hit in a deeper frame is not. <paramref name="hasQueued"/> asks whether another
/// callback of a thread waits behind the present one, and of 0 whether any thread's does (<c>ICorDebugController::HasQueuedCallbacks</c>);
/// <paramref name="refused"/> tells of a request the runtime refused; <paramref name="isLost"/> whether the debugger is lost, and nothing
/// may be asked.</summary>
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
