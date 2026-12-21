#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 131's target: <beats> <report>, or "child". The first thing it does is start a thread and collect, so a session of
// GC events that is not open by then misses collection 1. Each beat is probe 129's: keep 4 MB more, start a thread that
// sleeps, collect generation 0. Each beat's time goes to the report at once. After the beats it writes what the runtime
// says of its collections, for the session's summary to be compared with. Then it starts itself as a child, "child", which
// ends at once, and writes whether the child ended within 10 s: a .NET child inherits this process's environment.

using System.Diagnostics;
using System.Globalization;

if (args is ["child"]) return 0;

long started = Stopwatch.GetTimestamp();
new Thread(() => Thread.Sleep(Timeout.Infinite)) { IsBackground = true }.Start();
GC.Collect(0);
double firstMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;

int beats = int.Parse(args[0], CultureInfo.InvariantCulture);
using var report = new StreamWriter(args[1]) { AutoFlush = true };
report.WriteLine($"runtime {Environment.Version}");
report.WriteLine(string.Create(CultureInfo.InvariantCulture, $"beat 1 {firstMs:F1} ms"));

var kept = new List<byte[]>();
for (int beat = 2; beat <= beats; beat++)
{
    started = Stopwatch.GetTimestamp();
    byte[] block = new byte[4 * 1024 * 1024];
    Array.Fill(block, (byte)beat);
    kept.Add(block);
    new Thread(() => Thread.Sleep(Timeout.Infinite)) { IsBackground = true }.Start();
    GC.Collect(0);
    report.WriteLine(string.Create(CultureInfo.InvariantCulture, $"beat {beat} {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1} ms"));
    Thread.Sleep(20);
}

report.WriteLine(string.Create(CultureInfo.InvariantCulture,
    $"own {GC.CollectionCount(0)} {GC.CollectionCount(1)} {GC.CollectionCount(2)} {GC.GetTotalPauseDuration().TotalMilliseconds:F1} {GC.GetGCMemoryInfo(GCKind.Any).HeapSizeBytes}"));

var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
foreach (string a in new[] { "exec", typeof(Program).Assembly.Location, "child" }) start.ArgumentList.Add(a);
long childStarted = Stopwatch.GetTimestamp();
using Process child = Process.Start(start)!;
if (child.WaitForExit(10_000))
    report.WriteLine(string.Create(CultureInfo.InvariantCulture, $"child ended in {Stopwatch.GetElapsedTime(childStarted).TotalMilliseconds:F0} ms, exit {child.ExitCode}"));
else
{
    child.Kill();
    child.WaitForExit();
    report.WriteLine("child did not end within 10 s; killed");
}
GC.KeepAlive(kept);
return 0;
