#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0
#:property PublishAot=false

// The program that probe 180 debugs: one thread walks a loop, which the probe steps through, while 30 calls at once come to one line on the threads of the pool, each after a wait.
// A comment such as `walk 2` names a place. The argument is the laps of each call. With a second argument `burst` 12 threads of their own come to one line at the same moment
// instead, lap after lap: a barrier lets them go together; with `notify` six more threads also tell the debugger of a cross-thread dependency again and again.

int laps = int.Parse(args[0]);
var walker = new Thread(Cases.Walk);
walker.Start();
Cases.Begun.Wait();
if (args.Length > 1 && args[1] is "burst" or "notify")
{
    // `notify`: six more threads tell the debugger of a cross-thread dependency again and again, as a contended lock does once.
    Thread[] notifiers = args[1] == "notify" ? Enumerable.Range(0, 6).Select(_ => new Thread(Cases.Notify) { IsBackground = true }).ToArray() : [];
    foreach (Thread notifier in notifiers) notifier.Start();
    Thread[] threads = Enumerable.Range(0, 12).Select(i => new Thread(() => Cases.Burst(i, laps * 30 / 12))).ToArray();
    foreach (Thread thread in threads) thread.Start();
    foreach (Thread thread in threads) thread.Join();
}
else Task.WaitAll(Enumerable.Range(0, 30).Select(i => Cases.CrowdAsync(i, laps)).ToArray());
Cases.Done = true;
walker.Join();
Console.WriteLine($"passed {Cases.Passed} times");

// What a condition at `burst 1` can ask: its getter runs code of the program's, and needs no other thread.
sealed class Seen(int which)
{
    private int _asked;
    public int Number { get { _asked++; return which; } }
}

static class Cases
{
    public static readonly ManualResetEventSlim Begun = new();
    public static volatile bool Done;
    public static int Passed;

    public static void Walk()
    {
        int sum = 0;                                        // walk 1
        Begun.Set();                                        // walk 2
        while (!Done)                                       // walk 3
        {                                                   // walk 4
            sum++;                                          // walk 5
            Thread.Sleep(1);                                // walk 6
        }                                                   // walk 7
    }                                                       // walk 8

    private static readonly Barrier Together = new(12);

    public static void Burst(int which, int laps)
    {
        for (int i = 0; i < laps; i++)
        {
            Together.SignalAndWait();
            Pass(which);
        }
    }

    public static void Notify()
    {
        while (!Done)
        {
            System.Diagnostics.Debugger.NotifyOfCrossThreadDependency();    // notify 1
            Thread.Yield();
        }
    }

    private static readonly Seen[] All = [.. Enumerable.Range(0, 12).Select(which => new Seen(which))];

    private static int Pass(int which)
    {
        Seen seen = All[which];
        int sum = which;
        sum += which;                                       // burst 1
        GC.KeepAlive(seen);
        Interlocked.Increment(ref Passed);
        return sum;
    }

    public static async Task<int> CrowdAsync(int which, int laps)
    {
        int sum = 0;                                        // crowd 0
        for (int i = 0; i < laps; i++)
        {
            await Task.Delay(Random.Shared.Next(1, 15));
            sum += which;                                   // crowd 1
            Interlocked.Increment(ref Passed);
        }
        return sum;
    }
}
