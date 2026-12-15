#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0

// Probe 126's target: <threads> threads, each calling Visit(worker, i) in a loop with nothing else between the calls,
// so that while a breakpoint is armed at its marker every thread reaches it at once. Ends by itself after <seconds>.

using System.Globalization;
using System.Threading;

int threads = int.Parse(args[0], CultureInfo.InvariantCulture);
int seconds = int.Parse(args[1], CultureInfo.InvariantCulture);
for (int t = 0; t < threads; t++)
{
    int worker = t;
    new Thread(() => { for (long i = 0; ; i++) Visitor.Visit(worker, i); }) { IsBackground = true, Name = $"worker {worker}" }.Start();
}
Thread.Sleep(TimeSpan.FromSeconds(seconds));
return 0;

static class Visitor
{
    public static long Sum;

    public static void Visit(int worker, long i)
    {
        Interlocked.Add(ref Sum, worker + i); // REMOVED_HERE
    }
}
