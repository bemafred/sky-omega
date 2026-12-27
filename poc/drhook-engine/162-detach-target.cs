#:property TargetFramework=net10.0
#:property PublishAot=false
// Probe 162's target: sleeps in a loop, and says that it still runs: a turn's number in the file it is given, and "asked" when it is asked to end.
// With "threads" it starts one empty thread after another besides, so that the debugger always has an event to take.
using System.Runtime.InteropServices;

string told = args[0];
using var asked = new ManualResetEventSlim();
using PosixSignalRegistration term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c => { c.Cancel = true; asked.Set(); });
if (args.Length > 1 && args[1] == "threads")
    new Thread(() => { while (!asked.IsSet) { var one = new Thread(() => { }); one.Start(); one.Join(); } }) { IsBackground = true }.Start();
for (int turn = 1; !asked.IsSet; turn++)
{
    File.WriteAllText(told, turn.ToString());
    Thread.Sleep(200);   // SLEEP
    GC.KeepAlive(turn);  // AFTER
}
File.WriteAllText(told, "asked");   // ENDS
return 0;   // ENDS
