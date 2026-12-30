// Set a breakpoint at an IL offset of a method, by module and method token. Raw V-table (slots from cordebug.idl order), validated by probe 12. A hit later
// arrives as the ICorDebugManagedCallback::Breakpoint callback, which the pump classifies as a stopping event (StopReason.Breakpoint).
//
// The runtime binds a breakpoint when it compiles the method, so one can be set before the method is ever called. It binds only where the compiled code has a
// place at that very offset. In a Debug build every statement has one; in a Release build some have none. The runtime says so when it compiles
// (ICorDebugManagedCallback::BreakpointSetError), or refuses the breakpoint when the method has been compiled already (NoPlace). See finding 174.
//
// PRECONDITION: process synchronized (set at a stop).

using System.Runtime.InteropServices;

namespace SkyOmega.DrHook.Engine.Interop;

internal static unsafe class Breakpoints
{
    private const int ModuleGetFunctionFromToken = 9; // ICorDebugModule (IUnknown 0-2, own 3-)
    private const int FunctionGetILCode = 6;          // ICorDebugFunction (GetModule3, GetClass4, GetToken5, GetILCode6, GetNativeCode7, CreateBreakpoint8)
    private const int CodeCreateBreakpoint = 7;       // ICorDebugCode (IsIL3, GetFunction4, GetAddress5, GetSize6, CreateBreakpoint7)
    private const int BreakpointActivate = 3;         // ICorDebugBreakpoint (Activate3, IsActive4)
    private const int Module2GetJITCompilerFlags = 6; // ICorDebugModule2 (SetJMCStatus3, ApplyChanges4, SetJITCompilerFlags5, GetJITCompilerFlags6)
    private const int FunctionBreakpointGetFunction = 5; // ICorDebugFunctionBreakpoint (ICorDebugBreakpoint 3-4, GetFunction5, GetOffset6)
    private const int FunctionBreakpointGetOffset = 6;
    private const int FunctionGetModule = 3;
    private const int FunctionGetToken = 5;
    private const uint JitDisableOptimization = 0x2;  // the bit CORDEBUG_JIT_DISABLE_OPTIMIZATION (0x3) and CORDEBUG_JIT_ENABLE_ENC (0x7) have, and CORDEBUG_JIT_DEFAULT (0x1) has not

    /// <summary><c>CORDBG_E_UNABLE_TO_SET_BREAKPOINT</c>: the runtime has compiled the method, and no version of its code has a place at the offset.</summary>
    public const int NoPlace = unchecked((int)0x80131345);

    private static readonly Guid IID_ICorDebugModule2 = new("7FCC5FB5-49C0-41DE-9938-3B88B5B9ADD7");

    private static nint Slot(nint pUnk, int index) => ((nint*)*(nint*)pUnk)[index];

    /// <summary>Set a breakpoint in the method <paramref name="methodToken"/> of <paramref name="pModule"/>, at <paramref name="ilOffset"/>; 0 is the
    /// method's entry, after its prolog. Returns the HRESULT. On success the caller owns both references: they are kept while the breakpoint is set, and then released.</summary>
    public static int Create(nint pModule, uint methodToken, uint ilOffset, out nint pFunction, out nint pBreakpoint)
    {
        nint function = 0, code = 0, breakpoint = 0;
        // ICorDebugModule.GetFunctionFromToken(mdMethodDef, ICorDebugFunction**)
        int hr = ((delegate* unmanaged[Cdecl]<nint, uint, nint*, int>)Slot(pModule, ModuleGetFunctionFromToken))(pModule, methodToken, &function);
        // ICorDebugFunction.GetILCode(ICorDebugCode**): the IL code, which offsets address into.
        if (hr >= 0) hr = ((delegate* unmanaged[Cdecl]<nint, nint*, int>)Slot(function, FunctionGetILCode))(function, &code);
        // ICorDebugCode.CreateBreakpoint(ULONG32 offset, ICorDebugFunctionBreakpoint**)
        if (hr >= 0) hr = ((delegate* unmanaged[Cdecl]<nint, uint, nint*, int>)Slot(code, CodeCreateBreakpoint))(code, ilOffset, &breakpoint);
        // ICorDebugBreakpoint.Activate(BOOL)
        if (hr >= 0) hr = ((delegate* unmanaged[Cdecl]<nint, int, int>)Slot(breakpoint, BreakpointActivate))(breakpoint, 1);
        if (code != 0) RuntimeNavigation.Release(code);
        if (hr < 0)
        {
            if (breakpoint != 0) RuntimeNavigation.Release(breakpoint);
            if (function != 0) RuntimeNavigation.Release(function);
            function = breakpoint = 0;
        }
        pFunction = function;
        pBreakpoint = breakpoint;
        return hr;
    }

    /// <summary>Set a breakpoint in compiled code, at an offset in it (<c>ICorDebugCode::CreateBreakpoint</c> on a method's native code, which takes the
    /// offset as it is: <c>CordbCode::CreateBreakpoint</c>, debug/di/module.cpp, v11.0.1). Returns the HRESULT. On success the caller owns the reference.</summary>
    public static int CreateInCompiledCode(nint pCode, uint offset, out nint pBreakpoint)
    {
        nint breakpoint = 0;
        int hr = ((delegate* unmanaged[Cdecl]<nint, uint, nint*, int>)Slot(pCode, CodeCreateBreakpoint))(pCode, offset, &breakpoint);
        if (hr >= 0) hr = ((delegate* unmanaged[Cdecl]<nint, int, int>)Slot(breakpoint, BreakpointActivate))(breakpoint, 1);
        if (hr < 0 && breakpoint != 0)
        {
            RuntimeNavigation.Release(breakpoint);
            breakpoint = 0;
        }
        pBreakpoint = breakpoint;
        return hr;
    }

    /// <summary>Deactivate an active breakpoint via <c>ICorDebugBreakpoint.Activate(FALSE)</c>, and return its
    /// HRESULT. Caller still owns the reference and must <c>Release</c> after.</summary>
    public static int Deactivate(nint pBreakpoint)
        => ((delegate* unmanaged[Cdecl]<nint, int, int>)Slot(pBreakpoint, BreakpointActivate))(pBreakpoint, 0);

    /// <summary>Where a breakpoint is: its method, by the name of its module and its token, and its offset, in the method's IL or, for one
    /// set in compiled code, in that code. With <paramref name="named"/>, the method's name too. An empty module name and token 0 if the
    /// runtime does not say.</summary>
    public static (string ModulePath, int Token, int Offset, string Method) PlaceOf(nint pBreakpoint, bool named)
    {
        nint function = 0, module = 0;
        uint token = 0, offset = 0;
        if (pBreakpoint == 0) return ("", 0, 0, "");
        // ICorDebugFunctionBreakpoint.GetFunction(ICorDebugFunction**), and for a breakpoint in compiled code the function that code is of.
        if (((delegate* unmanaged[Cdecl]<nint, nint*, int>)Slot(pBreakpoint, FunctionBreakpointGetFunction))(pBreakpoint, &function) < 0 || function == 0) return ("", 0, 0, "");
        try
        {
            // ICorDebugFunctionBreakpoint.GetOffset(ULONG32*), ICorDebugFunction.GetToken(mdMethodDef*), ICorDebugFunction.GetModule(ICorDebugModule**)
            if (((delegate* unmanaged[Cdecl]<nint, uint*, int>)Slot(pBreakpoint, FunctionBreakpointGetOffset))(pBreakpoint, &offset) < 0) offset = 0;
            if (((delegate* unmanaged[Cdecl]<nint, uint*, int>)Slot(function, FunctionGetToken))(function, &token) < 0) return ("", 0, 0, "");
            if (((delegate* unmanaged[Cdecl]<nint, nint*, int>)Slot(function, FunctionGetModule))(function, &module) < 0 || module == 0) return ("", 0, 0, "");
            try { return (RuntimeNavigation.ModuleName(module), (int)token, (int)offset, named ? MetadataResolver.MethodName(module, token) : ""); }
            finally { RuntimeNavigation.Release(module); }
        }
        finally { RuntimeNavigation.Release(function); }
    }

    /// <summary>Whether the runtime may optimize the module's code, as it may a Release build's (<c>ICorDebugModule2::GetJITCompilerFlags</c>).</summary>
    public static bool MayBeOptimized(nint pModule)
    {
        Guid iid = IID_ICorDebugModule2;
        nint module2;
        if (((delegate* unmanaged[Cdecl]<nint, Guid*, nint*, int>)Slot(pModule, 0))(pModule, &iid, &module2) < 0 || module2 == 0) return false;
        uint flags;
        int hr = ((delegate* unmanaged[Cdecl]<nint, uint*, int>)Slot(module2, Module2GetJITCompilerFlags))(module2, &flags);
        RuntimeNavigation.Release(module2);
        return hr >= 0 && (flags & JitDisableOptimization) == 0;
    }
}
