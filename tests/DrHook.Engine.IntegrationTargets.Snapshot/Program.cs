// DrHook.Engine — Layer 3 LAUNCHABLE INTEGRATION TARGET for the ADR-012 Phase 1 CaptureState snapshot
// test. A plain net10 console app the substrate LAUNCHES under the debugger (DebugSession.Launch +
// entry-module hold-gate — no Debugger.Break crutch, unlike the attach-shaped MTP/VSTest targets).
// Worker.Compute(n, label) gives a two-frame call stack with named arguments and named locals at the
// marked code line, so the integration test can CaptureState a rich, self-contained snapshot. The marker
// token is kept OFF this header comment so the test's text search matches only the code line below
// (lesson from probes 17/18). Bounded loop — the test disposes the Owned session long before it ends.

using DrHook.Engine.IntegrationTargets;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

// `console-streams <report>`: the ConsoleIsolationTest mode (ADR-011 D2, probe 64). Touches all three standard
// streams — a marker on stdout and on stderr, then up to 1.5 s to read a line from stdin — and records what stdin
// gave in the report file, a channel independent of the streams under test.
if (args is ["console-streams", string reportPath])
{
    Console.WriteLine("CONSOLE_ISOLATION_STDOUT");
    Console.Out.Flush();
    Console.Error.WriteLine("CONSOLE_ISOLATION_STDERR");
    Console.Error.Flush();
    Task<string?> read = Task.Run(() => Console.In.ReadLine());
    string stdin = read.Wait(1500) ? (read.Result ?? "EOF") : "NOTHING_WITHIN_1500MS";
    File.WriteAllText(reportPath, $"stdin={stdin}\n");
    return;
}

// `exit-with <code>`: the TargetExitTest mode for an exit. The process ends with the given exit code.
if (args is ["exit-with", string exitCode])
{
    int code = int.Parse(exitCode, System.Globalization.CultureInfo.InvariantCulture);
    Environment.Exit(code);   // EXIT_HERE
}

// `throw-unhandled`: the ExceptionStopDefaultTest mode for an unhandled exception. Nothing catches it, and the process
// dies of it unless a debugger stops it first.
if (args is ["throw-unhandled"])
{
    throw new InvalidOperationException("drhook-integration-unhandled");   // UNHANDLED_HERE
}

// `work-once-attached <report>`: the AttachFirstStopTest mode for a target that waits for a debugger. It says in the report
// that it waits, and the moment a debugger is attached it does its only work, and ends.
if (args is ["work-once-attached", string waitingReport])
{
    File.WriteAllText(waitingReport, "waiting\n");
    while (!System.Diagnostics.Debugger.IsAttached) Thread.Sleep(20); // time: asks again
    File.AppendAllText(waitingReport, "worked\n");   // ONLY_WORK_HERE
    return;
}

// `break-once-attached <report>`: the same with a Debugger.Break() of its own before the work, as a test host has that waits
// for a debugger (VSTEST_HOST_DEBUG=1).
if (args is ["break-once-attached", string breakingReport])
{
    File.WriteAllText(breakingReport, "waiting\n");
    while (!System.Diagnostics.Debugger.IsAttached) Thread.Sleep(500); // time: asks again
    System.Diagnostics.Debugger.Break();
    File.AppendAllText(breakingReport, "worked\n");   // WORK_AFTER_BREAK_HERE
    return;
}

// `collect`: the GcMonitorTest mode. Three collections, of generations 0, 1 and 2, before the first marker; none between
// the markers; one of generation 0 after them, and the process ends.
if (args is ["collect"])
{
    GC.Collect(0);
    GC.Collect(1);
    GC.Collect(2);
    int collected = GC.CollectionCount(0);   // COLLECTED_HERE
    int nothing = collected + 1;   // NOTHING_COLLECTED_HERE
    GC.Collect(0);
    GC.KeepAlive(nothing);
    return;
}

// `collect-in-background`: the GcMonitorTest mode for a collection that runs beside the program. The heap is large enough
// (three million objects) that marking it takes far longer than reaching the first marker; the second comes after its end.
if (args is ["collect-in-background"])
{
    var chain = new List<object[]>();
    for (int n = 0; n < 3_000_000; n++) chain.Add([n]);
    GC.Collect(2, GCCollectionMode.Forced, blocking: true);
    long earlier = GC.GetGCMemoryInfo(GCKind.Background).Index;   // filling the heap has had background collections already
    GC.Collect(2, GCCollectionMode.Forced, blocking: false);
    GC.KeepAlive(chain);   // BACKGROUND_RUNNING_HERE
    while (GC.GetGCMemoryInfo(GCKind.Background).Index == earlier) Thread.Sleep(10); // time: asks again
    GC.KeepAlive(chain);   // BACKGROUND_ENDED_HERE
    return;
}

// `collect-beside-new-threads`: the GcMonitorTest mode for finding 129. Each collection comes as a thread starts, so under a
// debugger the runtime gives up most of their suspensions and begins them again.
if (args is ["collect-beside-new-threads"])
{
    int beats = 20;   // THREADS_FROM_HERE
    for (int beat = 1; beat <= beats; beat++)
    {
        new Thread(() => Thread.Sleep(200)) { IsBackground = true }.Start(); // time: the program's own, a thread that is there while others start
        GC.Collect(0);
        Thread.Sleep(5); // time: the program's own, its beat
    }
    return;
}

// `called-from-native`: the StackThroughNativeCodeTest mode. Managed code calls the C library's qsort, which calls managed
// code back, so the stack at the marker has native code between two managed parts.
if (args is ["called-from-native"])
{
    unsafe
    {
        nint library = NativeLibrary.Load(OperatingSystem.IsWindows() ? "ucrtbase" : OperatingSystem.IsMacOS() ? "libSystem.dylib" : "libc.so.6");
        var qsort = (delegate* unmanaged[Cdecl]<int*, nuint, nuint, delegate* unmanaged[Cdecl]<int*, int*, int>, void>)NativeLibrary.GetExport(library, "qsort");
        int* items = stackalloc int[] { 3, 1, 2 };
        qsort(items, 3, sizeof(int), &Compare);   // CALLS_NATIVE_HERE
    }
    return;

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    static unsafe int Compare(int* left, int* right)
    {
        return *left - *right;   // CALLED_FROM_NATIVE_HERE
    }
}

// Structs of 8 bytes with static fields of their own type, for what a stop shows of them (ValuesShownTest).
if (args is ["values"])
{
    DateTime utc = new(2026, 12, 26, 1, 2, 3, DateTimeKind.Utc);
    TimeSpan span = TimeSpan.FromMinutes(90.5);
    decimal price = 1234.50m, negative = -0.001m;
    DateTime local = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Local);
    DateTimeOffset offset = new(2026, 12, 26, 1, 2, 3, TimeSpan.FromHours(-2.5));
    DateOnly day = new(2026, 12, 26);
    TimeOnly time = new(13, 14, 15);
    Guid guid = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    string guidText = guid.ToString();
    int? some = 42, none = null;
    decimal? maybe = 9.99m;
    Values.Point? where = new Values.Point(1, 2);
    DayOfWeek dow = DayOfWeek.Friday, noDay = (DayOfWeek)9;
    System.IO.FileShare share = System.IO.FileShare.Read | System.IO.FileShare.Delete;
    Values.Small small = Values.Small.Least;
    Half half = (Half)1.5;
    Int128 big = Int128.MaxValue;
    double notANumber = double.NaN;
    Values.Point point = new(3, 4);
    object boxedPrice = 5.25m, boxedInt = 7, boxedDay = DayOfWeek.Monday, boxedPoint = point;
    object? nothing = null;
    var order = new Values.Order(17, 99.95m) { Note = "first" };
    DayOfWeek[] days = [DayOfWeek.Saturday, DayOfWeek.Sunday];
    DayOfWeek? maybeDay = DayOfWeek.Friday, noDayAtAll = null;
    var visit = new Values.Visit(DayOfWeek.Sunday, Values.Visit.Kind.Long);
    List<int> list = [1, 2, 3];
    var many = new List<int>(Enumerable.Range(0, 200));
    int[] manyInArray = Enumerable.Range(0, 200).ToArray();
    var prices = new Dictionary<string, decimal> { ["gone"] = 1m, ["tea"] = 12.5m, ["a/\"b\""] = 9m };
    prices.Remove("gone");
    var byDay = new Dictionary<DayOfWeek, List<int>> { [DayOfWeek.Friday] = list };
    var byPoint = new Dictionary<Values.Point, string> { [point] = "here" };
    HashSet<string> set = ["x", "y"];
    var empty = new Dictionary<string, int>();
    Values.Reader.ByRef(ref price, in point);
    Console.WriteLine($"{utc}{span}{price}{negative}{local}{offset}{day}{time}{guid}{some}{none}{maybe}{where}{dow}{noDay}{share}{small}{half}{big}{notANumber}{point}{boxedPrice}{boxedInt}{boxedDay}{boxedPoint}{nothing}{order}{days.Length}{guidText}{list.Count}{many.Count}{manyInArray.Length}{prices.Count}{byDay.Count}{byPoint.Count}{set.Count}{empty.Count}{maybeDay}{noDayAtAll}{visit}");   // VALUES_HERE
    foreach (Values.Order each in new Values.Order[] { new(1, 98.6m), new(2, 99m), new(3, 99.4m) })
        Console.WriteLine(each.Total);   // VALUES_EACH
    return;
}

// Types whose authors say how a debugger shows them (DisplaysTest).
if (args is ["displays"])
{
    var ada = new Displays.Person("Ada", 36);
    var parcel = new Displays.Parcel(7, ada, 12.50m);
    var nobodys = new Displays.Parcel(8, null, 1m);
    Displays.Animal cat = new Displays.Cat();
    var hiding = new Displays.Hiding();
    var counted = new Displays.Counted();
    var pairOfInts = new Displays.Pair<int>(1, 2);
    object boxedPair = new Displays.Pair<string>("a", "b");
    Displays.Pair<int>? maybePair = pairOfInts;
    var keyed = new Displays.Keyed<string, int>("k", 9);
    var thrower = new Displays.Thrower();
    var stuck = new Displays.Stuck();
    var anonymous = new { X = 1, Y = "two" };
    var secretive = new Displays.Secretive();
    secretive.Changed += () => { };
    List<Displays.Person> people = [ada, new("Bo", 5)];
    Console.WriteLine($"{ada}{parcel}{nobodys}{cat}{hiding}{counted}{pairOfInts}{boxedPair}{maybePair}{anonymous}{keyed}{thrower}{stuck}{secretive}{people.Count}");   // DISPLAYS_HERE
    int runs = Displays.Counted.Runs;
    Console.WriteLine(runs);   // DISPLAYS_RAN
    return;
}

// Members of members, and a text's methods, in conditions (ChainsTest).
if (args is ["chains"])
{
    var ada = new Chains.Customer("Ada Lovelace", new("Sankt Eriksgatan 1", "Stockholm"), new DateTime(2026, 12, 24));
    Chains.Order[] orders = [new(1, ada), new(2, null), new(3, ada with { Address = null, Since = null }), new(4, ada)];
    foreach (Chains.Order order in orders)
    {
        order.Look();
        GC.KeepAlive(order);   // CHAINS_EACH
    }
    int runs = Chains.Order.Runs;
    try { throw new InvalidOperationException("outer", new ArgumentException("inner cause")); }
    catch (InvalidOperationException) { Console.WriteLine(runs); }
    return;
}

// `names-and-text`: the NamesAndTextTest mode. Methods to find by name: two overloads, one of that name on another type, and a
// local function; with texts, a null and an object among their arguments. Then an exception that is caught.
if (args is ["names-and-text"])
{
    int[,] grid = { { 1, 2, 3 }, { 4, 5, 6 } };
    Array fromFive = Array.CreateInstance(typeof(string), [2, 2], [5, -1]);
    fromFive.SetValue("corner", 6, 0);
    Console.WriteLine(grid.Length + fromFive.Length);   // NAMES_FROM_HERE
    var greeter = new Names.Greeter { Owner = "Ada" };
    greeter.Greet("Bo", null);
    greeter.Greet(3);
    Names.Other.Greet("Cy");
    Shout("Di");
    try { throw new InvalidOperationException("no greeting for Ed"); }
    catch (InvalidOperationException) { }
    return;

    static int Shout(string whom) => whom.Length;
}

// `as-written`: the AsWrittenTest mode, whose marked lines are in Written.cs.
if (args is ["as-written"])
{
    Written.RunAsync().GetAwaiter().GetResult();
    return;
}

// `awaits later` and `awaits done`: the BreakpointStepTest modes for a step over an await. Later: the awaited task is set done only after the
// method has returned its own task here, so the await is not done when it is reached. Done: it is done before the call.
if (args is ["awaits", "later" or "done"])
{
    var asked = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
    if (args[1] == "done") asked.SetResult(4);
    Task<int> answer = Steps.Awaits(asked.Task);   // CALLS_AWAITS_HERE
    asked.TrySetResult(4);
    Console.WriteLine(answer.GetAwaiter().GetResult());
    return;
}

// `steps`: the BreakpointStepTest mode. One method after another to step through, each named for what a step meets there.
// `steps-beside-a-thread`: the same while a second thread runs the first of them all the time.
// `steps-and-a-throw`: the same with a recursion of 8 calls for the 400, and an exception that is thrown two calls down and caught.
// `steps-beside-throwers`: the same while four other threads throw an exception and catch it, all the time: stops of the whole program that
// are told to nobody.
if (args is ["steps" or "steps-beside-a-thread" or "steps-and-a-throw" or "steps-beside-throwers"])
{
    if (args[0] == "steps-beside-a-thread")
        new Thread(() => { while (true) Steps.Branches(3, 1); }) { IsBackground = true, Name = "beside" }.Start();
    for (int thrower = 0; thrower < 4 && args[0] == "steps-beside-throwers"; thrower++)
        new Thread(() => { while (true) Steps.Caught(1); }) { IsBackground = true, Name = "thrower" }.Start();
    for (int n = 1; n <= 100_000; n++)
    {
        int walked = Steps.Branches(3, 2);   // CALLS_BRANCHES_HERE
        int counted = Steps.Countdown(args[0] == "steps-and-a-throw" ? 8 : 400);   // CALLS_COUNTDOWN_HERE
        int caught = args[0] == "steps-and-a-throw" ? Steps.Caught(n) : 0;   // CALLS_CAUGHT_HERE
        int asked = Steps.Asks(n) + Steps.AsksEach(n);   // CALLS_ASKS_HERE
        // time: the program's own, its beat
        Thread.Sleep(20);   // SLEEPS_BETWEEN_STEPS_HERE
        GC.KeepAlive((walked, counted, caught, asked));
    }
    return;
}

// `step-into-a-capture`: a call of a method that begins with code of the compiler's, which has no line: the object that holds the parameter
// for the method's lambda is made before the method's opening brace.
if (args is ["step-into-a-capture"])
{
    for (int n = 1; n <= 100_000; n++)
    {
        int sum = Steps.Captures(n);   // CALLS_CAPTURES_HERE
        // time: the program's own, its beat
        Thread.Sleep(20);
        GC.KeepAlive(sum);
    }
    return;
}

// `step-beside-a-call`: a statement of the main thread's that calls no code of the program's own, and ends only when another thread has
// gone into a method of the program's and come back: the main thread asks for the call, and waits for it.
if (args is ["step-beside-a-call"])
{
    var asked = new SemaphoreSlim(0);
    var called = new SemaphoreSlim(0);
    new Thread(() => { while (true) { asked.Wait(); Steps.Branches(3, 1); called.Release(); } }) { IsBackground = true, Name = "called" }.Start();
    for (int n = 1; n <= 100_000; n++)
    {
        called.Wait(asked.Release() * 0 + Timeout.Infinite);   // ANOTHER_THREAD_CALLS_HERE
        // time: the program's own, its beat
        Thread.Sleep(20);   // AFTER_THE_OTHER_THREADS_CALL
    }
    return;
}

// `step-into-a-late-module <dll>`: a statement that loads another program of the user's, with its source, and calls its entry point. The
// module is not loaded when a step from the statement begins. That program does not return: the step ends in it, and the test ends the run.
if (args is ["step-into-a-late-module", string late])
{
    object?[] none = [Array.Empty<string>()];
    System.Reflection.Assembly.LoadFrom(late).EntryPoint!.Invoke(null, none);   // LOADS_AND_CALLS_HERE
    return;
}

// `say-running`: it says in a line that its own code runs, and goes on to the loop below. A test that attaches waits for the line.
// `say-running <report>`: the same for a test that does not read its output: the loop below makes the report after its first beat.
if (args is ["say-running"])
{
    Console.WriteLine("running");
    Console.Out.Flush();
}

// `step-that-waits <report>`: the UnfinishedStepTest mode for a step that has not ended. The marked call makes the report and never returns.
if (args is ["step-that-waits", string insideReport])
{
    NeverReturns(insideReport);   // NEVER_RETURNS_HERE
    static void NeverReturns(string report)
    {
        File.WriteAllText(report, "inside");
        Thread.Sleep(Timeout.Infinite);
    }
}

// `kill-self`: the TargetExitTest mode for a death the process does not choose. Process.Kill is SIGKILL on POSIX and
// TerminateProcess with exit code -1 on Windows.
if (args is ["kill-self"])
{
    System.Diagnostics.Process.GetCurrentProcess().Kill();   // KILL_HERE
}

// The exit request DrHook sends a launched target after the detach (DebugSession.ExitRequest, ADR-016 6.2, 6.4): SIGTERM
// on Linux and macOS, CTRL+BREAK on Windows, which .NET delivers as SIGQUIT.
PosixSignal exitRequest = OperatingSystem.IsWindows() ? PosixSignal.SIGQUIT : PosixSignal.SIGTERM;

// `report-attached-on-exit-request <report>`: the teardown-order test (finding 110). The target runs the loop below,
// through the line a test stops at, and when the exit request reaches it, records in the report file whether a managed
// debugger was still attached. The handler does not cancel the request, so the process then ends as it would without
// it. A debugger that asks its target to exit only after detaching yields "attached=False"; one that sends the request
// while attached yields "attached=True", or no report when the debugger holds the target stopped so that the handler
// never runs.
PosixSignalRegistration? onExitRequest = null;
if (args is ["report-attached-on-exit-request", string attachedReport])
    onExitRequest = PosixSignalRegistration.Create(exitRequest,
        _ => File.WriteAllText(attachedReport, $"attached={System.Diagnostics.Debugger.IsAttached}\n"));

// `ignore-exit-request <report>`: the left-running test (ADR-016 6.2). The same record, but the handler cancels the
// request, so the target refuses it and runs on through the loop below until something kills it, or the loop ends.
if (args is ["ignore-exit-request", string ignoredReport])
    onExitRequest = PosixSignalRegistration.Create(exitRequest, context =>
    {
        context.Cancel = true;
        File.WriteAllText(ignoredReport, $"attached={System.Diagnostics.Debugger.IsAttached}\n");
    });

var worker = new Worker();
const string alphabet = "abcdefghij";
for (int beat = 1; beat <= 600; beat++)
{
    worker.Compute(beat, "tick");
    worker.Scan(alphabet.AsSpan(0, (beat % 7) + 1));  // span length cycles 2..7 — gates `value.Length > 5`
    if (beat == 1 && args is ["say-running", string runningReport]) File.WriteAllText(runningReport, "running");
    Thread.Sleep(50); // time: the program's own, its beat
}
GC.KeepAlive(onExitRequest);   // the registration lives as long as the loop: a collected one unregisters its handler

sealed class Worker
{
    public long Total;
    public int Scanned;

    public long Compute(int n, string label)
    {
        int doubled = n * 2;
        long contribution = doubled + label.Length;
        var tags = new List<string> { label };  // a generic local — exercises runtime generic type-name rendering
        Total += contribution;   // SNAPSHOT_HERE
        GC.KeepAlive(tags);
        return Total;
    }

    // `value` is a ReadOnlySpan<char> argument — a ref struct. The ADR-013 D3 test arms a conditional
    // breakpoint `value.Length > 5` here: the substrate reads value.Length DIRECTLY from the span's
    // `_length` field (a ref struct cannot be func-eval'd), so the condition evaluates instead of faulting.
    public void Scan(ReadOnlySpan<char> value)
    {
        Scanned += value.Length;   // SPAN_HERE
    }
}

// Eval-surface probe fixture (ADR-012 Q8 (a)): a static factory returning an object + a parameterless instance
// method, so the FOUNDATION func-eval mechanic — call a static method that returns an object, then call an
// INSTANCE method on that result (chaining the raw ICorDebugValue as `this`) — can be validated WITHOUT any
// cooperation in the call itself. This is the building block for driving a target's own framework render APIs.
sealed class EvalProbe
{
    private readonly int _seed;
    public EvalProbe(int seed) => _seed = seed;   // public ctor — NewObject (mechanic 4) constructs new EvalProbe(n)
    public static EvalProbe Create() => new EvalProbe(41);
    public int NextValue() => _seed + 1;   // 42 — the chained static→instance call proof

    // Getter-chain fixture, shaped like the Avalonia capture chain (static getter root → instance getters →
    // terminal value): Origin.Inner.Tag mirrors Application.Current → .ApplicationLifetime → .MainWindow.
    public static EvalProbe Origin => Create();         // static getter → object (seed 41)  ~ Application.Current
    public EvalProbe Inner => new EvalProbe(_seed + 1); // instance getter → object (seed 42) ~ .ApplicationLifetime
    public int Tag => _seed;                            // instance getter → int  (terminal, for the assertion)

    public int AddTo(int x) => _seed + x;               // instance method, this + ONE arg — the Render(window)/Save(path) arity
    public static int LengthOf(string s) => s.Length;   // static + STRING arg — confirms a NewString value (Save's path arg)
    public static int SumPair(Pair p) => p.A + p.B;     // static + VALUE-TYPE arg — the new RenderTargetBitmap(PixelSize) shape
}

// A two-int struct shaped like PixelSize(int width, int height) — mechanic 6: NewObject allocates + constructs it
// via this ctor (value-type construction in one step), then it's passed by value to a call. (CreateValueForType +
// setting its contents was a dead end — the synthetic value exposes only ICorDebugValue2.)
struct Pair
{
    public int A;
    public int B;
    public Pair(int a, int b) { A = a; B = b; }
}

internal static class Steps
{
    public static int Branches(int times, int whose)
    {
        int sum = whose;   // BRANCHES_1
        for (int i = 0; i < times; i++)
        {
            if (i == 1)   // BRANCHES_IF
                sum += 10;   // BRANCHES_THEN
            else
                sum += 1;   // BRANCHES_ELSE
        }
        string text = sum.ToString();   // BRANCHES_TEXT
        return text.Length;   // BRANCHES_RETURN
    }

    // Its first code is the compiler's: the object that holds `start` for the lambda is made before the opening brace.
    public static int Captures(int start)
    {   // CAPTURES_BEGINS
        Func<int, int> add = n => n + start;   // CAPTURES_1
        return add(1);   // CAPTURES_RETURN
    }

    public static int Countdown(int n)
    {
        if (n == 0) return 0;   // COUNTDOWN_IF
        int rest = Countdown(n - 1);   // COUNTDOWN_CALL
        return rest + 1;   // COUNTDOWN_RETURN
    }

    // The exception leaves Throws and Passes, whose finally runs on the way, for the handler here.
    public static int Caught(int n)
    {
        int seen;
        try
        {
            seen = Passes(n);   // CAUGHT_CALL
        }
        catch (InvalidOperationException)
        {
            seen = -1;   // CAUGHT_HANDLER
        }
        return seen;   // CAUGHT_RETURN
    }

    private static int Passes(int n)
    {
        try
        {
            return Throws(n);   // PASSES_CALL
        }
        finally
        {
            GC.KeepAlive(n);   // PASSES_FINALLY
        }
    }

    private static int Throws(int n)
    {
        if (n > 0) throw new InvalidOperationException("thrown on purpose, and caught");   // THROWS_HERE
        return n;
    }

    // A call into a method at whose first statement a breakpoint's condition can ask Asked.N, which is code of the program's own.
    public static int Asks(int n)
    {
        var asked = new Asked(n);
        return Answers(asked);   // ASKS_CALL
    }

    private static int Answers(Asked asked)
    {
        int twice = asked.N * 2;   // ANSWERS_FIRST
        return twice;
    }

    // A lambda of one statement that the library calls three times, and that calls no code of the program's own. A breakpoint's condition
    // there can ask Asked.N.
    public static int AsksEach(int n)
    {
        var asked = new Asked(n);
        int[] numbers = [1, 2, 3];
        return numbers.Count(each =>   // ASKS_EACH_CALL
            each + asked.GetHashCode() != 0);   // ASKS_EACH
    }

    // An await between two statements. The one after it runs at once if the task is done; if not, later and on another thread.
    public static async Task<int> Awaits(Task<int> asked)
    {
        int before = 1;   // AWAITS_FIRST
        int got = await asked;   // AWAITS_AWAIT
        return before + got;   // AWAITS_AFTER
    }
}

internal sealed class Asked(int n)
{
    public int N
    {
        get
        {
            int twice = n + n;   // ASKED_GETTER
            return twice / 2;
        }
    }
}

namespace Names
{
    internal sealed class Greeter
    {
        public string Owner { get; set; } = "";
        public int Greet(string whom, Greeter? instead) => whom.Length;
        public int Greet(int times) => times;
    }

    internal static class Other
    {
        public static int Greet(string whom) => whom.Length;
    }
}

namespace Values
{
    internal readonly record struct Point(int X, int Y);

    internal enum Small : sbyte { Least = -128, One = 1 }

    internal sealed record Order(int Id, decimal Total) { public string? Note { get; set; } }

    internal sealed record Visit(DayOfWeek Day, Visit.Kind Length) { public enum Kind : byte { Short, Long = 200 } public Kind Computed => (Kind)(Length - 200); }

    internal static class Reader
    {
        public static void ByRef(ref decimal price, in Point point) => Console.WriteLine(price + point.X);   // VALUES_BYREF
    }
}

namespace Displays
{
    [System.Diagnostics.DebuggerDisplay("{Name,nq} ({_age})")]
    internal sealed class Person(string name, int age)
    {
        private readonly int _age = age;
        public string Name { get { return name; } }
        public int Age => _age;
    }

    [System.Diagnostics.DebuggerDisplay(@"\{{Id}\} for {To.Name} aged {this.To.Age}: {Price} {Sent} {On} {To}")]
    internal sealed record Parcel(int Id, Person? To, decimal Price) { public bool Sent { get; init; } public DayOfWeek On { get; init; } = DayOfWeek.Friday; }

    [System.Diagnostics.DebuggerDisplay("{Sound} {Legs}")]
    internal abstract class Animal { public virtual string Sound { get; } = "none"; public int Legs { get; } = 4; }
    internal sealed class Cat : Animal { public override string Sound { get; } = "miaow"; }

    // Its own Legs is another member than the one its base's display names.
    internal sealed class Hiding : Animal { public new string Legs = "hidden"; }

    [System.Diagnostics.DebuggerDisplay("{DebuggerText(),nq} {Computed}")]
    internal sealed class Counted
    {
        public static int Runs;
        public int Computed => ++Runs;
        private string DebuggerText() => $"run {++Runs}";
    }

    [System.Diagnostics.DebuggerDisplay("<{First}, {Second}>")]
    internal readonly struct Pair<T>(T first, T second) { public T First { get; } = first; public T Second => second; }

    [System.Diagnostics.DebuggerDisplay("{Text(),nq} {Twice}")]
    internal readonly struct Keyed<TKey, TValue>(TKey key, TValue value)
    {
        private readonly TKey _key = key;
        private readonly TValue _value = value;
        public string Twice => $"{_value}{_value}";
        private string Text() => $"{_key} is {_value}";
    }

    [System.Diagnostics.DebuggerDisplay("{Fails}")]
    internal sealed class Thrower { public string Fails => throw new InvalidOperationException("not now"); }

    [System.Diagnostics.DebuggerDisplay("{Forever()}")]
    internal sealed class Stuck { public int Forever() { while (true) Thread.Sleep(10); } } // time: the program's own, a call that never returns

    internal sealed class Secretive
    {
        [System.Diagnostics.DebuggerBrowsable(System.Diagnostics.DebuggerBrowsableState.Never)] private readonly int _cache = 5;
        [System.Diagnostics.DebuggerBrowsable(System.Diagnostics.DebuggerBrowsableState.Never)] public int Internal { get; } = 6;
        [System.Diagnostics.DebuggerBrowsable(System.Diagnostics.DebuggerBrowsableState.Collapsed)] public int Collapsed { get; } = 7;
        public int Shown { get; } = 8;
        public event Action? Changed;
        public override string ToString() => $"{_cache}{Changed}";
    }
}

static class Chains
{
    internal sealed record Address(string Street, string City);

    internal sealed record Customer(string Name, Address? Address, DateTime? Since);

    internal readonly struct Fresh<T>(T within) { public T Within => Count(within); private static T Count(T it) { Order.Runs++; return it; } }

    internal abstract class Numbered(int id) { public int Id { get; } = id; }

    internal sealed class Order(int id, Customer? customer) : Numbered(id)
    {
        public static int Runs;
        public Customer? Customer { get; } = customer;
        public Order? Itself { get { Runs++; return new Order(Id, Customer); } }   // a new object each time: a chain through it can only follow the value returned
        public Fresh<Order> Wrapped { get { Runs++; return new(this); } }
        public string Broken => throw new FormatException("no");
        public void Look() => GC.KeepAlive(this);   // CHAINS_THIS
    }
}
