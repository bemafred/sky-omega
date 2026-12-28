#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0
#:property PublishAot=false

// The program of probe 173: threads that each run one short method a few laps. Args: how many threads, how many laps.

(int count, int laps) = (int.Parse(args[0]), int.Parse(args[1]));
Thread[] threads = Enumerable.Range(0, count).Select(i => new Thread(() => Laps.OnAThread(i, laps))).ToArray();
foreach (Thread thread in threads) thread.Start();
foreach (Thread thread in threads) thread.Join();
Console.WriteLine($"{Laps.Done} done");

static class Laps
{
    public static int Done;

    public static int OnAThread(int which, int laps)
    {
        int sum = 0;                                        // first
        for (int i = 0; i < laps; i++)
        {
            Thread.Sleep(Random.Shared.Next(1, 15));
            sum += which;                                   // fifth
        }
        Interlocked.Increment(ref Done);
        return sum;                                         // last
    }
}
