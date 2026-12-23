// The flawed target (ADR-020). The main thread calls Use(holder, n) every 50 ms; a second thread, "side", calls Side(i)
// every 50 ms. Holder's getters are what an evaluation at USE_HERE calls:
//   Fast            returns at once.
//   Sleeps          sleeps for ever in a finally block, which an abort waits for, so its evaluation is held. A plain sleep is
//                   not enough: .NET 11 aborts it on macOS and Windows, where its Thread.Sleep is managed code.
//   Spins           spins for ever with no call in its loop: an abort ends it within about 0.5 s.
//   Late            sleeps for 8 s in a finally block, then returns: the abort takes effect when it returns.
//   Slow            sleeps for 1 s, then returns: the side thread runs meanwhile.
//   SpinsInFinally  spins for ever in a finally block, which an abort waits for: held.
//   Ends            ends the process with exit code 5: there is no return.
// The lines are found by their markers; keep each marker on its line.

var holder = new Holder();
new Thread(() => { for (int i = 1; ; i++) { Side(i); Thread.Sleep(50); } }) { IsBackground = true, Name = "side" }.Start();
for (int n = 1; ; n++)
{
    n = Use(holder, n);
    Thread.Sleep(50);
}

static int Use(Holder holder, int n)
{
    return n + holder.Fast - 1;   // USE_HERE
}

static int Side(int i)
{
    return i;   // SIDE_HERE
}

sealed class Holder
{
    private static volatile bool _never = false;   // never set: the loops below never end
    public int Fast => 1;
    public int Sleeps { get { try { } finally { Thread.Sleep(Timeout.Infinite); } return 1; } }   // SLEEPS_HERE
    public int Spins { get { while (!_never) { } return 1; } }   // SPINS_HERE
    public int Late { get { try { } finally { Thread.Sleep(8000); } return 1; } }
    public int Slow { get { Thread.Sleep(1000); return 1; } }
    public int Ends { get { Environment.Exit(5); return 1; } }
    public int SpinsInFinally { get { try { } finally { while (!_never) { } } return 1; } }
}
