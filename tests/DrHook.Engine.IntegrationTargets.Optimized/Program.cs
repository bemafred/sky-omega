// DrHook.Engine — Layer 3 launchable integration target, always built optimized (see the csproj). Each statement a test
// steps over is a call that is not inlined, so the JIT keeps its line. The last call may be made a tail call, so no test
// steps from it.

using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using DrHook.Engine.IntegrationTargets;

// `as-written`: the AsWrittenTest mode, whose marked lines are in the snapshot target's Written.cs.
if (args is ["as-written"])
{
    Written.RunAsync().GetAwaiter().GetResult();
    return;
}

// The WithoutPlaceTest modes (finding 174): statements that the compiled code has no place for a breakpoint at, each for a reason of its own.
switch (args)
{
    case ["return"]:
        for (int call = 1; call <= 3; call++) WithoutPlace.Return(call);
        return;
    case ["return-on", string report]: // until the test ends it
        WithoutPlace.Return(0);
        File.WriteAllText(report, "running");
        for (long started = Environment.TickCount64; Environment.TickCount64 - started < 60_000; Thread.Sleep(20)) WithoutPlace.Return(1); // time: the program's own, its beat
        return;
    case ["compiled-again", string rounds]: // until the test ends it. The report is made again whenever the test has taken it away: another round.
        for (long started = Environment.TickCount64; Environment.TickCount64 - started < 30_000; Thread.Sleep(1)) // time: the program's own, its beat
        {
            WithoutPlace.Halve(7);
            if (File.Exists(rounds)) continue;
            File.WriteAllText(rounds + ".new", "a round");
            File.Move(rounds + ".new", rounds);
        }
        return;
    case ["built-in"]:
        WithoutPlace.CallSmall(3);
        return;
}

for (int beat = 1; beat <= 600; beat++)
{
    Optimized.Work(beat);
    Optimized.LeaveUnused(beat, beat + 100);
    Thread.Sleep(50); // time: the program's own, its beat
}

static class Optimized
{
    private static long _total;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Work(int n)
    {
        Add(n);   // FIRST_HERE
        Add(n + 1);   // SECOND_HERE
        Add(n + 2);
    }

    // `unused` is never read, so optimized code does not keep it: at the marker the register it came in has been used for
    // the call before. Optimized from its first call, since the first tier's code keeps every parameter.
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    public static void LeaveUnused(int unused, int used)
    {
        Add(used);
        Add(used + 1);   // UNUSED_IS_GONE_HERE
        Add(used + 2);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Add(int n)
    {
        _total += n;   // IN_ADD_HERE
    }
}

static class WithoutPlace
{
    private static int _calls;

    // The value to return is on the evaluation stack where `return` begins, and the compiler keeps a place only where that is empty.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Return(int x)
    {
        _calls++;
        int y = x + _calls;   // BEFORE_THE_RETURN
        return y;   // THE_RETURN
    }

    // Hot, and compiled again. Nobody uses the half: the first code computes it, and the optimized code does not.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Halve(int x)
    {
        _calls++;
        int half = Half(x);   // THE_HALF
        _calls++;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Half(int x) => x / 2;

    // Optimized from its first call, and Small is built into it.
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    public static void CallSmall(int times)
    {
        for (int i = 0; i < times; i++) Small();   // CALLS_SMALL
    }

    private static void Small() => _calls++;   // IN_SMALL
}
