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
// Started with `transfers`, it hangs instead: two threads each hold one account's lock and wait for the other's, as two transfers in opposite
// directions do. With `transfers lock-type` the accounts are locked with System.Threading.Lock instead of the object itself.
// The lines are found by their markers; keep each marker on its line.

if (args is ["transfers", ..])
{
    bool lockType = args is [_, "lock-type"];
    var savings = new Account("savings", 100);
    var salary = new Account("salary", 100);
    var there = new Thread(() => Bank.Transfer(savings, salary, 10, lockType)) { Name = "savings to salary" };
    var back = new Thread(() => Bank.Transfer(salary, savings, 20, lockType)) { Name = "salary to savings" };
    there.Start();
    back.Start();
    there.Join();
    back.Join();
    return;
}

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

sealed class Account(string name, int balance)
{
    public string Name { get; } = name;
    public int Balance { get; set; } = balance;
    public Lock Gate { get; } = new();
}

static class Bank
{
    public static void Transfer(Account from, Account to, int amount, bool lockType)
    {
        if (lockType)
        {
            lock (from.Gate)
            {
                Thread.Sleep(200);
                lock (to.Gate) Move(from, to, amount);   // WAITS_FOR_GATE
            }
        }
        else
        {
            lock (from)
            {
                Thread.Sleep(200);
                lock (to) Move(from, to, amount);   // WAITS_FOR_ACCOUNT
            }
        }
    }

    private static void Move(Account from, Account to, int amount)
    {
        from.Balance -= amount;
        to.Balance += amount;
    }
}
