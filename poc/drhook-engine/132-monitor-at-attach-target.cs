#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 132's target: <seconds> <report>. It runs beats for that long, with or without a debugger: start a thread that
// ends after half a second, collect generation 0, wait 20 ms. Each beat goes to the report at once as "beat <n> <start>
// <ms>", the start in milliseconds of the system's clock (UTC), so the probe can place it against its attach and detach.
// It ends with "end".

using System.Diagnostics;
using System.Globalization;

int seconds = int.Parse(args[0], CultureInfo.InvariantCulture);
using var report = new StreamWriter(args[1]) { AutoFlush = true };
var ran = Stopwatch.StartNew();
for (int beat = 1; ran.Elapsed.TotalSeconds < seconds; beat++)
{
    long at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    long started = Stopwatch.GetTimestamp();
    new Thread(() => Thread.Sleep(500)) { IsBackground = true }.Start();
    GC.Collect(0);
    report.WriteLine(string.Create(CultureInfo.InvariantCulture, $"beat {beat} {at} {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1}"));
    Beat.Last = beat;   // BEAT_HERE
    Thread.Sleep(20);
}
report.WriteLine("end");
return 0;

static class Beat
{
    public static int Last;
}
