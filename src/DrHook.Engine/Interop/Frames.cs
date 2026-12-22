// Walk the managed call stack of a stopped thread → structured frame data: method name (from
// metadata), the module file path (for symbol lookup), the method token, and the current IL
// offset (for source-line mapping). Raw V-table (slots from cordebug.idl order), validated by
// probes 14/16. From the active frame, chase ICorDebugFrame.GetCaller up the stack; each frame's
// IL offset comes from QI to ICorDebugILFrame → GetIP. Line resolution itself lives in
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
    private const int ThreadGetActiveFrame = 15;
    private const int ChainGetCaller = 6;         // ICorDebugChain
    private const int ChainGetActiveFrame = 12;
    private const int FrameGetFunction = 5;       // ICorDebugFrame
    private const int FrameGetFunctionToken = 6;
    private const int FrameGetCaller = 8;
    private const int FunctionGetModule = 3;      // ICorDebugFunction
    private const int ILFrameGetIP = 11;          // ICorDebugILFrame

    private static readonly Guid IID_ICorDebugILFrame = new("03E26311-4F76-11D3-88C6-006097945418");

    private static nint Slot(nint pUnk, int index) => ((nint*)*(nint*)pUnk)[index];

    /// <summary>Walk the managed call stack (top frame first).</summary>
    public static List<FrameInfo> WalkManagedFrames(nint pThread)
    {
        List<FrameInfo> frames = new();
        if (pThread == 0) return frames;

        nint frame = OutPtr(pThread, ThreadGetActiveFrame);
        if (frame == 0) frame = NewestFrameOfTheChains(pThread);
        for (int guard = 0; frame != 0 && guard < 256; guard++)
        {
            frames.Add(Describe(frame));
            nint caller = OutPtr(frame, FrameGetCaller);
            RuntimeNavigation.Release(frame);
            frame = caller;
        }
        return frames;
    }

    /// <summary>A thread whose newest frame is native has no active frame: on Windows a thread waiting in the runtime
    /// (<c>Thread.Sleep</c>) or in a P/Invoke gave none, and its walk was empty (probe 138, step 1). Its managed frames are
    /// in the chains below the native one: the active chain, then each chain's caller, until one has an active frame.</summary>
    private static nint NewestFrameOfTheChains(nint pThread)
    {
        nint chain = OutPtr(pThread, ThreadGetActiveChain);
        for (int guard = 0; chain != 0 && guard < 64; guard++)
        {
            nint frame = OutPtr(chain, ChainGetActiveFrame);
            if (frame != 0) { RuntimeNavigation.Release(chain); return frame; }
            nint caller = OutPtr(chain, ChainGetCaller);
            RuntimeNavigation.Release(chain);
            chain = caller;
        }
        if (chain != 0) RuntimeNavigation.Release(chain);
        return 0;
    }

    private static FrameInfo Describe(nint pFrame)
    {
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

    /// <summary>The size in bytes of the IL of the method the thread's active frame runs, or -1 if unavailable: the
    /// end of the IL range of a method's last statement.</summary>
    public static int ActiveMethodIlSize(nint pThread)
    {
        if (pThread == 0) return -1;
        nint frame = OutPtr(pThread, ThreadGetActiveFrame);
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
