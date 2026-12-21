#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 133's target: <beats> <threads>. Each beat starts a thread that ends after half a second when threads is "yes",
// collects generation 0, and reaches the marker at once, so that a breakpoint there stops the target just after a
// collection.

using System.Globalization;

int beats = int.Parse(args[0], CultureInfo.InvariantCulture);
bool threads = args[1] == "yes";
for (int beat = 1; beat <= beats; beat++)
{
    if (threads) new Thread(() => Thread.Sleep(500)) { IsBackground = true }.Start();
    GC.Collect(0);
    Beat.Last = beat;   // BEAT_HERE
    Thread.Sleep(20);
}
return 0;

static class Beat
{
    public static int Last;
}
