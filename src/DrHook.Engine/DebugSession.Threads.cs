using SkyOmega.DrHook.Engine.Interop;

namespace SkyOmega.DrHook.Engine;

// The threads of a stopped target, and choosing one (ADR-018, finding 148).
public sealed partial class DebugSession
{
    /// <summary>The most threads <see cref="GetThreads"/> reads; the rest are counted.</summary>
    public const int MaxThreadsShown = 256;

    private const int MaxThreadsCounted = 8192;
    private const int MaxFieldsSearched = 64;

    /// <summary>A thread to read, by default the stop's own: that one is the pump's, another is owned here until disposed.</summary>
    private readonly record struct ChosenThread(nint Pointer, bool Owned) : IDisposable
    {
        public void Dispose() { if (Owned) RuntimeNavigation.Release(Pointer); }
    }

    private ChosenThread Choose(int? threadId)
    {
        if (threadId is not { } id || id == RuntimeNavigation.ThreadId(ThreadAtStop)) return new ChosenThread(ThreadAtStop, false);
        nint found = 0;
        foreach (nint thread in Threads.All(_pProcess, MaxThreadsCounted))
        {
            if (found == 0 && RuntimeNavigation.ThreadId(thread) == id) found = thread;
            else RuntimeNavigation.Release(thread);
        }
        return found != 0 ? new ChosenThread(found, true)
            : throw new ArgumentException($"There is no managed thread {id.ToString(System.Globalization.CultureInfo.InvariantCulture)} at this stop.");
    }

    /// <summary>Every thread of the target at this stop, a Pause stop too: who it is, its stack, and the lock it waits for with the thread that
    /// holds it. Valid only while the debuggee is stopped.</summary>
    public ThreadsAtStop GetThreads()
    {
        RefuseUnlessStopped(nameof(GetThreads));
        int own = RuntimeNavigation.ThreadId(ThreadAtStop);
        List<nint> all = Threads.All(_pProcess, MaxThreadsCounted);
        try
        {
            var read = new List<(nint Thread, StoppedThread Told, List<FrameInfo> Frames, Awaited? Awaits)>();
            int withoutManagedCode = 0;
            foreach (nint thread in all.Take(MaxThreadsShown))
            {
                List<FrameInfo> frames = Frames.WalkManagedFrames(thread);
                if (frames.All(f => f.Token == 0)) { withoutManagedCode++; continue; }
                (string? name, int managedId) = Threads.Identity(thread);
                read.Add((thread, new StoppedThread(RuntimeNavigation.ThreadId(thread), managedId, name, FrameLocationsOf(thread), null), frames, Threads.LockAwaitedBy(thread, frames)));
            }

            var threads = new List<StoppedThread>();
            foreach ((nint thread, StoppedThread told, List<FrameInfo> frames, Awaited? awaits) in read)
            {
                if (awaits is not { } lockAwaited) { threads.Add(told); continue; }
                int holder = lockAwaited.HolderId != 0 ? lockAwaited.HolderId
                    : lockAwaited.HolderManagedId != 0 ? read.FirstOrDefault(r => r.Told.ManagedId == lockAwaited.HolderManagedId).Told?.Id ?? 0 : 0;
                threads.Add(told with { Awaits = Describe(thread, told, frames, lockAwaited, holder) });
            }
            return new ThreadsAtStop(
                threads.OrderBy(t => t.Id == own ? 0 : t.Awaits is not null ? 1 : t.Frames.Any(f => f.File is not null) ? 2 : 3).ToArray(),
                withoutManagedCode, Math.Max(0, all.Count - MaxThreadsShown), Circles(threads));
        }
        finally { foreach (nint thread in all) RuntimeNavigation.Release(thread); }
    }

    // The awaited object by the program's own names for it: a variable of the frame that waits, or a field of one.
    private LockAwaited Describe(nint thread, StoppedThread told, List<FrameInfo> frames, Awaited awaited, int holder)
    {
        string kind = awaited.ForAPulse ? "pulse" : awaited.Monitor ? "monitor" : "Lock";
        int? heldBy = holder != 0 && !awaited.ForAPulse ? holder : null;
        int frame = told.Frames.ToList().FindIndex(f => f.File is not null);
        if (frame < 0) return new LockAwaited(kind, heldBy, -1, [], null, false);

        // By its address when that was read. Without it (.NET 11's monitors) any object that the holder has locked can be the one.
        bool certain = awaited.Address != 0;
        var variables = new List<string>();
        string? type = null;
        List<(string Name, nint Value)> inHand = VariablesOf(thread, frames[frame], frame);
        try
        {
            foreach ((string name, nint value) in inHand) Match(name, value);
            if (variables.Count == 0)
                foreach ((string name, nint value) in inHand)
                    foreach (FieldValue field in (Variables.GetChildren(value, Variables.ReadValue(value).ElementType, 1) ?? []).Take(MaxFieldsSearched))
                    {
                        nint fieldValue = field.HasChildren ? FieldEnumerator.GetFieldValueByName(value, field.Name) : 0;
                        if (fieldValue == 0) continue;
                        // An auto-property's field by the property's name: the program has no other for it.
                        string own = field.Name.StartsWith('<') && field.Name.IndexOf(">k__BackingField", StringComparison.Ordinal) is var end and > 1 ? field.Name[1..end] : field.Name;
                        try { Match($"{name}.{own}", fieldValue); }
                        finally { RuntimeNavigation.Release(fieldValue); }
                    }
        }
        finally { foreach ((_, nint value) in inHand) RuntimeNavigation.Release(value); }
        return new LockAwaited(kind, heldBy, frame, variables, type, certain && variables.Count > 0);

        void Match(string name, nint value)
        {
            (ulong address, int owner) = Threads.AddressAndOwner(value);
            if (address == 0 || (certain ? address != awaited.Address : holder == 0 || owner != holder)) return;
            variables.Add(name);
            type ??= Variables.ReadValue(value).TypeName;
        }
    }

    // The arguments and the named locals of a frame that can be read, each OWNED by the caller.
    private List<(string Name, nint Value)> VariablesOf(nint thread, FrameInfo of, int frame)
    {
        var values = new List<(string, nint)>();
        if (of.ModulePath.Length == 0 || (of.Token >> 24) != 0x06) return values;
        IReadOnlyList<string> arguments = ArgumentNamesOf(of);
        for (int i = 0; i < arguments.Count; i++)
            if (Variables.GetActiveFrameArgumentValue(thread, i, frame) is var value and not 0) values.Add((arguments[i], value));
        foreach (LocalName local in SymbolsFor(of.ModulePath)?.GetLocalNames(of.Token) ?? [])
            if (Variables.GetActiveFrameLocalValue(thread, local.Slot, frame) is var value and not 0) values.Add((local.Name, value));
        return values;
    }

    /// <summary>The circles among threads that each wait for a lock another holds. A thread waits for one lock at a time, so a walk from
    /// each thread to its holder finds them all.</summary>
    internal static IReadOnlyList<IReadOnlyList<int>> Circles(IReadOnlyList<StoppedThread> threads)
    {
        Dictionary<int, int> waitsForThread = threads.Where(t => t.Awaits?.HeldBy is { } holder && holder != t.Id).ToDictionary(t => t.Id, t => t.Awaits!.HeldBy!.Value);
        var circles = new List<IReadOnlyList<int>>();
        var walked = new HashSet<int>();
        foreach (int start in waitsForThread.Keys)
        {
            var path = new List<int>();
            for (int at = start; walked.Add(at); at = waitsForThread[at])
            {
                path.Add(at);
                if (!waitsForThread.TryGetValue(at, out int holder)) break;
                if (path.IndexOf(holder) is var first and >= 0) { circles.Add(path[first..]); break; }
            }
        }
        return circles;
    }
}
