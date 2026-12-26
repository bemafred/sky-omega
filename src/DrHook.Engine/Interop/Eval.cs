// Function evaluation (func-eval) via ICorDebugEval — execute managed code IN the debuggee at a
// stop. Raw V-table (slots from cordebug.idl, verified). This is the EXPERIMENT path: netcoredbg's
// func-eval deadlocks on macOS/ARM64, but that was characterized in netcoredbg, not the platform —
// vsdbg/Rider eval fine, so the surface is reachable. Whether OUR ICorDebug usage deadlocks is the
// open question probe 19 answers. If it works, this is the foundation for conditional breakpoints
// and expression evaluation (the netcoredbg gap); if it deadlocks, this scaffold is reverted.
//
// Protocol: CreateEval on the stopped thread → CallFunction (sets up the call) → the caller
// Continues (runs the eval) → an EvalComplete (or EvalException) callback fires → GetResult reads
// the return value while still synchronized. A Continue that never produces EvalComplete is the
// deadlock signal (detected as a WaitForStop timeout in DebugSession).

namespace SkyOmega.DrHook.Engine.Interop;

internal static unsafe class Eval
{
    private const int ThreadCreateEval = 17;          // ICorDebugThread (… CreateStepper12 … CreateEval17)
    private const int EvalCallFunction = 3;           // ICorDebugEval (CallFunction3, NewObject4, …, NewString6, IsActive8, Abort9, GetResult10, …, CreateValue12)
    private const int EvalNewObject = 4;
    private const int EvalNewString = 6;
    private const int EvalAbort = 9;
    private const int EvalGetResult = 10;
    private const int EvalCreateValue = 12;
    private const int GenericValueSetValue = 8;       // ICorDebugGenericValue (after ICorDebugValue 3-6, GetValue7, SetValue8)
    private const int ModuleGetFunctionFromToken = 9; // ICorDebugModule

    private static readonly Guid IID_ICorDebugGenericValue = new("CC7BCAF8-8A68-11D2-983C-0000F808342D");
    private static readonly Guid IID_ICorDebugEval2 = new("FB0D9CE7-BE66-4683-9D32-A42A04E2FD91");
    private const int Eval2CallParameterizedFunction = 3;
    private const int ELEMENT_TYPE_I4 = 0x08;

    private static nint Slot(nint pUnk, int index) => ((nint*)*(nint*)pUnk)[index];

    /// <summary>Resolve an <c>mdMethodDef</c> to an <c>ICorDebugFunction</c> (owned; caller releases).</summary>
    public static nint GetFunction(nint pModule, uint methodToken)
    {
        var get = (delegate* unmanaged[Cdecl]<nint, uint, nint*, int>)Slot(pModule, ModuleGetFunctionFromToken);
        nint function;
        return get(pModule, methodToken, &function) < 0 ? 0 : function;
    }

    /// <summary>Create an evaluation on the (stopped) thread. Owned; caller releases. 0 when the stop names no thread (a
    /// Pause stop, the entry-module hold), as when ICorDebug refuses: an eval runs on a thread, and none stopped the
    /// process; every caller then reports <see cref="EvalStatus.SetupFailed"/>. Until 2026-12-15 it read thread 0's
    /// vtable, a <see cref="NullReferenceException"/> (probe 128, finding 128).</summary>
    public static nint CreateEval(nint pThread)
    {
        if (pThread == 0) return 0;
        var create = (delegate* unmanaged[Cdecl]<nint, nint*, int>)Slot(pThread, ThreadCreateEval);
        nint eval;
        return create(pThread, &eval) < 0 ? 0 : eval;
    }

    /// <summary>Set up a call to a static, parameterless <paramref name="pFunction"/>. The eval
    /// runs when the caller Continues; completion arrives as an EvalComplete/EvalException callback. Returns the
    /// runtime's HRESULT: a refusal, such as a thread that is not at a point an eval can start from, is told as itself
    /// (ADR-020 D1).</summary>
    public static int CallStaticNoArgs(nint pEval, nint pFunction)
    {
        // ICorDebugEval.CallFunction(ICorDebugFunction*, ULONG32 nArgs, ICorDebugValue* ppArgs[])
        var call = (delegate* unmanaged[Cdecl]<nint, nint, uint, nint, int>)Slot(pEval, EvalCallFunction);
        return call(pEval, pFunction, 0, 0);
    }

    /// <summary>Create an I4 eval value set to <paramref name="value"/> (an owned arg the caller
    /// passes to a call and releases). 0 on failure.</summary>
    public static nint CreateInt32(nint pEval, int value)
    {
        var createValue = (delegate* unmanaged[Cdecl]<nint, int, nint, nint*, int>)Slot(pEval, EvalCreateValue);
        nint pValue;
        if (createValue(pEval, ELEMENT_TYPE_I4, 0, &pValue) < 0 || pValue == 0) return 0;

        var qi = (delegate* unmanaged[Cdecl]<nint, Guid*, nint*, int>)Slot(pValue, 0);
        Guid iid = IID_ICorDebugGenericValue;
        nint generic;
        if (qi(pValue, &iid, &generic) < 0 || generic == 0) { RuntimeNavigation.Release(pValue); return 0; }
        try
        {
            int local = value;
            var setValue = (delegate* unmanaged[Cdecl]<nint, void*, int>)Slot(generic, GenericValueSetValue);
            if (setValue(generic, &local) < 0) { RuntimeNavigation.Release(pValue); return 0; }
        }
        finally { RuntimeNavigation.Release(generic); }
        return pValue;
    }

    /// <summary>Set up a call to <paramref name="pFunction"/> with one argument value (for an
    /// instance method, that single argument is <c>this</c>). Runs on the next Continue; completion
    /// arrives as EvalComplete/EvalException. Returns the runtime's HRESULT.</summary>
    public static int CallWithOneArg(nint pEval, nint pFunction, nint pArg)
    {
        var call = (delegate* unmanaged[Cdecl]<nint, nint, uint, nint*, int>)Slot(pEval, EvalCallFunction);
        nint args = pArg; // single-element ICorDebugValue*[]
        return call(pEval, pFunction, 1, &args);
    }

    /// <summary>Set up a call to <paramref name="pFunction"/> with N argument values (the
    /// <c>ICorDebugValue*[]</c> passed to <c>CallFunction</c>); for an INSTANCE method, <c>args[0]</c> is
    /// <c>this</c> and the rest are the parameters. Generalizes <see cref="CallStaticNoArgs"/> (empty) and
    /// <see cref="CallWithOneArg"/> (one) — the shape <c>Render(window)</c> / <c>Save(path)</c> need (this + 1).
    /// Each entry is an owned eval value (a chained raw result, or a created primitive/string). Runs on the next
    /// Continue; completion arrives as EvalComplete/EvalException. Returns the runtime's HRESULT.</summary>
    public static int CallFunction(nint pEval, nint pFunction, ReadOnlySpan<nint> args)
    {
        var call = (delegate* unmanaged[Cdecl]<nint, nint, uint, nint*, int>)Slot(pEval, EvalCallFunction);
        fixed (nint* p = args) // null when empty → a no-arg (static) call
            return call(pEval, pFunction, (uint)args.Length, p);
    }

    /// <summary>Set up a call to <paramref name="method"/> on <paramref name="pThis"/>, of a generic type with its type's arguments
    /// (<c>ICorDebugEval2.CallParameterizedFunction</c>, finding 163). Runs on the next Continue. Returns the runtime's HRESULT.</summary>
    public static int CallMethod(nint pEval, MemberResolver.Method method, nint pThis)
    {
        Guid iid = IID_ICorDebugEval2;
        nint eval2;
        int hr = ((delegate* unmanaged[Cdecl]<nint, Guid*, nint*, int>)Slot(pEval, 0))(pEval, &iid, &eval2);
        if (hr < 0) return hr;
        fixed (nint* types = method.TypeArguments)
            hr = ((delegate* unmanaged[Cdecl]<nint, nint, uint, nint*, uint, nint*, int>)Slot(eval2, Eval2CallParameterizedFunction))
                (eval2, method.Function, (uint)method.TypeArguments.Length, types, method.IsStatic ? 0u : 1u, &pThis);
        RuntimeNavigation.Release(eval2);
        return hr;
    }

    /// <summary>Set up a CONSTRUCTION via <c>ICorDebugEval.NewObject</c>: allocate an instance and run
    /// <paramref name="pConstructor"/> (the type's <c>.ctor</c>) with <paramref name="args"/> — the ctor
    /// PARAMETERS only (NewObject allocates the instance, so there is no <c>this</c> arg, unlike
    /// <see cref="CallFunction"/>). Runs on the next Continue; <see cref="GetResultRaw"/> after EvalComplete is
    /// the new object. Drives <c>new RenderTargetBitmap(size)</c>. Returns the runtime's HRESULT.</summary>
    public static int NewObject(nint pEval, nint pConstructor, ReadOnlySpan<nint> args)
    {
        var newObject = (delegate* unmanaged[Cdecl]<nint, nint, uint, nint*, int>)Slot(pEval, EvalNewObject);
        fixed (nint* p = args)
            return newObject(pEval, pConstructor, (uint)args.Length, p);
    }

    /// <summary>Set up creation of a managed STRING in the debuggee (<c>ICorDebugEval.NewString</c>, vtable slot
    /// 6). Runs on the next Continue; <see cref="GetResultRaw"/> after EvalComplete is the string value — e.g. the
    /// path argument to <c>RenderTargetBitmap.Save(path)</c>. The C# string pins as a null-terminated LPCWSTR (the
    /// CLR null-terminates string data for exactly this interop). Returns the runtime's HRESULT.</summary>
    public static int NewString(nint pEval, string value)
    {
        var newString = (delegate* unmanaged[Cdecl]<nint, char*, int>)Slot(pEval, EvalNewString);
        fixed (char* p = value)
            return newString(pEval, p);
    }

    /// <summary>Ask the runtime to abort an evaluation that has not returned (<c>ICorDebugEval::Abort</c>); returns its
    /// HRESULT. <c>S_OK</c> does not mean the evaluation ended: the runtime asks its thread to abort, waits 0.5 s, and
    /// counts that wait's timeout as success (<c>Debugger::FuncEvalAbort</c>, release/10.0). The evaluation ends when its
    /// <c>EvalComplete</c> or <c>EvalException</c> comes, which for a thread waiting in the runtime (a sleep, a lock) or
    /// spinning in a <c>finally</c> block it does not (probe 138).</summary>
    public static int Abort(nint pEval)
        => ((delegate* unmanaged[Cdecl]<nint, int>)Slot(pEval, EvalAbort))(pEval);

    /// <summary>Read the eval's result value (after EvalComplete) as an <see cref="ArgumentValue"/>.</summary>
    public static ArgumentValue GetResultValue(nint pEval)
    {
        var getResult = (delegate* unmanaged[Cdecl]<nint, nint*, int>)Slot(pEval, EvalGetResult);
        nint value;
        if (getResult(pEval, &value) < 0 || value == 0) return new ArgumentValue(0, null);
        try { return Variables.ReadValue(value); }
        finally { RuntimeNavigation.Release(value); }
    }

    /// <summary>Read the eval's result (after EvalComplete) as a RAW <c>ICorDebugValue</c> handle (owned; caller
    /// releases) — for CHAINING: the object a call returns becomes the <c>this</c> (or an argument) of the next.
    /// <see cref="GetResultValue"/> projects + releases for display; this keeps the handle live. 0 on no result
    /// (e.g. a <c>void</c> call).</summary>
    public static nint GetResultRaw(nint pEval)
    {
        var getResult = (delegate* unmanaged[Cdecl]<nint, nint*, int>)Slot(pEval, EvalGetResult);
        nint value;
        return getResult(pEval, &value) < 0 ? 0 : value;
    }
}
