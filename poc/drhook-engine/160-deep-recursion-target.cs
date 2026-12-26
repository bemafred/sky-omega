#:property TargetFramework=net10.0
#:property PublishAot=false
// Probe 160's target: a recursion 400 deep, turn after turn. The turn it is in stands in the file it is given.
using Microsoft.Win32.SafeHandles;

using SafeFileHandle told = File.OpenHandle(args[0], FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
for (long turn = 1; ; turn++)
{
    RandomAccess.Write(told, BitConverter.GetBytes(turn), 0);
    long now = turn;   // TURN
    GC.KeepAlive(Deep.Countdown(400) + now);
}

static class Deep
{
    public static int Countdown(int n)
    {
        if (n == 0) return 0;
        int rest = Countdown(n - 1);   // CALL
        return rest + 1;   // RETURN
    }
}
