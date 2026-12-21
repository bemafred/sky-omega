#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0

// Probe 129's target: <spinner> <sleepers> <beats> <report> [go-file]. With spinner "tight" one more thread counts in a
// loop that makes no call, `while (true) counter.Count++;`; with "call" the loop calls a method that is not inlined; with
// "none" there is no such thread. Each beat keeps 4 MB more, starts a thread that sleeps when sleepers is "yes", and
// collects generation 0; it writes how long that took to the report, flushed at once, so that a beat a stall holds up
// shows in the report even when the target is killed, and reaches the marker. The report's first line is the runtime it
// ran on. With a go-file it waits, before the first beat, until that file exists: probe 130 opens an EventPipe session
// first.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading;

string spinner = args[0];
bool sleepers = args[1] == "yes";
int beats = int.Parse(args[2], CultureInfo.InvariantCulture);
using var report = new StreamWriter(args[3]) { AutoFlush = true };
report.WriteLine($"runtime {Environment.Version}");

if (args.Length > 4) while (!File.Exists(args[4])) Thread.Sleep(20);

var counter = new Counter();
if (spinner == "tight")
    new Thread(state => { var c = (Counter)state!; while (true) c.Count++; }) { IsBackground = true, Name = "spinner" }.Start(counter);
else if (spinner == "call")
    new Thread(state => { var c = (Counter)state!; while (true) Counter.Add(c); }) { IsBackground = true, Name = "spinner" }.Start(counter);

var kept = new List<byte[]>();
for (int beat = 1; beat <= beats; beat++)
{
    long started = Stopwatch.GetTimestamp();
    byte[] block = new byte[4 * 1024 * 1024];
    Array.Fill(block, (byte)beat);
    kept.Add(block);
    if (sleepers) new Thread(() => Thread.Sleep(Timeout.Infinite)) { IsBackground = true, Name = $"sleeper {beat}" }.Start();
    GC.Collect(0);
    double beatMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    report.WriteLine(string.Create(CultureInfo.InvariantCulture, $"beat {beat} {beatMs:F1} ms"));
    Beat.Last = beat;   // BEAT_HERE
    Thread.Sleep(20);
}

static class Beat
{
    public static int Last;
}

sealed class Counter
{
    public long Count;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Add(Counter c) => c.Count++;
}
