// The flawed target (ADR-020). The main thread calls Use(holder, n) every 50 ms; a second thread, "side", calls Side(i)
// every 50 ms. Holder's getters are what an evaluation at USE_HERE calls:
//   Fast            returns at once.
//   Sleeps          sleeps for ever in a finally block, which an abort waits for, so its evaluation is held. A plain sleep is
//                   not enough: .NET 11 aborts it on macOS and Windows, where its Thread.Sleep is managed code.
//   Spins           spins for ever with no call in its loop: an abort ends it within about 0.5 s.
//   Late            waits in a finally block until the file named by DRHOOK_LATE_RETURNS exists, then returns: the abort takes effect
//                   when it returns. It slept for 8 s, and on a busy machine it returned before DrHook had given up (CI run 52142460824).
//   Slow            returns when the side thread has called Side three times more.
//   SpinsInFinally  spins for ever in a finally block, which an abort waits for: held.
//   Ends            ends the process with exit code 5: there is no return.
// Started with `transfers`, it hangs instead: two threads each hold one account's lock and wait for the other's, as two transfers in opposite
// directions do. It says so in a line once each waits for its second lock. With `transfers lock-type` the accounts are locked with System.Threading.Lock instead of the object itself.
// Started with `say-running <report>`, it makes the report after the first Use.
// Started with `laps <threads> <laps>`, it has that many threads pass one line, LAP_HERE, lap after lap, and ends (ADR-023). A condition there can read `which` and
// `lap`, or call a getter of `work`: Number needs no other thread, FromATask needs one of the pool, and Freezes holds the whole process, as a signal or a frozen
// container does: no thread runs, the runtime answers nothing, and the getter does not return. RunsWhereNoInstructionIs (Windows arm64) has its thread run for
// ever at a word that is no instruction, with each "illegal instruction" answered "go on", in what the runtime takes for managed code: the state .NET's own
// pass over a breakpoint left a thread in on GitHub's runner (finding 180). The other threads run, the program cannot halt, and the getter does not return.
// With `main-waits` after them, the main thread has a statement (its marker is MAIN_WAITS_HERE) that ends only when the threads have made twice as many passes as
// there are of them.
// Started with `at-no-instruction` (Windows arm64), a thread of its own calls RunsWhereNoInstructionIs with no debugger asking for it: the program goes
// silent, and can neither halt nor end.
// The lines are found by their markers; keep each marker on its line.

if (args is ["transfers", ..])   // BEGINS_HERE
{
    bool lockType = args is [_, "lock-type"];
    var savings = new Account("savings", 100);
    var salary = new Account("salary", 100);
    var there = new Thread(() => Bank.Transfer(savings, salary, 10, lockType)) { Name = "savings to salary" };
    var back = new Thread(() => Bank.Transfer(salary, savings, 20, lockType)) { Name = "salary to savings" };
    there.Start();
    back.Start();
    // Past the meeting nothing but the second lock makes a thread wait. A thread of its own says it, so that this one is in its Join.
    Thread main = Thread.CurrentThread;
    new Thread(() =>
    {
        while (Bank.PastTheMeeting < 2 || new[] { there, back, main }.Any(t => !t.ThreadState.HasFlag(ThreadState.WaitSleepJoin))) Thread.Sleep(10); // time: asks again
        Console.WriteLine("each waits for the other's lock");
    }) { IsBackground = true, Name = "says so" }.Start();
    there.Join();
    back.Join();
    return;
}

if (args is ["laps", string threadCount, string lapCount, ..])
{
    Laps.All(int.Parse(threadCount), int.Parse(lapCount), mainWaits: args is [.., "main-waits"]);
    return;
}

if (args is ["at-no-instruction"])
{
    Console.WriteLine("begins"); // NO_INSTRUCTION_BEGINS_HERE
    new Thread(() => _ = new Work(0).RunsWhereNoInstructionIs) { Name = "at no instruction" }.Start();
    Thread.Sleep(Timeout.Infinite);
}

var holder = new Holder();
new Thread(() => { for (int i = 1; ; i++) { Side(i); Holder.SideCalls = i; Thread.Sleep(50); } }) { IsBackground = true, Name = "side" }.Start(); // time: the program's own, its side beat
for (int n = 1; ; n++)
{
    n = Use(holder, n);
    if (n == 1 && args is ["say-running", string report]) File.WriteAllText(report, "running");
    Thread.Sleep(50); // time: the program's own, its beat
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
    public static volatile int SideCalls;
    public int Fast => 1;
    public int Sleeps { get { try { } finally { Thread.Sleep(Timeout.Infinite); } return 1; } }   // SLEEPS_HERE
    public int Spins { get { while (!_never) { } return 1; } }   // SPINS_HERE
    public int Late { get { try { } finally { while (!File.Exists(Environment.GetEnvironmentVariable("DRHOOK_LATE_RETURNS"))) Thread.Sleep(20); } return 1; } } // time: asks again
    public int Slow { get { for (int before = SideCalls; SideCalls < before + 3;) Thread.Sleep(10); return 1; } } // time: asks again
    public int Ends { get { Environment.Exit(5); return 1; } }
    public int SpinsInFinally { get { try { } finally { while (!_never) { } } return 1; } }
}

sealed class Work(int number)
{
    private int _asked;
    public int Number { get { _asked++; return number; } }
    public int FromATask => Task.Run(() => 1).Result;
    public int Freezes
    {
        get
        {
            if (OperatingSystem.IsWindows()) NtSuspendProcess(-1);   // -1: this process
            else kill(Environment.ProcessId, OperatingSystem.IsMacOS() ? 17 : 19);   // SIGSTOP
            Thread.Sleep(Timeout.Infinite);
            return 1;
        }
    }

    public unsafe int RunsWhereNoInstructionIs
    {
        get
        {
            if (!OperatingSystem.IsWindows() || System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.Arm64)
                throw new PlatformNotSupportedException("RunsWhereNoInstructionIs is written for Windows arm64.");
            nint page = VirtualAlloc(0, 4096, 0x3000, 0x40);   // committed and reserved, executable, and zero: no word of it is an instruction
            // A vectored exception handler in the page's second half: to exception 0xC000001D, illegal instruction, it answers EXCEPTION_CONTINUE_EXECUTION,
            // to every other EXCEPTION_CONTINUE_SEARCH.
            //   ldr x1, [x0]; ldr w1, [x1]; mov w2, #0x1d; movk w2, #0xc000, lsl #16; cmp w1, w2; b.ne search; mov w0, #-1; ret; search: mov w0, #0; ret
            ReadOnlySpan<uint> handler = [0xF9400001, 0xB9400021, 0x528003A2, 0x72B80002, 0x6B02003F, 0x54000061, 0x12800000, 0xD65F03C0, 0x52800000, 0xD65F03C0];
            handler.CopyTo(new Span<uint>((void*)(page + 2048), handler.Length));
            FlushInstructionCache(-1, page, 4096);
            AddVectoredExceptionHandler(1, page + 2048);
            // Called with no transition, so that the runtime takes this thread to be in managed code for as long as it is there.
            ((delegate* unmanaged[SuppressGCTransition]<void>)page)();
            return 1;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern nint VirtualAlloc(nint address, nuint size, uint type, uint protect);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern int FlushInstructionCache(nint process, nint address, nuint size);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern nint AddVectoredExceptionHandler(uint first, nint handler);

    [System.Runtime.InteropServices.DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(nint process);

    [System.Runtime.InteropServices.DllImport("libc")]
    private static extern int kill(int pid, int signal);
}

static class Laps
{
    public static int Passes;

    // The mode `laps`, in a method of its own: the program's entry point stays as short as it was. On Linux arm64 a program on .NET 10 can die
    // under a debugger by a fault of the runtime's, at a thread's first call, and where the program's code lies decides whether it does
    // (finding 178). With this mode's statements in the entry point, and tiered compilation off as CI has it there, this program died at
    // every launch through the worker (omega-ubuntu, 2026-12-31, 100 of 100).
    public static void All(int threads, int laps, bool mainWaits)
    {
        Thread[] all = Enumerable.Range(0, threads).Select(which => new Thread(() => Run(which, laps, new Work(which))) { Name = $"laps {which}" }).ToArray();
        foreach (Thread thread in all) thread.Start();
        if (mainWaits)
        {
            int seen = Passes;   // MAIN_BEGINS_HERE
            Until(seen + 2 * all.Length);   // MAIN_WAITS_HERE
            seen = Passes;   // MAIN_AFTER_THE_WAIT
            GC.KeepAlive(seen);
        }
        foreach (Thread thread in all) thread.Join();
        Console.WriteLine($"{Passes} passes");
    }

    public static int Run(int which, int laps, Work work)
    {
        int sum = 0;
        for (int lap = 0; lap < laps; lap++)
        {
            Thread.Sleep(Random.Shared.Next(1, 4)); // time: the program's own, between its laps
            sum += lap;   // LAP_HERE
            Interlocked.Increment(ref Passes);   // LAP_COUNTED
        }   // LAP_ENDS
        return sum;
    }

    // Returns when the threads have made that many passes: a statement that ends only when other threads have gone by LAP_HERE.
    public static void Until(int passes)
    {
        while (Volatile.Read(ref Passes) < passes) Thread.Sleep(1); // time: the program's own, between two looks at the count
    }
}

sealed class Account(string name, int balance)
{
    public string Name { get; } = name;
    public int Balance { get; set; } = balance;
    public Lock Gate { get; } = new();
}

static class Bank
{
    private static readonly Barrier _eachHoldsOne = new(2);
    public static volatile int PastTheMeeting;

    public static void Transfer(Account from, Account to, int amount, bool lockType)
    {
        if (lockType)
        {
            lock (from.Gate)
            {
                _eachHoldsOne.SignalAndWait();
                Interlocked.Increment(ref PastTheMeeting);
                lock (to.Gate) Move(from, to, amount);   // WAITS_FOR_GATE
            }
        }
        else
        {
            lock (from)
            {
                _eachHoldsOne.SignalAndWait();
                Interlocked.Increment(ref PastTheMeeting);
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
