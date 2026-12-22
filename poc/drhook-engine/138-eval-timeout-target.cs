#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 138's target: <heartbeat>. A loop that calls Use(holder, n) every 50 ms and writes n to the heartbeat file after
// each call, so a reader can tell whether it runs; another thread calls Side(i) and writes its own count to <heartbeat>.side
// every 50 ms, and every 20th time a full GC, a thread or an exception (P138_EVENT), so a reader can tell whether the
// process runs, and does each of those, when the loop's thread is held or its debugger has gone. Holder's getters are what a breakpoint condition calls:
//   Fast    returns at once.
//   Sleeps  sleeps for ever.
//   Waits   waits for a lock that another thread holds for ever.
//   Spins   spins for ever, with no call in its loop.
//   Late    sleeps for 15 s, then returns: past the 10 s a condition waits.
//   Later   sleeps for 30 s, then returns.
//   Slow    sleeps for 1 s, then returns: within the 10 s.
//   SpinsInFinally  spins for ever in a finally block.
//   Native  blocks for ever in native code, through P/Invoke (sleep(3), or Sleep on Windows).

using System.Runtime.InteropServices;

var holder = new Holder();
new Thread(() => { lock (Holder.Gate) Thread.Sleep(Timeout.Infinite); }) { IsBackground = true, Name = "holds the gate" }.Start();
Thread.Sleep(100); // the other thread has taken the lock
new Thread(() => { for (int i = 1; ; i++) { File.WriteAllText(args[0] + ".side", Side(i).ToString(System.Globalization.CultureInfo.InvariantCulture)); if (i % 20 == 0) Every20th(); Thread.Sleep(50); } }) { IsBackground = true, Name = "side beat" }.Start();
for (int n = 1; ; n++)
{
    n = Use(holder, n);
    File.WriteAllText(args[0], n.ToString(System.Globalization.CultureInfo.InvariantCulture));
    Thread.Sleep(50);
}

static int Use(Holder holder, int n)
{
    return n;   // HERE
}

// What the side thread does every 20th time, from P138_EVENT: a full GC (gc, the default), a thread started and ended
// (thread), or an exception thrown and caught (exception).
static void Every20th()
{
    switch (Environment.GetEnvironmentVariable("P138_EVENT") ?? "gc")
    {
        case "thread": var t = new Thread(() => { }); t.Start(); t.Join(); break;
        case "exception": try { throw new InvalidOperationException("probe 138"); } catch (InvalidOperationException) { } break;
        default: GC.Collect(); break;
    }
}

static int Side(int i)
{
    return i;   // SIDE
}

sealed class Holder
{
    public static readonly object Gate = new();
    private static volatile bool _never = false;
    public int Fast => 1;
    public int Sleeps { get { Thread.Sleep(Timeout.Infinite); return 1; } }
    public int Waits { get { lock (Gate) return 1; } }
    public int Spins { get { while (!_never) { } return 1; } }
    public int Late { get { Thread.Sleep(15000); return 1; } }
    public int Later { get { Thread.Sleep(30000); return 1; } }
    public int Slow { get { Thread.Sleep(1000); return 1; } }
    public int SpinsInFinally { get { try { } finally { while (!_never) { } } return 1; } }
    public int Native { get { for (;;) { if (OperatingSystem.IsWindows()) WinSleep(uint.MaxValue); else UnixSleep(100000); } } }

    [DllImport("libc", EntryPoint = "sleep")] private static extern uint UnixSleep(uint seconds);
    [DllImport("kernel32", EntryPoint = "Sleep")] private static extern void WinSleep(uint milliseconds);
}
