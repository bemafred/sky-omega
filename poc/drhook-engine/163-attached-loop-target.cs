#:property TargetFramework=net10.0
#:property PublishAot=false

// The target of probe 163: a loop that passes one line every 20 ms, and says in a file how often it has.

using var told = new FileStream(args[0], FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite, 1);
for (long beat = 1; beat <= 30_000; beat++) // ten minutes; the probe ends it before
{
    told.Position = 0;
    told.Write(BitConverter.GetBytes(beat)); // BEAT
    told.Flush();
    Thread.Sleep(20);
}
