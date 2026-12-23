namespace SkyOmega.DrHook.Engine;

/// <summary>The threads of a stopped target (ADR-018): those with managed code on their stack, how many have none, and those that wait for each other.</summary>
/// <param name="Threads">The stop's own thread first, if it has one; then those that wait for a lock; then the rest.</param>
/// <param name="WithoutManagedCode">Threads the runtime knows that have no managed frame, such as its finalizer at rest.</param>
/// <param name="Omitted">Threads beyond <see cref="DebugSession.MaxThreadsShown"/>, which were not read.</param>
/// <param name="Deadlocks">Each circle of threads that wait for a lock the next one holds, by the operating system's ids.</param>
public sealed record ThreadsAtStop(IReadOnlyList<StoppedThread> Threads, int WithoutManagedCode, int Omitted, IReadOnlyList<IReadOnlyList<int>> Deadlocks);

/// <summary>One thread of a stopped target.</summary>
/// <param name="Id">The operating system's id, as <see cref="DebugSession.StoppedThreadId"/> and the snapshot give it.</param>
/// <param name="ManagedId"><c>Thread.ManagedThreadId</c>; 0 when it could not be read.</param>
/// <param name="Name">The name the program gave it, null for none.</param>
/// <param name="Frames">Its stack, newest first. An index in this list is the frame <see cref="DebugSession.GetLocals"/> takes.</param>
/// <param name="Awaits">The lock it waits for, null when it was not found to wait for one.</param>
public sealed record StoppedThread(int Id, int ManagedId, string? Name, IReadOnlyList<FrameLocation> Frames, LockAwaited? Awaits);

/// <summary>The lock a thread waits for.</summary>
/// <param name="Kind">"monitor" (<c>lock</c> on an object), "Lock" (<c>System.Threading.Lock</c>), or "pulse" (<c>Monitor.Wait</c>).</param>
/// <param name="HeldBy">The operating system's id of the thread that holds it; null when that could not be read, and for a pulse.</param>
/// <param name="Frame">The index of the program's own frame that waits, whose variables <paramref name="Variables"/> names; -1 for none.</param>
/// <param name="Variables">The variables of that frame that hold the awaited object. More than one object can be meant when
/// <paramref name="Certain"/> is false.</param>
/// <param name="Type">The type of that object, null when it was not found.</param>
/// <param name="Certain">True when <paramref name="Variables"/> all hold the awaited object. False when they hold objects of which any can be it: the runtime told
/// its holder and not which object it is.</param>
public sealed record LockAwaited(string Kind, int? HeldBy, int Frame, IReadOnlyList<string> Variables, string? Type, bool Certain);
