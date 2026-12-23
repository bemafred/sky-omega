#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false
#:property AllowUnsafeBlocks=true

// Probe 148 — at a stop, can a debugger still find which lock each thread waits for, and which thread holds it?
//
// Why: on 2026-12-23 DrHook could not diagnose a deadlock. drhook_snapshot showed two threads in Monitor.Enter, and nothing told which lock or whose. ICorDebug
// has two answers: ICorDebugThread4::GetBlockingObjects (what a thread waits for) and ICorDebugHeapValue3::GetThreadOwningMonitorLock (who holds an
// object's lock). In the runtime's source at v11.0.1 the first has no implementation in the DAC any more; it has one at v10.0.16.
//
// What: the flawed target in its `transfers` mode, a deadlock of two threads, launched, let run for 1.5 s and paused. For every thread:
//   asked    GetBlockingObjects: its HRESULT, and for each object the reason and its owner
//   in hand  each frame's arguments and locals that are objects and can be read, and for each GetThreadOwningMonitorLock
// Then the same with the accounts locked by System.Threading.Lock, which is no monitor.
//
// Hypothesis: on .NET 10 both ways give the lock and its owner. On .NET 11 the first gives nothing, and the second finds the awaited account among what
// the thread has in hand, held by the other. For Lock neither does, on either.
//
// Arguments: <tests directory with the built targets>. DOTNET_ROLL_FORWARD=LatestMajor moves the target to .NET 11, Minor keeps it on .NET 10.

using System.Reflection;
using System.Runtime.InteropServices;
using SkyOmega.DrHook.Engine;

string tests = Path.GetFullPath(args[0]);
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
string dll = Path.Combine(tests, "DrHook.Engine.IntegrationTargets.Flawed", "bin", "Debug", "net10.0", "DrHookFlawedTarget.dll");
Console.WriteLine($"{RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, this process and the target on .NET {Environment.Version}");
foreach (string[] mode in new[] { new[] { "transfers" }, ["transfers", "lock-type"] })
{
    DebugSession session = DebugSession.Launch(dotnetHost, [dll, .. mode], workingDirectory: null, new BoundedAnomalySink(64), entryModule: "DrHookFlawedTarget");
    if (session.WaitForStop(TimeSpan.FromSeconds(30)) is null) throw new InvalidOperationException("no first stop");
    session.Resume();
    Thread.Sleep(1500);
    session.Pause();
    Console.WriteLine($"== {string.Join(' ', mode)}: {session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason}");
    Raw.Report((nint)typeof(DebugSession).GetField("_pProcess", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session)!);
    session.Dispose();
}

static unsafe class Raw
{
    [StructLayout(LayoutKind.Sequential)] private struct Blocking { public nint Value; public uint Timeout; public int Reason; }

    private static readonly MethodInfo Walk = typeof(DebugSession).Assembly.GetType("SkyOmega.DrHook.Engine.Interop.Frames")!.GetMethod("WalkManagedFrames")!;
    private static readonly Guid Thread4 = new("1A1F204B-1C66-4637-823F-3EE6C744A69C"), HeapValue3 = new("A69ACAD8-2374-46e9-9FF8-B1F14120D296"),
        ILFrame = new("03E26311-4F76-11D3-88C6-006097945418"), ReferenceValue = new("CC7BCAF9-8A68-11d2-983C-0000F808342D");

    private static nint Slot(nint p, int i) => ((nint*)*(nint*)p)[i];
    private static int Out(nint p, int slot, out nint o) { nint v = 0; int hr = ((delegate* unmanaged[Cdecl]<nint, nint*, int>)Slot(p, slot))(p, &v); o = hr < 0 ? 0 : v; return hr; }
    private static nint Query(nint p, Guid iid) { nint v = 0; return ((delegate* unmanaged[Cdecl]<nint, Guid*, nint*, int>)Slot(p, 0))(p, &iid, &v) < 0 ? 0 : v; }
    private static uint Id(nint thread) { uint id = 0; ((delegate* unmanaged[Cdecl]<nint, uint*, int>)Slot(thread, 4))(thread, &id); return id; }

    // The object a value refers to: its address, and the thread that holds its lock.
    private static string? Owner(nint value)
    {
        nint heap = value;
        if (Query(value, ReferenceValue) is not 0 and nint reference)
        {
            int isNull = 0;
            ((delegate* unmanaged[Cdecl]<nint, int*, int>)Slot(reference, 7))(reference, &isNull);
            if (isNull != 0) return null;
            int hr = Out(reference, 10, out heap); // Dereference
            if (heap == 0) return $"not readable (0x{hr:X8})";
        }
        nint withLock = Query(heap, HeapValue3);
        if (withLock == 0) return null;
        ulong address = 0;
        ((delegate* unmanaged[Cdecl]<nint, ulong*, int>)Slot(heap, 5))(heap, &address);
        nint owner = 0; uint count = 0;
        int asked = ((delegate* unmanaged[Cdecl]<nint, nint*, uint*, int>)Slot(withLock, 3))(withLock, &owner, &count);
        return $"object 0x{address:X}, " + (asked < 0 ? $"owner not told (0x{asked:X8})" : owner == 0 ? $"held by none (0x{asked:X})" : $"HELD BY {Id(owner)}, {count} time(s)");
    }

    public static void Report(nint process)
    {
        Out(process, 7, out nint threads); // ICorDebugController::EnumerateThreads
        while (true)
        {
            nint thread = 0; uint got = 0;
            if (((delegate* unmanaged[Cdecl]<nint, uint, nint*, uint*, int>)Slot(threads, 7))(threads, 1, &thread, &got) != 0 || got == 0) break;
            var names = new List<string>();
            foreach (object frame in (System.Collections.IEnumerable)Walk.Invoke(null, [thread])!) names.Add((string)frame.GetType().GetProperty("Method")!.GetValue(frame)!);
            Console.WriteLine($"thread {Id(thread)}: {string.Join(" < ", names)}");

            nint thread4 = Query(thread, Thread4), blocking = 0;
            int hr = thread4 == 0 ? unchecked((int)0x80004002) : Out(thread4, 4, out blocking);
            if (blocking == 0) Console.WriteLine($"  asked: 0x{hr:X8}");
            else
            {
                int n = 0;
                while (true)
                {
                    Blocking item; uint one = 0;
                    if (((delegate* unmanaged[Cdecl]<nint, uint, Blocking*, uint*, int>)Slot(blocking, 7))(blocking, 1, &item, &one) != 0 || one == 0) break;
                    n++;
                    Console.WriteLine($"  asked: waits for {(item.Reason == 1 ? "the lock of" : item.Reason == 2 ? "a pulse of" : $"reason {item.Reason} of")} {Owner(item.Value)}");
                }
                if (n == 0) Console.WriteLine($"  asked: nothing (0x{hr:X8})");
            }

            Out(thread, 14, out nint chain); // GetActiveChain
            for (int depth = 0; chain != 0;)
            {
                Out(chain, 12, out nint frame); // GetActiveFrame
                for (; frame != 0; depth++)
                {
                    nint il = Query(frame, ILFrame);
                    if (il != 0)
                        foreach ((string kind, int slot) in new[] { ("argument", 16), ("local", 14) })
                            for (uint i = 0; i < 12; i++)
                            {
                                nint value = 0;
                                int read = ((delegate* unmanaged[Cdecl]<nint, uint, nint*, int>)Slot(il, slot))(il, i, &value);
                                if (read == unchecked((int)0x80131304)) continue; // not available in this code, as in most optimized code
                                if (read < 0) break;
                                if (Owner(value) is { } told) Console.WriteLine($"  in hand: {names[depth]} {kind} {i}: {told}");
                            }
                    Out(frame, 8, out frame); // GetCaller
                }
                Out(chain, 6, out chain); // GetCaller
            }
        }
    }
}
