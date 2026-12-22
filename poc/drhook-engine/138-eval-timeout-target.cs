#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 138's target: <heartbeat>. A loop that calls Use(holder, n) every 50 ms and writes n to the heartbeat file after
// each call, so a reader can tell whether it runs; another thread writes its own count to <heartbeat>.side every 50 ms, so
// a reader can tell whether the process runs when the loop's thread is held. Holder's getters are what a breakpoint condition calls:
//   Fast    returns at once.
//   Sleeps  sleeps for ever.
//   Waits   waits for a lock that another thread holds for ever.
//   Spins   spins for ever, with no call in its loop.

var holder = new Holder();
new Thread(() => { lock (Holder.Gate) Thread.Sleep(Timeout.Infinite); }) { IsBackground = true, Name = "holds the gate" }.Start();
Thread.Sleep(100); // the other thread has taken the lock
new Thread(() => { for (int i = 1; ; i++) { File.WriteAllText(args[0] + ".side", i.ToString(System.Globalization.CultureInfo.InvariantCulture)); Thread.Sleep(50); } }) { IsBackground = true, Name = "side beat" }.Start();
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

sealed class Holder
{
    public static readonly object Gate = new();
    private static volatile bool _never = false;
    public int Fast => 1;
    public int Sleeps { get { Thread.Sleep(Timeout.Infinite); return 1; } }
    public int Waits { get { lock (Gate) return 1; } }
    public int Spins { get { while (!_never) { } return 1; } }
}
