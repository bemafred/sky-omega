// Stepping via ICorDebugStepper. Raw V-table (slots from cordebug.idl order), validated by
// probe 13. Called on the pump worker thread at a stop (process synchronized): create a stepper
// on the stopped thread, arm the step, then the worker Continues. Completion arrives as a StepComplete callback — which the
// pump classifies as StopReason.Step — so stepping composes with the stopping model with no new
// callback wiring, exactly like breakpoints.
//
// A step over or into runs to the next statement with a line: StepRange over the current statement's
// IL range and the method's hidden code, which the session reads from the PDB (DebugSession.StepRangesOf).
// Such a step is a Just
// My Code step (ICorDebugStepper2::SetJMC): it stops only in modules the session marked as the
// user's code, those with a PDB (MarkUserCode, at each module's load), so a step into a call to the
// framework passes over it, and on into any user code it calls. A frame with no PDB has no
// statements, and steps one IL instruction (Step). StepOut runs to the caller. Until
// 2026-12-15 every step over or into was one IL instruction: the switch from netcoredbg, which
// stepped by line, to this engine (1.8.1, 2026-05-23) left line stepping as "a later refinement".
//
// A step in an optimized module is not a Just My Code step: the runtime refuses to mark such a module
// (CORDBG_E_CANT_SET_TO_JMC), and a JMC step stops in no module that is not marked, so it ran free (finding 136).
//
// The session keeps the stepper until its next step, to cancel a step that has not completed (Cancel): ICorDebug refuses
// to detach while one is outstanding (finding 137).

using System.Runtime.InteropServices;

namespace SkyOmega.DrHook.Engine.Interop;

/// <summary>An IL range of a method, <c>[Start, End)</c>: <c>COR_DEBUG_STEP_RANGE</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct IlRange(uint Start, uint End);

internal static unsafe class Stepping
{
    private const int ThreadCreateStepper = 12; // ICorDebugThread (IUnknown 0-2, own 3-)
    private const int StepperDeactivate = 4;
    private const int StepperSetUnmappedStopMask = 6; // ICorDebugStepper (IsActive3, Deactivate4, SetInterceptMask5, SetUnmappedStopMask6)
    private const int StepperStep = 7;          // (Step7)
    private const int StepperStepRange = 8;     // (StepRange8, StepOut9, SetRangeIL10)
    private const int StepperStepOut = 9;
    private const int StepperSetRangeIL = 10;
    private const int Stepper2SetJMC = 3;       // ICorDebugStepper2 (IUnknown 0-2, SetJMC3)
    private const int Module2SetJMCStatus = 3;  // ICorDebugModule2 (IUnknown 0-2, SetJMCStatus3)

    // IIDs and slots from cordebug.idl, release/10.0.
    private static readonly Guid IID_ICorDebugStepper2 = new("C5B6E9C3-E7D1-4A8E-873B-7F047F0706F7");
    private static readonly Guid IID_ICorDebugModule2 = new("7FCC5FB5-49C0-41DE-9938-3B88B5B9ADD7");

    private static nint Slot(nint pUnk, int index) => ((nint*)*(nint*)pUnk)[index];

    /// <summary>The runtime's answer for a module it will not mark as the user's code: "Cannot use JMC on this code (likely
    /// wrong JIT settings)". An optimized module gets it.</summary>
    public const int CORDBG_E_CANT_SET_TO_JMC = unchecked((int)0x80131323);

    /// <summary>Arm a step on <paramref name="pThread"/> per <paramref name="kind"/>. A step over or into with
    /// <paramref name="statement"/> ranges runs until the thread leaves them, and stops only in the user's code when the
    /// statement is in it (<paramref name="inUserCode"/>); without ranges it is one IL instruction. The caller Continues
    /// afterward. Returns the HRESULT of the call that arms the step: a failure leaves no step armed, and the Continue then
    /// runs the target freely. <paramref name="stepper"/> is the caller's, to give to <see cref="Cancel"/>; 0 when none was
    /// created.</summary>
    public static int Arm(nint pThread, ResumeKind kind, IlRange[]? statement, bool inUserCode, out nint stepper)
    {
        stepper = CreateStepper(pThread, out int created);
        if (stepper == 0) return created;
        int stepIn = kind == ResumeKind.StepInto ? 1 : 0;
        return kind switch
        {
            ResumeKind.StepOut => StepOut(stepper),
            _ when statement is { Length: > 0 } ranges => inUserCode ? StepRangeOfUserCode(stepper, stepIn, ranges) : StepRange(stepper, stepIn, ranges),
            _ => Step(stepper, stepIn),
        };
    }

    /// <summary>Cancel the step of <paramref name="stepper"/> if it has not completed (<c>ICorDebugStepper::Deactivate</c>,
    /// which does nothing to one that has), and release it. Returns the HRESULT.</summary>
    public static int Cancel(nint stepper)
    {
        int hr = Deactivate(stepper);
        RuntimeNavigation.Release(stepper);
        return hr;
    }

    /// <summary><c>ICorDebugStepper::Deactivate</c>: the step does not complete. The reference stays the caller's.</summary>
    public static int Deactivate(nint stepper) =>
        ((delegate* unmanaged[Cdecl]<nint, int>)Slot(stepper, StepperDeactivate))(stepper);

    private static nint CreateStepper(nint pThread, out int hr)
    {
        // ICorDebugThread.CreateStepper(ICorDebugStepper** ppStepper)
        var create = (delegate* unmanaged[Cdecl]<nint, nint*, int>)Slot(pThread, ThreadCreateStepper);
        nint stepper;
        hr = create(pThread, &stepper);
        return hr < 0 ? 0 : stepper;
    }

    private static int Step(nint pStepper, int stepIn)
        => ((delegate* unmanaged[Cdecl]<nint, int, int>)Slot(pStepper, StepperStep))(pStepper, stepIn);

    /// <summary>Just My Code: mark <paramref name="pModule"/> as the user's code, every method in it
    /// (<c>ICorDebugModule2::SetJMCStatus(TRUE, 0, NULL)</c>), so a JMC step stops in it. Returns the HRESULT. Called
    /// at the module's LoadModule callback, with the process synchronized.</summary>
    public static int MarkUserCode(nint pModule)
    {
        var qi = (delegate* unmanaged[Cdecl]<nint, Guid*, nint*, int>)Slot(pModule, 0);
        Guid iid = IID_ICorDebugModule2;
        nint module2;
        int hr = qi(pModule, &iid, &module2);
        if (hr < 0 || module2 == 0) return hr < 0 ? hr : unchecked((int)0x80004002); // E_NOINTERFACE
        try
        {
            return ((delegate* unmanaged[Cdecl]<nint, int, uint, uint*, int>)Slot(module2, Module2SetJMCStatus))(module2, 1, 0, null);
        }
        finally { RuntimeNavigation.Release(module2); }
    }

    /// <summary>A step over the statement's range that stops only in the user's code. A failed SetJMC still steps
    /// the range, as a step that may stop in code with no PDB; its HRESULT is returned when the step itself armed.</summary>
    private static int StepRangeOfUserCode(nint pStepper, int stepIn, IlRange[] ranges)
    {
        int jmc = SetJmc(pStepper);
        int hr = StepRange(pStepper, stepIn, ranges);
        return hr < 0 ? hr : jmc;
    }

    /// <summary>A JMC stepper stops in no unmapped code: a new stepper's mask is <c>STOP_OTHER_UNMAPPED</c>, and
    /// <c>CordbStepper::SetJMC</c> refuses with <c>E_INVALIDARG</c> while any stop bit is set ("Can't have JMC and
    /// stopping with anything else", debug/di/breakpoint.cpp, release/10.0). So the mask is cleared first.</summary>
    private static int SetJmc(nint pStepper)
    {
        int cleared = ((delegate* unmanaged[Cdecl]<nint, int, int>)Slot(pStepper, StepperSetUnmappedStopMask))(pStepper, 0); // STOP_NONE
        if (cleared < 0) return cleared;
        var qi = (delegate* unmanaged[Cdecl]<nint, Guid*, nint*, int>)Slot(pStepper, 0);
        Guid iid = IID_ICorDebugStepper2;
        nint stepper2;
        int hr = qi(pStepper, &iid, &stepper2);
        if (hr < 0 || stepper2 == 0) return hr < 0 ? hr : unchecked((int)0x80004002); // E_NOINTERFACE
        try
        {
            return ((delegate* unmanaged[Cdecl]<nint, int, int>)Slot(stepper2, Stepper2SetJMC))(stepper2, 1);
        }
        finally { RuntimeNavigation.Release(stepper2); }
    }

    private static int StepRange(nint pStepper, int stepIn, IlRange[] ranges)
    {
        // SetRangeIL(TRUE): the ranges are in IL offsets, as the PDB's sequence points are (the default, said aloud).
        int hr = ((delegate* unmanaged[Cdecl]<nint, int, int>)Slot(pStepper, StepperSetRangeIL))(pStepper, 1);
        if (hr < 0) return hr;
        // StepRange(BOOL bStepIn, COR_DEBUG_STEP_RANGE ranges[], ULONG32 cRangeCount)
        fixed (IlRange* first = ranges)
            return ((delegate* unmanaged[Cdecl]<nint, int, IlRange*, uint, int>)Slot(pStepper, StepperStepRange))(pStepper, stepIn, first, (uint)ranges.Length);
    }

    private static int StepOut(nint pStepper)
        => ((delegate* unmanaged[Cdecl]<nint, int>)Slot(pStepper, StepperStepOut))(pStepper);
}
