#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0

// Probe 128's target. Each beat keeps 16 MB more, touched so that it is resident, starts one more thread that sleeps,
// collects generation 0, and every third beat every generation. Then it reads its own numbers into locals, so that a
// debugger stopped at the marker can compare what it reads from outside with what the target saw from inside, and
// reaches the marker. One more thread counts without pause in spinner.Count, so that the debugger can see whether the
// target's other threads run while it evaluates a call at a stop. Ends by itself after 60 beats.

using System.Threading;

var spinner = new Spinner();
new Thread(state => { var counting = (Spinner)state!; while (true) counting.Count++; }) { IsBackground = true, Name = "spinner" }.Start(spinner);
var kept = new List<byte[]>();
for (int beat = 1; beat <= 60; beat++)
{
    byte[] block = new byte[16 * 1024 * 1024];
    Array.Fill(block, (byte)beat);
    kept.Add(block);
    new Thread(() => Thread.Sleep(Timeout.Infinite)) { IsBackground = true, Name = $"sleeper {beat}" }.Start();
    GC.Collect(0);
    if (beat % 3 == 0) GC.Collect();

    long workingSet = Environment.WorkingSet;
    long totalMemory = GC.GetTotalMemory(false);
    int gen0 = GC.CollectionCount(0);
    int gen1 = GC.CollectionCount(1);
    int gen2 = GC.CollectionCount(2);
    int threads = System.Diagnostics.Process.GetCurrentProcess().Threads.Count;
    Beat.Last = beat;   // METRICS_HERE
    Thread.Sleep(50);
}

static class Beat
{
    public static int Last;
}

sealed class Spinner
{
    public long Count;
}
