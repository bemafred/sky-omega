#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 135's target: <mode> <report>. It writes "up" when it runs, "work <n>" for each call of Work.Do, and "end".
//   beats              works every 20 ms for 12 s; it never waits for a debugger.
//   collects           the same, starting a thread and collecting generation 0 before each work: finding 129's stall.
//   idle               sleeps for 8 s, then works once.
//   holds              waits for a debugger, looking every 100 ms, then works once.
//   holds-then-breaks  the same, looking every second, with a Debugger.Break() before the work, as a test host does.

using System.Diagnostics;

string mode = args[0];
using var report = new StreamWriter(args[1]) { AutoFlush = true };
report.WriteLine("up");
var ran = Stopwatch.StartNew();
switch (mode)
{
    case "beats":
        for (int n = 1; ran.Elapsed < TimeSpan.FromSeconds(12); n++) { Work.Do(n, report); Thread.Sleep(20); }
        break;
    case "collects":
        for (int n = 1; ran.Elapsed < TimeSpan.FromSeconds(12); n++)
        {
            new Thread(() => Thread.Sleep(500)) { IsBackground = true }.Start();
            GC.Collect(0);
            Work.Do(n, report);
            Thread.Sleep(20);
        }
        break;
    case "idle":
        Thread.Sleep(8000);
        Work.Do(1, report);
        break;
    case "holds":
        while (!Debugger.IsAttached && ran.Elapsed < TimeSpan.FromSeconds(30)) Thread.Sleep(100);
        Work.Do(1, report);
        break;
    case "holds-then-breaks":
        while (!Debugger.IsAttached && ran.Elapsed < TimeSpan.FromSeconds(30)) Thread.Sleep(1000);
        Debugger.Break();
        Work.Do(1, report);
        break;
}
Thread.Sleep(1000);
report.WriteLine("end");
return 0;

static class Work
{
    public static void Do(int n, StreamWriter report)
    {
        report.WriteLine($"work {n}");   // WORK_HERE
    }
}
