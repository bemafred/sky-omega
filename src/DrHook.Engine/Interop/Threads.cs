// The threads of a stopped process: all of them, who each is, and what each waits for (ADR-018, finding 148).
//
// The debugger's own answer to "what does this thread wait for" (ICorDebugThread4.GetBlockingObjects) covers monitors on .NET 10. On .NET 11 it gives an
// empty list and S_OK, because the runtime no longer has an implementation, so an empty list is taken for no answer. What serves there, and for a
// System.Threading.Lock on both, is the lock in the waiting frame's hand: Lock.TryEnterSlow's `this`, whose _owningThreadId is its holder's managed id.
// .NET 11's monitors wait in that method too. (.NET 10 keeps the operating system's id there, in an unsigned field.)
//
// Raw V-table, slots from cordebug.idl order, as in Frames and Variables. PRECONDITION: process synchronized.

namespace SkyOmega.DrHook.Engine.Interop;

/// <summary>What a thread waits for, as read from it: the awaited object's address (0 when not read), whether it is a monitor's
/// object, and its holder by the operating system's id or by its managed id (0 when not read).</summary>
internal readonly record struct Awaited(bool Monitor, bool ForAPulse, ulong Address, int HolderId, int HolderManagedId);

internal static unsafe class Threads
{
    private const int ControllerEnumerateThreads = 7; // ICorDebugController
    private const int EnumNext = 7;                   // ICorDebug*Enum
    private const int ThreadGetObject = 18;           // ICorDebugThread (… CreateEval17, GetObject18)
    private const int Thread4GetBlockingObjects = 4;  // ICorDebugThread4 (HasUnhandledException3)
    private const int HeapValue3GetOwner = 3;         // ICorDebugHeapValue3.GetThreadOwningMonitorLock
    private const int ValueGetAddress = 5;            // ICorDebugValue
    private const int ReferenceIsNull = 7;            // ICorDebugReferenceValue
    private const int ReferenceDereference = 10;

    private static readonly Guid IID_ICorDebugThread4 = new("1A1F204B-1C66-4637-823F-3EE6C744A69C");
    private static readonly Guid IID_ICorDebugHeapValue3 = new("A69ACAD8-2374-46E9-9FF8-B1F14120D296");
    private static readonly Guid IID_ICorDebugReferenceValue = new("CC7BCAF9-8A68-11D2-983C-0000F808342D");

    /// <summary>The method a thread waits in for a <c>System.Threading.Lock</c>, and on .NET 11 for a monitor.</summary>
    private const string WaitsForALock = "System.Threading.Lock.TryEnterSlow";

    // CorDebugBlockingObject; the reason is BLOCKING_MONITOR_CRITICAL_SECTION 1 or BLOCKING_MONITOR_EVENT 2 (Monitor.Wait).
    private struct BlockingObject { public nint Value; public uint Timeout; public int Reason; }

    private static nint Slot(nint pUnk, int index) => ((nint*)*(nint*)pUnk)[index];

    private static nint OutPtr(nint pUnk, int slot)
    {
        nint result;
        return ((delegate* unmanaged[Cdecl]<nint, nint*, int>)Slot(pUnk, slot))(pUnk, &result) < 0 ? 0 : result;
    }

    private static nint QueryInterface(nint pUnk, Guid iid)
    {
        nint result;
        return ((delegate* unmanaged[Cdecl]<nint, Guid*, nint*, int>)Slot(pUnk, 0))(pUnk, &iid, &result) < 0 ? 0 : result;
    }

    /// <summary>The process's managed threads, at most <paramref name="max"/>, each OWNED by the caller.</summary>
    public static List<nint> All(nint pProcess, int max)
    {
        var threads = new List<nint>();
        nint all = pProcess == 0 ? 0 : OutPtr(pProcess, ControllerEnumerateThreads);
        if (all == 0) return threads;
        try
        {
            while (threads.Count < max)
            {
                nint thread;
                uint got;
                if (((delegate* unmanaged[Cdecl]<nint, uint, nint*, uint*, int>)Slot(all, EnumNext))(all, 1, &thread, &got) != 0 || got == 0) break;
                threads.Add(thread);
            }
        }
        finally { RuntimeNavigation.Release(all); }
        return threads;
    }

    /// <summary>The name the program gave the thread, null for none, and its managed id, 0 when its Thread object cannot be read.</summary>
    public static (string? Name, int ManagedId) Identity(nint pThread)
    {
        nint thread = OutPtr(pThread, ThreadGetObject);
        if (thread == 0) return (null, 0);
        try
        {
            string? name = Field(thread, "_name")?.StringValue;
            return (string.IsNullOrEmpty(name) ? null : name, Field(thread, "_managedThreadId")?.RawValue is int managedId ? managedId : 0);
        }
        finally { RuntimeNavigation.Release(thread); }
    }

    private static ArgumentValue? Field(nint pObject, string name)
    {
        nint field = FieldEnumerator.GetFieldValueByName(pObject, name);
        if (field == 0) return null;
        try { return Variables.ReadValue(field); }
        finally { RuntimeNavigation.Release(field); }
    }

    /// <summary>What the thread waits for, or null when it was not found to wait for a lock. <paramref name="frames"/> are the thread's,
    /// as <see cref="Frames.WalkManagedFrames"/> gives them.</summary>
    public static Awaited? LockAwaitedBy(nint pThread, IReadOnlyList<FrameInfo> frames)
    {
        if (BlockingMonitor(pThread) is { } told) return told;
        for (int i = 0; i < frames.Count; i++)
        {
            if (frames[i].Method != WaitsForALock) continue;
            // The caller says for whom: Monitor.Enter's frames lie between the wait and the program's own code.
            bool monitor = false;
            for (int j = i + 1; j < frames.Count && frames[j].Method.StartsWith("System.Threading.", StringComparison.Ordinal); j++)
                monitor |= frames[j].Method.StartsWith("System.Threading.Monitor.", StringComparison.Ordinal);
            nint theLock = Variables.GetActiveFrameArgumentValue(pThread, 0, i);
            if (theLock == 0) return new Awaited(monitor, false, 0, 0, 0);
            try
            {
                // A signed field holds a managed id (.NET 11), an unsigned one the operating system's (.NET 10, 64 bits wide on macOS).
                (int os, int managed) = Field(theLock, "_owningThreadId")?.RawValue switch { int id => (0, id), uint id => ((int)id, 0), ulong id => ((int)id, 0), _ => (0, 0) };
                return new Awaited(monitor, false, monitor ? 0 : AddressAndOwner(theLock).Address, os, managed); // a monitor's Lock is the runtime's own object
            }
            finally { RuntimeNavigation.Release(theLock); }
        }
        return null;
    }

    private static Awaited? BlockingMonitor(nint pThread)
    {
        nint thread4 = QueryInterface(pThread, IID_ICorDebugThread4);
        if (thread4 == 0) return null;
        nint blocking = OutPtr(thread4, Thread4GetBlockingObjects);
        RuntimeNavigation.Release(thread4);
        if (blocking == 0) return null;
        try
        {
            BlockingObject item;
            uint got;
            if (((delegate* unmanaged[Cdecl]<nint, uint, BlockingObject*, uint*, int>)Slot(blocking, EnumNext))(blocking, 1, &item, &got) != 0 || got == 0 || item.Value == 0) return null;
            (ulong address, int owner) = AddressAndOwner(item.Value);
            RuntimeNavigation.Release(item.Value);
            return new Awaited(true, item.Reason == 2, address, owner, 0);
        }
        finally { RuntimeNavigation.Release(blocking); }
    }

    /// <summary>The address of the object a value is or refers to, 0 when it is none or null, and the operating system's id of the
    /// thread that holds its monitor, 0 for none.</summary>
    public static (ulong Address, int Owner) AddressAndOwner(nint pValue)
    {
        if (pValue == 0) return (0, 0);
        nint target = 0;
        nint reference = QueryInterface(pValue, IID_ICorDebugReferenceValue);
        if (reference != 0)
        {
            int isNull = 1;
            ((delegate* unmanaged[Cdecl]<nint, int*, int>)Slot(reference, ReferenceIsNull))(reference, &isNull);
            if (isNull == 0) target = OutPtr(reference, ReferenceDereference);
            RuntimeNavigation.Release(reference);
            if (target == 0) return (0, 0);
        }
        nint heap = QueryInterface(target != 0 ? target : pValue, IID_ICorDebugHeapValue3);
        try
        {
            if (heap == 0) return (0, 0); // not an object on the heap
            ulong address = 0;
            ((delegate* unmanaged[Cdecl]<nint, ulong*, int>)Slot(target != 0 ? target : pValue, ValueGetAddress))(target != 0 ? target : pValue, &address);
            nint owner = 0;
            uint times;
            if (((delegate* unmanaged[Cdecl]<nint, nint*, uint*, int>)Slot(heap, HeapValue3GetOwner))(heap, &owner, &times) < 0 || owner == 0) return (address, 0);
            int id = RuntimeNavigation.ThreadId(owner);
            RuntimeNavigation.Release(owner);
            return (address, id);
        }
        finally
        {
            if (heap != 0) RuntimeNavigation.Release(heap);
            if (target != 0) RuntimeNavigation.Release(target);
        }
    }
}
