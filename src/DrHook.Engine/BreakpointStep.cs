// A step made of breakpoints alone (ADR-024). On Windows arm64 a thread that passes one of the traps .NET's step sets is let
// through with the processor's single-step flag and no stop, and when .NET's own APC for suspending threads reaches it just then,
// the program dies with Internal CLR error 0x80131506 (finding 177, dotnet/runtime issue 139968). A thread that hits a breakpoint
// reports the hit and waits: the program stops, the hit is judged here, and the program runs on. So a step over and a step out
// are breakpoints of DrHook's own where the stepped thread can stop next, and .NET's step is not armed.
//
// Every call is made with the target synchronized and the session's step gate held.

using SkyOmega.DrHook.Engine.Interop;

namespace SkyOmega.DrHook.Engine;

/// <summary>A step over is breakpoints at every statement of the method but the one the thread stands at, and at the place the method
/// returns to; a step out is the one at that place. The stepped thread's hit, in the frame the step began in or in a caller, is the
/// step's end, and every other hit is run on from. They stay set until the step ends, or a stop is told to the caller: a breakpoint
/// taken away and set again while the stepped thread is at it is passed without a hit, and the step ends late (probes 172 and 177).
/// While the stepped thread is in a call that came back into the method, a recursion, the one breakpoint is where that call returns to.
/// A step into, and a step in a method with no source, are .NET's, with <paramref name="besideRuntimeStep"/> beside them. The other
/// arguments are <see cref="StatementGuard"/>'s.</summary>
internal sealed class BreakpointStep(Func<string, SymbolReader?> symbolsFor, Func<nint, bool> hasQueued, Action<string, int> refused, Func<bool> isLost, IStepBreakpoints besideRuntimeStep) : IStepBreakpoints
{
    private readonly UnlistedBreakpoints _made = new(hasQueued, refused, isLost);
    private readonly UnlistedBreakpoints _wayBack = new(hasQueued, refused, isLost); // where the frame the step began in stands, while _inside
    private int _threadId;   // the stepped thread; 0 when no step is made
    private int _depth;      // of its stack when the step began, by Frames.Depth
    private int _methods;    // and by the frames Frames.WalkManagedFrames gives
    private bool _over;      // a step over: the method's statements have breakpoints
    private bool _inside;    // the stepped thread is in a call the statement made, which came back into the method: _made is taken away
    private bool _reached;   // the thread is at the step's end, and what is queued behind the hit has not come

    public bool Make(nint thread, ResumeKind kind)
    {
        _made.TakeAway();
        _wayBack.TakeAway();
        End();
        _made.Unname();
        _wayBack.Unname();
        if (kind is not (ResumeKind.StepOver or ResumeKind.StepOut)) return false;
        List<FrameInfo> frames = Frames.WalkManagedFrames(thread);
        if (frames.Count == 0) return false;
        IReadOnlyList<int> own = kind == ResumeKind.StepOver ? StatementsOf(frames[0]) : [];
        if (kind == ResumeKind.StepOver && own.Count == 0) return false; // no source: a step of one instruction, which is .NET's
        _threadId = RuntimeNavigation.ThreadId(thread);
        _depth = Frames.Depth(thread);
        _methods = frames.Count;
        _over = kind == ResumeKind.StepOver;
        // The statement the thread stands at is the last that begins at or before its offset. It gets none, as .NET's step has none
        // there: a step over a one-line lambda that a library calls in a loop ends after the loop (probe 175).
        int stoodAt = own.Where(offset => offset <= frames[0].IlOffset).DefaultIfEmpty(-1).Max();
        _made.Name(thread, 0, frames[0].Token, own.Where(offset => offset != stoodAt), _depth);
        // Where the method returns to: the address at which the nearest caller with source stands. A hit there is the step's only in
        // that caller's frame: in a recursion the same address is where the stepped method's own callee comes back to.
        int caller = frames.FindIndex(1, f => StatementsOf(f).Count > 0);
        if (caller > 0) _made.NameWhereItStands(thread, caller, Frames.DepthAt(thread, caller));
        // An exception is on the thread, in a finally or a catch: the method may be left for a caller's handler, and the runtime tells
        // of the handler once only, which it has done.
        if (ExceptionInspector.CurrentExceptionTypeName(thread) is not null) NameCallers(thread, frames, 1);
        _made.Set();
        return true;
    }

    public void Set(ArmedStep step) => besideRuntimeStep.Set(step);

    public void SetAgain()
    {
        _reached = false;
        if (_threadId != 0) (_inside ? _wayBack : _made).Set();
        besideRuntimeStep.SetAgain();
    }

    public StopInfo? Judge(in CallbackEvent e, StopInfo stop)
    {
        if (e.Kind != CallbackKind.BreakpointHit || (_made.DepthOf(e.Breakpoint) ?? _wayBack.DepthOf(e.Breakpoint)) is not int endsAt)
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
            return besideRuntimeStep.Judge(e, stop);
        }
        if (_threadId == 0) return null; // the step is over, or given up: a hit that was still to come
        // Another thread's hit, or a deeper frame's: a recursion. Run on from, without a limit: there is no step of .NET's to fall back on.
        if (RuntimeNavigation.ThreadId(e.Thread) != _threadId) return null;
        int depth = Frames.Depth(e.Thread);
        if (_wayBack.DepthOf(e.Breakpoint) is not null)
        {
            // Back in the frame the step began in, inside the statement: the statements are where it stops next. A deeper call's return
            // to the same address is not that.
            if (_inside && depth <= _depth) ComeBack();
            return null;
        }
        if (depth > endsAt)
        {
            if (_over && !_inside && depth > _depth) GoInside(e.Thread);
            return null;
        }
        _made.TakeAway();
        _wayBack.TakeAway();
        // The user's breakpoint at the same place queues behind this hit, and is then the stop. The Continue delivers it, and the target does not run.
        _reached = true;
        return AfterDecline(e.Thread);
    }

    public StopInfo? AfterDecline(nint thread)
    {
        if (!_reached || RuntimeNavigation.ThreadId(thread) != _threadId) return besideRuntimeStep.AfterDecline(thread);
        if (hasQueued(thread)) return null;
        End();
        return new StopInfo(StopReason.Step);
    }

    public void TakeAway()
    {
        _made.TakeAway();
        _wayBack.TakeAway();
        besideRuntimeStep.TakeAway();
    }

    public void GiveUp()
    {
        End();
        besideRuntimeStep.GiveUp();
    }

    public void Forget()
    {
        End();
        _made.Forget();
        _wayBack.Forget();
        besideRuntimeStep.Forget();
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
