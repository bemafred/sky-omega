// Walk the managed call stack of a stopped thread → structured frame data: method name (from
// metadata), the module file path (for symbol lookup), the method token, and the current IL
// offset (for source-line mapping). Raw V-table (slots from cordebug.idl order), validated by
// probes 14/16. A thread's stack is a list of chains, newest first, and ICorDebugFrame.GetCaller ends
// at its chain's oldest frame: an evaluation has a chain of its own, above the code it interrupted, and
// native code between managed frames splits them into chains too. So the walk goes through every chain.
// Each frame's IL offset comes from QI to ICorDebugILFrame → GetIP. Line resolution itself lives in
// DebugSession (it owns the SymbolReader cache) — Frames stays pure interop.
//
// PRECONDITION: process synchronized. Frames whose token isn't an mdMethodDef are "[external]".

namespace SkyOmega.DrHook.Engine.Interop;

/// <summary>One walked frame: its "Type.Method" name, the module file path (for the PDB), the
/// <c>mdMethodDef</c> token, and the current IL offset (-1 if unavailable).</summary>
internal readonly record struct FrameInfo(string Method, string ModulePath, int Token, int IlOffset);

internal static unsafe class Frames
{
    private const int ThreadGetActiveChain = 14; // ICorDebugThread
    private const int ChainGetCaller = 6;         // ICorDebugChain
    private const int ChainGetActiveFrame = 12;
    private const int FrameGetFunction = 5;       // ICorDebugFrame
    private const int FrameGetFunctionToken = 6;
    private const int FrameGetCaller = 8;
    private const int FunctionGetModule = 3;      // ICorDebugFunction
    private const int ILFrameGetIP = 11;          // ICorDebugILFrame
    private const int InternalFrameGetFrameType = 11; // ICorDebugInternalFrame
    private const int StubFrameFuncEval = 5;      // CorDebugInternalFrameType.STUBFRAME_FUNC_EVAL

    private static readonly Guid IID_ICorDebugILFrame = new("03E26311-4F76-11D3-88C6-006097945418");
    private static readonly Guid IID_ICorDebugInternalFrame = new("B92CC7F7-9D2D-45C4-BC2B-621FCC9DFBF4");

    /// <summary>The runtime's own frame at the start of an evaluation: the frames above it are the evaluated code's, those
    /// below it the code the evaluation interrupted. It gives the evaluated method's token, and read as a method it showed
    /// that method twice (dogfood, 2026-12-22).</summary>
    public const string EvaluationFrame = "[evaluation]";

    private static nint Slot(nint pUnk, int index) => ((nint*)*(nint*)pUnk)[index];

    /// <summary>Whether the frame is one of the runtime's own while it handles an exception. ICorDebug gives none of them on .NET 10. On
    /// .NET 11 they stand above the method that threw, and between it and a filter that runs (finding 168): no frame here is one.</summary>
    private static bool IsExceptionHandling(FrameInfo frame) =>
        frame.Method.StartsWith("System.Runtime.EH.", StringComparison.Ordinal) && Path.GetFileNameWithoutExtension(frame.ModulePath) == "System.Private.CoreLib";

    /// <summary>The most frames <see cref="WalkManagedFrames"/> gives.</summary>
    public const int MostWalked = 256;

    /// <summary>Walk the managed call stack (top frame first), through every chain of the thread. At most <see cref="MostWalked"/> frames.</summary>
    public static List<FrameInfo> WalkManagedFrames(nint pThread)
    {
        List<FrameInfo> frames = new();
        if (pThread == 0) return frames;

        nint chain = OutPtr(pThread, ThreadGetActiveChain);
        for (int chains = 0; chain != 0 && chains < 64 && frames.Count < MostWalked; chains++)
        {
            nint frame = OutPtr(chain, ChainGetActiveFrame); // none in a chain of native code
            while (frame != 0)
            {
                if (Describe(frame) is var told && !IsExceptionHandling(told)) frames.Add(told);
                nint caller = frames.Count < MostWalked ? OutPtr(frame, FrameGetCaller) : 0;
                RuntimeNavigation.Release(frame);
                frame = caller;
            }
            nint older = OutPtr(chain, ChainGetCaller);
            RuntimeNavigation.Release(chain);
            chain = older;
        }
        if (chain != 0) RuntimeNavigation.Release(chain);
        return frames;
    }

    /// <summary>The thread's newest managed frame, the one <see cref="WalkManagedFrames"/> gives first, OWNED by the caller;
    /// 0 if it has none. A thread whose newest frame is native has no active frame: on Windows a thread waiting in the
    /// runtime (<c>Thread.Sleep</c>) or in a P/Invoke gave none (probe 138, step 1). Its managed frames are in the chains
    /// below the native one.</summary>
    public static nint NewestFrame(nint pThread) => FrameAt(pThread, 0);

    /// <summary>What <see cref="WalkManagedFrames"/> gives first, without the rest of the walk; null for a thread with no frame.</summary>
    public static FrameInfo? Newest(nint pThread)
    {
        nint frame = NewestFrame(pThread);
        if (frame == 0) return null;
        FrameInfo told = Describe(frame);
        RuntimeNavigation.Release(frame);
        return told;
    }

    /// <summary>The frame that <see cref="WalkManagedFrames"/> gives at <paramref name="index"/>, OWNED by the caller; 0 if the
    /// thread has no such frame.</summary>
    public static nint FrameAt(nint pThread, int index)
    {
        if (pThread == 0 || index < 0) return 0;
        nint chain = OutPtr(pThread, ThreadGetActiveChain);
        for (int chains = 0, at = 0; chain != 0 && chains < 64; chains++)
        {
            nint frame = OutPtr(chain, ChainGetActiveFrame);
            while (frame != 0)
            {
                if (!IsExceptionHandling(Describe(frame)) && at++ == index) { RuntimeNavigation.Release(chain); return frame; }
                nint caller = OutPtr(frame, FrameGetCaller);
                RuntimeNavigation.Release(frame);
                frame = caller;
            }
            nint older = OutPtr(chain, ChainGetCaller);
            RuntimeNavigation.Release(chain);
            chain = older;
        }
        if (chain != 0) RuntimeNavigation.Release(chain);
        return 0;
    }

    /// <summary>How many managed frames the thread has. Every one is counted, the runtime's own for an exception too, where <see cref="WalkManagedFrames"/> stops at 256: two
    /// places in a deep recursion are told apart by it.</summary>
    public static int Depth(nint pThread)
    {
        int depth = 0;
        nint chain = pThread == 0 ? 0 : OutPtr(pThread, ThreadGetActiveChain);
        while (chain != 0)
        {
            nint frame = OutPtr(chain, ChainGetActiveFrame);
            while (frame != 0)
            {
                depth++;
                nint caller = OutPtr(frame, FrameGetCaller);
                RuntimeNavigation.Release(frame);
                frame = caller;
            }
            nint older = OutPtr(chain, ChainGetCaller);
            RuntimeNavigation.Release(chain);
            chain = older;
        }
        return depth;
    }

    /// <summary>How deep the frame that <see cref="WalkManagedFrames"/> gives at <paramref name="index"/> is, by <see cref="Depth"/>'s measure:
    /// the frames from it down. -1 if the thread has no such frame.</summary>
    public static int DepthAt(nint pThread, int index)
    {
        int all = 0, above = -1;
        nint chain = pThread == 0 || index < 0 ? 0 : OutPtr(pThread, ThreadGetActiveChain);
        for (int at = 0; chain != 0;)
        {
            nint frame = OutPtr(chain, ChainGetActiveFrame);
            while (frame != 0)
            {
                if (above < 0 && !IsExceptionHandling(Describe(frame)) && at++ == index) above = all;
                all++;
                nint caller = OutPtr(frame, FrameGetCaller);
                RuntimeNavigation.Release(frame);
                frame = caller;
            }
            nint older = OutPtr(chain, ChainGetCaller);
            RuntimeNavigation.Release(chain);
            chain = older;
        }
        return above < 0 ? -1 : all - above;
    }

    private const int FrameGetCode = 4;           // ICorDebugFrame (GetChain3, GetCode4, GetFunction5)
    private const int NativeFrameGetIP = 11;      // ICorDebugNativeFrame (ICorDebugFrame 3-10, GetIP11)
    private static readonly Guid IID_ICorDebugNativeFrame = new("03E26314-4F76-11D3-88C6-006097945418");

    /// <summary>The compiled code of the frame that <see cref="WalkManagedFrames"/> gives at <paramref name="index"/>, OWNED by the caller, and
    /// the <paramref name="offset"/> in it at which the frame stands: for a frame that has called another, the place the call returns to
    /// (<c>ICorDebugNativeFrame::GetIP</c>, and <c>ICorDebugFrame::GetCode</c> on that frame; probe 174). 0 if there is none.</summary>
    public static nint CompiledCodeAt(nint pThread, int index, out uint offset)
    {
        offset = 0;
        nint frame = FrameAt(pThread, index);
        if (frame == 0) return 0;
        Guid iid = IID_ICorDebugNativeFrame;
        nint native;
        int hr = ((delegate* unmanaged[Cdecl]<nint, Guid*, nint*, int>)Slot(frame, 0))(frame, &iid, &native);
        RuntimeNavigation.Release(frame);
        if (hr < 0 || native == 0) return 0;
        uint at;
        nint code = ((delegate* unmanaged[Cdecl]<nint, uint*, int>)Slot(native, NativeFrameGetIP))(native, &at) < 0 ? 0 : OutPtr(native, FrameGetCode);
        RuntimeNavigation.Release(native);
        offset = at;
        return code;
    }

    /// <summary>The module of the frame that <see cref="WalkManagedFrames"/> gives at <paramref name="index"/>, OWNED by the caller; 0 if
    /// there is none.</summary>
    public static nint ModuleAt(nint pThread, int index)
    {
        nint frame = FrameAt(pThread, index);
        if (frame == 0) return 0;
        nint function = OutPtr(frame, FrameGetFunction);
        RuntimeNavigation.Release(frame);
        if (function == 0) return 0;
        nint module = OutPtr(function, FunctionGetModule);
        RuntimeNavigation.Release(function);
        return module;
    }

    private static FrameInfo Describe(nint pFrame)
    {
        if (InternalFrameType(pFrame) == StubFrameFuncEval) return new FrameInfo(EvaluationFrame, "", 0, -1);

        uint token = OutUint(pFrame, FrameGetFunctionToken);
        if ((token >> 24) != 0x06) return new FrameInfo("[external]", "", 0, -1); // native/internal frame

        nint function = OutPtr(pFrame, FrameGetFunction);
        if (function == 0) return new FrameInfo("[external]", "", (int)token, -1);
        try
        {
            nint module = OutPtr(function, FunctionGetModule);
            if (module == 0) return new FrameInfo("[external]", "", (int)token, -1);
            try
            {
                string method = MetadataResolver.MethodName(module, token);
                string modulePath = RuntimeNavigation.ModuleName(module);
                return new FrameInfo(method, modulePath, (int)token, CurrentIlOffset(pFrame));
            }
            finally { RuntimeNavigation.Release(module); }
        }
        finally { RuntimeNavigation.Release(function); }
    }

    /// <summary>The <c>CorDebugInternalFrameType</c> of one of the runtime's own frames, or 0 for a frame of code.</summary>
    private static int InternalFrameType(nint pFrame)
    {
        var qi = (delegate* unmanaged[Cdecl]<nint, Guid*, nint*, int>)Slot(pFrame, 0);
        Guid iid = IID_ICorDebugInternalFrame;
        nint internalFrame;
        if (qi(pFrame, &iid, &internalFrame) < 0 || internalFrame == 0) return 0;
        try { return (int)OutUint(internalFrame, InternalFrameGetFrameType); }
        finally { RuntimeNavigation.Release(internalFrame); }
    }

    private static int CurrentIlOffset(nint pFrame)
    {
        // QI to ICorDebugILFrame, then GetIP(ULONG32* pnOffset, CorDebugMappingResult* pMapping).
        var qi = (delegate* unmanaged[Cdecl]<nint, Guid*, nint*, int>)Slot(pFrame, 0);
        Guid iid = IID_ICorDebugILFrame;
        nint ilFrame;
        if (qi(pFrame, &iid, &ilFrame) < 0 || ilFrame == 0) return -1;
        try
        {
            var getIp = (delegate* unmanaged[Cdecl]<nint, uint*, int*, int>)Slot(ilFrame, ILFrameGetIP);
            uint offset;
            int mapping;
            return getIp(ilFrame, &offset, &mapping) < 0 ? -1 : (int)offset;
        }
        finally { RuntimeNavigation.Release(ilFrame); }
    }

    private const int FunctionGetILCode = 6;      // ICorDebugFunction (GetModule3, GetClass4, GetToken5, GetILCode6)
    private const int CodeGetSize = 6;            // ICorDebugCode (IsIL3, GetFunction4, GetAddress5, GetSize6)

    /// <summary>The size in bytes of the IL of the method the thread's newest frame runs, or -1 if unavailable: the
    /// end of the IL range of a method's last statement.</summary>
    public static int NewestMethodIlSize(nint pThread)
    {
        if (pThread == 0) return -1;
        nint frame = NewestFrame(pThread);
        if (frame == 0) return -1;
        try
        {
            nint function = OutPtr(frame, FrameGetFunction);
            if (function == 0) return -1;
            try
            {
                nint code = OutPtr(function, FunctionGetILCode);
                if (code == 0) return -1;
                try
                {
                    uint size = 0;
                    return ((delegate* unmanaged[Cdecl]<nint, uint*, int>)Slot(code, CodeGetSize))(code, &size) < 0 ? -1 : (int)size;
                }
                finally { RuntimeNavigation.Release(code); }
            }
            finally { RuntimeNavigation.Release(function); }
        }
        finally { RuntimeNavigation.Release(frame); }
    }

    private static nint OutPtr(nint pUnk, int slot)
    {
        nint outPtr;
        return ((delegate* unmanaged[Cdecl]<nint, nint*, int>)Slot(pUnk, slot))(pUnk, &outPtr) < 0 ? 0 : outPtr;
    }

    private static uint OutUint(nint pUnk, int slot)
    {
        uint value;
        return ((delegate* unmanaged[Cdecl]<nint, uint*, int>)Slot(pUnk, slot))(pUnk, &value) < 0 ? 0 : value;
    }
}
