// DrHook.Engine — Layer 3 launchable integration target, always built optimized (see the csproj). Each statement a test
// steps over is a call that is not inlined, so the JIT keeps its line. The last call may be made a tail call, so no test
// steps from it.

using System.Runtime.CompilerServices;
using System.Threading;

for (int beat = 1; beat <= 600; beat++)
{
    Optimized.Work(beat);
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

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Add(int n)
    {
        _total += n;   // IN_ADD_HERE
    }
}
