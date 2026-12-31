// A step made of breakpoints alone (ADR-024). On Windows arm64 a thread that passes one of the traps .NET's step sets is let
// through with the processor's single-step flag and no stop, and when .NET's own APC for suspending threads reaches it just then,
// the program dies with Internal CLR error 0x80131506 (finding 177, dotnet/runtime issue 139968). A thread that hits a breakpoint
// reports the hit and waits: the program stops, the hit is judged here, and the program runs on. So a step is breakpoints of
// DrHook's own where the stepped thread can stop next, and .NET's step is not armed.
//
// Every call is made with the target synchronized and the session's step gate held.

using SkyOmega.DrHook.Engine.Interop;

namespace SkyOmega.DrHook.Engine;

/// <summary>A step over is breakpoints at every statement of the method but the one the thread stands at, and at the place the method
/// returns to; a step out is the one at that place. The stepped thread's hit, in the frame the step began in or in a caller, is the
/// step's end, and every other hit is run on from. A step into is a step over with breakpoints more, at every way into a method that
/// has source (<see cref="SymbolReader.WaysIn"/>) of every module <paramref name="modules"/> gives: the stepped thread's hit at one
/// is the step's end in any frame, unless the code runs for an evaluation. They stay set until the step ends, or a stop is told to the caller: a breakpoint
/// taken away and set again while the stepped thread is at it is passed without a hit, and the step ends late (probes 172 and 177).
/// While the stepped thread is in a call that came back into the method, a recursion, the one breakpoint is where that call returns to.
/// A step over or into in a method with no source is .NET's, of one instruction, and so is any step of a thread with no frame.
/// The other arguments are <see cref="UnlistedBreakpoints"/>'s.</summary>
internal sealed class BreakpointStep(Func<string, SymbolReader?> symbolsFor, Func<List<(nint Module, string Name)>> modules, Func<nint, bool> hasQueued, Action<string, int> refused, Func<bool> isLost) : IStepBreakpoints
{
    private readonly UnlistedBreakpoints _made = new(hasQueued, refused, isLost);
    private readonly UnlistedBreakpoints _wayBack = new(hasQueued, refused, isLost); // where the frame the step began in stands, while _inside
    private readonly UnlistedBreakpoints _waysIn = new(hasQueued, refused, isLost);  // of a step into; each with the depth its hit is deeper than
    private int _threadId;   // the stepped thread; 0 when no step is made
    private int _depth;      // of its stack when the step began, by Frames.Depth
    private int _methods;    // and by the frames Frames.WalkManagedFrames gives
    private bool _over;      // a step over: the method's statements have breakpoints
    private bool _into;      // a step into: every way into a method with source has one
    private bool _inside;    // the stepped thread is in a call the statement made, which came back into the method: _made is taken away
    private bool _reached;   // the thread is at the step's end, and what is queued behind the hit has not come

    public bool Make(nint thread, ResumeKind kind)
    {
        _made.TakeAway();
        _wayBack.TakeAway();
        _waysIn.TakeAway();
        End();
        _made.Unname();
        _wayBack.Unname();
        _waysIn.Unname();
        if (kind is not (ResumeKind.StepInto or ResumeKind.StepOver or ResumeKind.StepOut)) return false;
        List<FrameInfo> frames = Frames.WalkManagedFrames(thread);
        if (frames.Count == 0) return false;
        IReadOnlyList<int> own = kind == ResumeKind.StepOut ? [] : StatementsOf(frames[0]);
        if (kind != ResumeKind.StepOut && own.Count == 0) return false; // no source: a step of one instruction, which is .NET's
        _threadId = RuntimeNavigation.ThreadId(thread);
        _depth = Frames.Depth(thread);
        _methods = frames.Count;
        _over = kind == ResumeKind.StepOver;
        _into = kind == ResumeKind.StepInto;
        // The statement the thread stands at is the last that begins at or before its offset. It gets none, as .NET's step has none
        // there: a step over a one-line lambda that a library calls in a loop ends after the loop (probe 175).
        int stoodAt = own.Where(offset => offset <= frames[0].IlOffset).DefaultIfEmpty(-1).Max();
        HashSet<int> ownWaysIn = kind == ResumeKind.StepInto ? NameWaysIn(frames[0], stoodAt) : [];
        _made.Name(thread, 0, frames[0].Token, own.Where(offset => offset != stoodAt && !ownWaysIn.Contains(offset)), _depth);
        // Where the method returns to: the address at which the nearest caller with source stands. A hit there is the step's only in
        // that caller's frame: in a recursion the same address is where the stepped method's own callee comes back to.
        int caller = frames.FindIndex(1, f => StatementsOf(f).Count > 0);
        if (caller > 0) _made.NameWhereItStands(thread, caller, Frames.DepthAt(thread, caller));
        // An exception is on the thread, in a finally or a catch: the method may be left for a caller's handler, and the runtime tells
        // of the handler once only, which it has done.
        if (ExceptionInspector.CurrentExceptionTypeName(thread) is not null) NameCallers(thread, frames, 1);
        _made.Set();
        _waysIn.Set();
        return true;
    }

    public void SetAgain(IReadOnlyCollection<int> standing)
    {
        // The stepped thread stands at the step's end still, with the user's breakpoint there to be judged: when that declines, the step has
        // ended there (AfterDecline). Forgotten, the step ended one statement later (probe 170 on omega-windows, 2026-12-30: another
        // thread's declined hit ran on meanwhile, and a condition that needs a thread lets the others run).
        if (_reached && standing.Contains(_threadId)) return;
        _reached = false;
        if (_threadId != 0)
        {
            (_inside ? _wayBack : _made).Set();
            _waysIn.Set();
        }
    }

    public StopInfo? Judge(in CallbackEvent e, StopInfo stop)
    {
        int? endsAt = _made.DepthOf(e.Breakpoint), wayBack = _wayBack.DepthOf(e.Breakpoint), deeperThan = _waysIn.DepthOf(e.Breakpoint);
        if (e.Kind != CallbackKind.BreakpointHit || (endsAt ?? wayBack ?? deeperThan) is null)
        {
            // A stop that is not the step's. Its breakpoints stay: the session takes them away if the stop is told to the caller (TakeAway).
            // The runtime has found the handler of an exception on the stepped thread, and nothing is unwound yet. If the handler is in a
            // caller, the method is left for it, and for the finally blocks on the way: the callers' statements are where the thread can stop
            // next. A handler in a method the statement called is none of the step's: its hits are deeper, and run on from.
            if (_threadId != 0 && e is { Kind: CallbackKind.Exception, Detail: (int)ExceptionStopKind.CatchHandlerFound } && RuntimeNavigation.ThreadId(e.Thread) == _threadId)
            {
                List<FrameInfo> thrown = Frames.WalkManagedFrames(e.Thread);
                if (thrown.Count < Frames.MostWalked) NameCallers(e.Thread, thrown, Math.Max(0, thrown.Count - _methods + 1));
                ComeBack(); // the call may be left without a return
            }
            return stop;
        }
        if (_threadId == 0) return null; // the step is over, or given up: a hit that was still to come
        // Another thread's hit, or a deeper frame's: a recursion. Run on from, without a limit: there is no step of .NET's to fall back on.
        if (RuntimeNavigation.ThreadId(e.Thread) != _threadId) return null;
        int depth = Frames.Depth(e.Thread);
        if (wayBack is not null)
        {
            // Back in the frame the step began in, inside the statement: the statements are where it stops next. A deeper call's return
            // to the same address is not that.
            if (_inside && depth <= _depth) ComeBack();
            return null;
        }
        if (deeperThan is int above)
        {
            // A way into a method. The statement the thread stood at is one only in a deeper frame: the method called again. And code
            // that runs for an evaluation, a condition's or the caller's own, is none of the step's.
            if (depth <= above || Evaluates(e.Thread)) return null;
        }
        else if (depth > endsAt)
        {
            if (_over && !_inside && depth > _depth && !Evaluates(e.Thread)) GoInside(e.Thread);
            return null;
        }
        _made.TakeAway();
        _wayBack.TakeAway();
        _waysIn.TakeAway();
        // The user's breakpoint at the same place queues behind this hit, and is then the stop. The Continue delivers it, and the target does not run.
        _reached = true;
        return AfterDecline(e.Thread);
    }

    public StopInfo? AfterDecline(nint thread)
    {
        if (!_reached || RuntimeNavigation.ThreadId(thread) != _threadId || hasQueued(thread)) return null;
        End();
        return new StopInfo(StopReason.Step);
    }

    public void TakeAway()
    {
        _made.TakeAway();
        _wayBack.TakeAway();
        _waysIn.TakeAway();
    }

    public void GiveUp() => End();

    public void Forget()
    {
        End();
        _made.Forget();
        _wayBack.Forget();
        _waysIn.Forget();
    }

    /// <summary>A step into is under way, and the statement it began at may call into the module that has loaded: its ways in get
    /// breakpoints too. .NET's step ends in such a method, by Just My Code, which the session marks the module for at the same event.</summary>
    public void Loaded(nint module)
    {
        if (_threadId == 0 || !_into || _reached) return;
        if (symbolsFor(RuntimeNavigation.ModuleName(module)) is not { } symbols) return;
        RuntimeNavigation.AddRef(module);
        _waysIn.NameIn(module, symbols.WaysIn().SelectMany(method => method.Offsets.Select(offset => (method.Token, offset, 0))));
        _waysIn.Set();
    }

    private void End()
    {
        _threadId = 0;
        _reached = false;
        _inside = false;
    }

    /// <summary>The stepped thread has hit one of the step's breakpoints in a deeper frame: the statement it steps over made a call that
    /// came back into the method. Until that call returns, or an exception leaves it, no statement is the step's end, and each would stop
    /// the program at every call of the recursion: 1,600 stops for 400 calls. So they are taken away, for one breakpoint at the address
    /// the step's own frame stands at, where the call returns to.</summary>
    private void GoInside(nint thread)
    {
        List<FrameInfo> frames = Frames.WalkManagedFrames(thread);
        int began = frames.Count - _methods; // the frame the step began in
        if (frames.Count >= Frames.MostWalked || began <= 0 || Frames.DepthAt(thread, began) != _depth) return; // not found for sure: the statements stay
        _wayBack.Unname();
        _wayBack.NameWhereItStands(thread, began, _depth);
        _wayBack.Set();
        if (!_wayBack.AnySet) return;
        _made.TakeAway();
        _inside = true;
    }

    /// <summary>The stepped thread is back in the frame the step began in, or may leave the call another way: the statements, the place the
    /// method returns to and the callers' statements are where it can stop next.</summary>
    private void ComeBack()
    {
        _wayBack.TakeAway();
        _inside = false;
        _made.Set();
    }

    /// <summary>Name every way into a method with source, in every module that has symbols. A hit at one is the step's end in any frame,
    /// but at the statement the thread stands at only in a deeper one. Gives the ways into the method stood in: its statements that are
    /// named here.</summary>
    private HashSet<int> NameWaysIn(FrameInfo stoodIn, int stoodAt)
    {
        var own = new HashSet<int>();
        foreach ((nint module, string name) in modules())
        {
            if (symbolsFor(name) is not { } symbols) { RuntimeNavigation.Release(module); continue; }
            bool stoodInIt = name == stoodIn.ModulePath;
            var statements = new List<(int, int, int)>();
            foreach ((int token, IReadOnlyList<int> offsets) in symbols.WaysIn())
                foreach (int offset in offsets)
                {
                    bool ofTheMethod = stoodInIt && token == stoodIn.Token;
                    if (ofTheMethod) own.Add(offset);
                    statements.Add((token, offset, ofTheMethod && offset == stoodAt ? _depth : 0));
                }
            _waysIn.NameIn(module, statements);
        }
        return own;
    }

    /// <summary>Whether the thread runs code for an evaluation, above the frame the step began in.</summary>
    private bool Evaluates(nint thread)
    {
        List<FrameInfo> frames = Frames.WalkManagedFrames(thread);
        int above = frames.Count >= Frames.MostWalked ? frames.Count : Math.Max(0, frames.Count - _methods);
        return frames.Take(above).Any(f => f.Method == Frames.EvaluationFrame);
    }

    /// <summary>The statements of every method with source that <paramref name="frames"/> has from <paramref name="from"/> down: the callers
    /// of the method the step began in.</summary>
    private void NameCallers(nint thread, List<FrameInfo> frames, int from)
    {
        var named = new HashSet<(string, int)>();
        for (int index = from; index < frames.Count; index++)
            if (StatementsOf(frames[index]) is { Count: > 0 } statements && named.Add((frames[index].ModulePath, frames[index].Token)))
                _made.Name(thread, index, frames[index].Token, statements, _depth);
    }

    private IReadOnlyList<int> StatementsOf(FrameInfo frame) =>
        frame is { IlOffset: >= 0, ModulePath.Length: > 0 } && symbolsFor(frame.ModulePath) is { } symbols ? symbols.Statements(frame.Token) : [];
}
