#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0
#:property PublishAot=false

// The program of probe 171: threads that all run through one line. Args: how many threads, how many laps each, and how they go on: by themselves; taking a lock
// in turn; as tasks that keep their thread of the pool; or as tasks that give it back between the laps, as a server's requests do.

(int threads, int laps) = (int.Parse(args[0]), int.Parse(args[1]));
Laps.InTurn = args[2] == "in-turn";
Thread[] all = Enumerable.Range(0, threads).Select(which => new Thread(() => Laps.Run(which, 0, laps, new Work(which)))).ToArray();
if (args[2] == "keeps") Task.WaitAll(Enumerable.Range(0, threads).Select(which => Task.Run(() => Laps.Run(which, 0, laps, new Work(which)))).ToArray());
else if (args[2] == "gives-back") Task.WaitAll(Enumerable.Range(0, threads).Select(which => Laps.RunAsync(which, laps, new Work(which))).ToArray());
else
{
    foreach (Thread thread in all) thread.Start();
    foreach (Thread thread in all) thread.Join();
}
Console.WriteLine($"{Laps.Passes} passes");

sealed class Work(int number)
{
    private static readonly object _gate = new();
    private int _asked;
    public int Number { get { _asked++; return number; } }                                      // to read it runs this
    public int FromATask => Task.Run(() => 1).Result;                                           // needs a thread of the pool
    public int FromThePool => Task.Run(async () => { await Task.Yield(); return 1; }).Result;   // needs another thread of the pool than its own
    public int UnderALock { get { lock (_gate) return 1; } }                                    // may be held by another thread of Run
    public int Collected { get { GC.Collect(); return 1; } }                                    // the collector halts all threads
    public int Finalized { get { GC.Collect(); GC.WaitForPendingFinalizers(); return 1; } }     // needs the finalizers' thread
    public static void Hold() { lock (_gate) Thread.Sleep(1); }
}

static class Laps
{
    public static int Passes;
    public static bool InTurn;

    public static async Task RunAsync(int which, int laps, Work work)
    {
        for (int lap = 0; lap < laps; lap++)
        {
            await Task.Delay(Random.Shared.Next(1, 4));
            Run(which, lap, lap + 1, work);
        }
    }

    public static int Run(int which, int from, int to, Work work)
    {
        int sum = 0;
        for (int lap = from; lap < to; lap++)
        {
            if (InTurn) Work.Hold(); else Thread.Sleep(Random.Shared.Next(1, 4));
            sum += lap;                                     // here
            Interlocked.Increment(ref Passes);
        }
        return sum;
    }
}
