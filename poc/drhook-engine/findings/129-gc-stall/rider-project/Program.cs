// Probe 129's target (poc/drhook-engine/129-gc-stall-target.cs at 5135317e), as a project for Martin's check in Rider:
// does a target that starts a thread and collects each beat stall under Rider's debugger, as it does under DrHook?
// Its beat loop is byte-identical to the probe's target's; the rest differs, each part added during the check of
// 2026-12-21. With no arguments it runs "none yes 30" and names its report itself. Before the beats it waits, if asked,
// for a debugger to attach (PROBE129_WAIT_FOR_DEBUGGER=1) or for a file to exist (PROBE129_WAIT_FOR_FILE). After them it
// writes the report and its verdict to the console, and a context file: the DOTNET_, COMPlus_ and CORECLR_ variables it
// was started with, whether a debugger was attached, and the JIT's counts. A beat over 1000 ms is a stall.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading;

if (args.Length == 0) args = ["none", "yes", "30", $"/tmp/probe129-rider-{DateTime.Now:yyyyMMdd-HHmmss}.txt"];
string spinner = args[0];
bool sleepers = args[1] == "yes";
int beats = int.Parse(args[2], CultureInfo.InvariantCulture);
using var report = new StreamWriter(args[3]) { AutoFlush = true };
report.WriteLine($"runtime {Environment.Version}");

// For an attach: wait, before the beats, until a debugger is attached.
if (Environment.GetEnvironmentVariable("PROBE129_WAIT_FOR_DEBUGGER") == "1") while (!Debugger.IsAttached) Thread.Sleep(50);
// Or until a file exists, so that something can be set up first (an EventPipe session).
if (Environment.GetEnvironmentVariable("PROBE129_WAIT_FOR_FILE") is { } go) while (!File.Exists(go)) Thread.Sleep(50);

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

report.Dispose();
string[] lines = File.ReadAllLines(args[3]);
foreach (string line in lines) Console.WriteLine(line);
double longest = lines.Where(l => l.StartsWith("beat ", StringComparison.Ordinal)).Select(l => double.Parse(l.Split(' ')[2], CultureInfo.InvariantCulture)).DefaultIfEmpty(0).Max();
Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"longest beat {longest:F1} ms: {(longest > 1000 ? "STALL" : "no stall")}; report {args[3]}"));

// What the debugger leaves visible in the target (after the beats, so the loop is unchanged): the runtime environment
// it was started with, and how much the JIT compiled. A debugger that turns off precompiled code or optimization shows here.
using (var context = new StreamWriter(args[3] + ".context.txt"))
{
    foreach (System.Collections.DictionaryEntry v in Environment.GetEnvironmentVariables())
        if (v.Key is string k && (k.StartsWith("DOTNET_", StringComparison.Ordinal) || k.StartsWith("COMPlus_", StringComparison.Ordinal) || k.StartsWith("CORECLR_", StringComparison.Ordinal)))
            context.WriteLine($"env {k}={v.Value}");
    context.WriteLine($"debugger attached {Debugger.IsAttached}");
    context.WriteLine(string.Create(CultureInfo.InvariantCulture, $"jit methods {System.Runtime.JitInfo.GetCompiledMethodCount()}, IL bytes {System.Runtime.JitInfo.GetCompiledILBytes()}, time {System.Runtime.JitInfo.GetCompilationTime().TotalMilliseconds:F1} ms"));
    context.WriteLine($"process {Environment.ProcessPath}; args {string.Join(' ', Environment.GetCommandLineArgs())}");
}
Console.WriteLine(File.ReadAllText(args[3] + ".context.txt"));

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
