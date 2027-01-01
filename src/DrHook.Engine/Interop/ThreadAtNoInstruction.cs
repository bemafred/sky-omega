// ThreadAtNoInstruction — a thread of the target that runs where there is no instruction, read from outside the target.
//
// On Windows arm64 .NET passes a thread over a breakpoint by running the one instruction under it from a side buffer, and leans on the
// processor's single step to take the thread back. When that step does not come, the thread runs on into the word after the instruction,
// which is none, and .NET answers every "illegal instruction" it raises there with "go on" (DebuggerPatchSkip::TriggerExceptionHook).
// The thread never comes to a place where the runtime can halt it, so ICorDebugController::Stop never returns and the program never
// ends (finding 180, read from a dump of GitHub's Windows arm64 runner; the place is finding 177's, dotnet/runtime issue 139968).
//
// Nothing of this can be asked of .NET: every request waits for the halt that does not come. What can be read is the operating
// system's: where each thread stands, the word there, the memory's kind, and under the thread's stack pointer the record Windows left
// of the last exception it handed to the thread. A thread is told of when all of these hold:
//   - its program counter is in memory of no module (MEM_PRIVATE),
//   - the word there is permanently undefined on arm64 (its upper half is zero),
//   - and the record of an illegal-instruction exception at that very address lies under its stack pointer.
// The third is what tells it from a thread that is only passing: it has raised the exception there, was let go on, and stands there
// again, with the word unchanged. No time is measured. One reading can miss the thread while its exception is handled (1 to 3 of 40
// readings in probe 184), so each thread is read up to three times.
//
// A thread is held for the length of one reading of its registers, and no code runs in the target.
//
// BCL + P/Invoke (kernel32) only. Windows arm64; elsewhere there is nothing to find, for .NET emulates the single step on Linux and
// macOS arm64 and asks whether the address is in its buffer on x64.

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SkyOmega.DrHook.Engine;

/// <summary>A thread of the target that runs where there is no instruction and has raised "illegal instruction" there already: it
/// cannot leave that place, and the target can neither halt nor end while it is there (finding 180). <paramref name="OsThreadId"/> is
/// the operating system's id of the thread, <paramref name="Address"/> where it stands.</summary>
public sealed record ThreadAtNoInstruction(int OsThreadId, ulong Address)
{
    /// <summary>What this is and where it is known from, for a reply.</summary>
    public string Says =>
        $"Its thread {OsThreadId} runs at 0x{Address:X}, where there is no instruction, and has raised \"illegal instruction\" there already: " +
        "it cannot leave that place, and the program can neither halt nor end while it is there. On Windows arm64 .NET's own pass over a " +
        "breakpoint can leave a thread so (finding 180; the place in .NET is dotnet/runtime issue 139968's).";

    private const int Readings = 3;
    private const int UnderTheStackPointer = 0x800; // the record lay 0x170 under it on GitHub's runner and 0xC0 in probe 184

    /// <summary>The first such thread of process <paramref name="processId"/>, or null when none was read: on another platform, when the
    /// process is gone, and when no thread stands so.</summary>
    public static unsafe ThreadAtNoInstruction? In(int processId)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.Arm64) return null;
        try
        {
            using Process target = Process.GetProcessById(processId);
            int[] threads = [.. target.Threads.Cast<ProcessThread>().Select(t => t.Id)];
            nint process = target.Handle;
            byte* context = (byte*)NativeMemory.AlignedAlloc(ContextSize, 16);
            byte* under = (byte*)NativeMemory.Alloc(UnderTheStackPointer);
            try
            {
                for (int reading = 0; reading < Readings; reading++)
                    foreach (int id in threads)
                    {
                        nint thread = OpenThread(ThreadSuspendResume | ThreadGetContext | ThreadQueryLimitedInformation, 0, (uint)id);
                        if (thread == 0) continue; // it has ended
                        try
                        {
                            // An id is given to a new thread once its thread has ended: the one opened has to be the target's.
                            if (GetProcessIdOfThread(thread) != (uint)processId) continue;
                            NativeMemory.Clear(context, ContextSize);
                            *(uint*)context = ContextArm64 | ContextControl;
                            if (SuspendThread(thread) == uint.MaxValue) continue;
                            int read;
                            try { read = GetThreadContext(thread, context); }
                            finally { ResumeThread(thread); }
                            if (read == 0) continue;
                            ulong sp = *(ulong*)(context + ContextSp), pc = *(ulong*)(context + ContextPc);

                            uint word;
                            if (ReadProcessMemory(process, (nint)pc, &word, 4, out nuint got) == 0 || got != 4) continue;
                            if ((word & 0xFFFF0000) != 0) continue; // an instruction, or at least not the one that is never one
                            MemoryBasicInformation region;
                            if (VirtualQueryEx(process, (nint)pc, &region, (nuint)sizeof(MemoryBasicInformation)) == 0 || region.Type != MemPrivate) continue;
                            if (sp < UnderTheStackPointer) continue;
                            if (ReadProcessMemory(process, (nint)(sp - UnderTheStackPointer), under, UnderTheStackPointer, out got) == 0 || got != UnderTheStackPointer) continue;
                            // EXCEPTION_RECORD: ExceptionCode at 0, ExceptionAddress at 16.
                            for (int at = UnderTheStackPointer - 24; at >= 0; at -= 8)
                                if (*(uint*)(under + at) == IllegalInstruction && *(ulong*)(under + at + 16) == pc)
                                    return new ThreadAtNoInstruction(id, pc);
                        }
                        finally { CloseHandle(thread); }
                    }
                return null;
            }
            finally
            {
                NativeMemory.AlignedFree(context);
                NativeMemory.Free(under);
            }
        }
        // The process is gone, or has ended meanwhile: there is no thread to find.
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    private const uint ThreadSuspendResume = 0x0002, ThreadGetContext = 0x0008, ThreadQueryLimitedInformation = 0x0800;
    private const uint ContextArm64 = 0x00400000, ContextControl = 0x1;
    private const int ContextSize = 0x390, ContextSp = 0x100, ContextPc = 0x108; // CONTEXT on arm64 (winnt.h)
    private const uint MemPrivate = 0x20000;
    private const uint IllegalInstruction = 0xC000001D; // STATUS_ILLEGAL_INSTRUCTION

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryBasicInformation
    {
        public nint BaseAddress, AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public nuint RegionSize;
        public uint State, Protect, Type;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint OpenThread(uint access, int inherit, uint threadId);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint GetProcessIdOfThread(nint thread);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint SuspendThread(nint thread);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint ResumeThread(nint thread);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern unsafe int GetThreadContext(nint thread, void* context);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern unsafe int ReadProcessMemory(nint process, nint address, void* buffer, nuint size, out nuint read);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern unsafe nuint VirtualQueryEx(nint process, nint address, MemoryBasicInformation* information, nuint length);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern int CloseHandle(nint handle);
}
