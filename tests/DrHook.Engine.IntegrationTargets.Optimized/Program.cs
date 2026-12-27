// DrHook.Engine — Layer 3 launchable integration target, always built optimized (see the csproj). Each statement a test
// steps over is a call that is not inlined, so the JIT keeps its line. The last call may be made a tail call, so no test
// steps from it.

using System.Runtime.CompilerServices;
using System.Threading;
using DrHook.Engine.IntegrationTargets;

// `as-written`: the AsWrittenTest mode, whose marked lines are in the snapshot target's Written.cs.
if (args is ["as-written"])
{
    Written.RunAsync().GetAwaiter().GetResult();
    return;
}

for (int beat = 1; beat <= 600; beat++)
{
    Optimized.Work(beat);
    Optimized.LeaveUnused(beat, beat + 100);
    Thread.Sleep(50);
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
