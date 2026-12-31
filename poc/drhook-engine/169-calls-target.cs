#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0
#:property PublishAot=false

// The program that probe 169 steps through. Its argument picks a case. A comment such as `later 2` names a place in that case.

using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;

switch (args[0])
{
    case "tail": Cases.TailAsync().GetAwaiter().GetResult(); break; // tail 9
    case "fails": Cases.FailsAsync().GetAwaiter().GetResult(); break;
    case "fails-sync": Cases.FailsSync(); break;
    case "all": Cases.AllAsync().GetAwaiter().GetResult(); break;
    case "later": Cases.LaterAsync().GetAwaiter().GetResult(); break;
    case "forgotten": Cases.Forgotten(); break;
    case "context": OneThread.Run(Cases.ContextAsync); break;
    case "recursive": Cases.DownAsync(3).GetAwaiter().GetResult(); break;
    case "collected": Task.WaitAll(Enumerable.Range(0, 8).Select(i => { _ = new byte[8000]; return Cases.CollectedAsync(i); }).ToArray()); break;
    case "lambda": Cases.LambdaAsync().GetAwaiter().GetResult(); break;
    case "generic": Cases.GenericAsync().GetAwaiter().GetResult(); break;
    case "two": Cases.TwoAsync().GetAwaiter().GetResult(); break;
    case "finally": Cases.FinallyAsync().GetAwaiter().GetResult(); break;
    case "run": Cases.RunAsync().GetAwaiter().GetResult(); break;
    case "void": Cases.StartsVoid(); break;
    case "custom": Cases.CustomAsync().GetAwaiter().GetResult(); break;
    case "producer": Cases.ConsumerAsync().GetAwaiter().GetResult(); break;
    case "pooled": Cases.AwaitsPooledAsync().GetAwaiter().GetResult(); break;
    case "using": Cases.UsingAsync().GetAwaiter().GetResult(); break;
    case "race": Cases.TakesAtOnceAsync().GetAwaiter().GetResult(); break;
    case "run-fails": Cases.RunFailsAsync().GetAwaiter().GetResult(); break;
    case "run-race": Cases.RunAtOnceAsync().GetAwaiter().GetResult(); break;
    case "limit": Cases.WithLimitAsync().GetAwaiter().GetResult(); break;
    case "limit-fails": Cases.LimitFailsAsync().GetAwaiter().GetResult(); break;
    case "limit-over": Cases.LimitOverAsync().GetAwaiter().GetResult(); break;
    case "continued": Cases.Continued(); break;
    case "listed": Cases.ListedAsync().GetAwaiter().GetResult(); break;
    case "stream": new StreamReader(new Slow()).ReadToEndAsync().GetAwaiter().GetResult(); break; // stream 8
    case "signal": Cases.SignalsAsync().GetAwaiter().GetResult(); break;
    case "value": Cases.AwaitsValueAsync().GetAwaiter().GetResult(); break;
    case "any": Cases.AnyAsync().GetAwaiter().GetResult(); break;
    case "closes": Cases.ClosesAsync().GetAwaiter().GetResult(); break;
    case "each": Cases.EachAsync().GetAwaiter().GetResult(); break;
    case "crowd": Task.WaitAll(Enumerable.Range(0, 100).Select(Cases.CrowdAsync).ToArray()); break;
}
// What a step may have left in the program: a task that is still marked for the debugger.
FieldInfo flags = typeof(Task).GetField("m_stateFlags", BindingFlags.Instance | BindingFlags.NonPublic)!;
Console.WriteLine($"done, {Cases.Tasks.Count(t => ((int)flags.GetValue(t)! & 0x10000000) != 0)} of {Cases.Tasks.Count} tasks marked");

static class Cases
{
    public static readonly ConcurrentBag<Task> Tasks = [];

    private static Task<T> Kept<T>(Task<T> task) { Tasks.Add(task); return task; }

    public static async Task<int> TailAsync()
    {
        int a = await Kept(PartAsync(1));                   // tail 1
        return a;                                           // tail 2
    }                                                       // tail 7

    private static async Task<int> PartAsync(int x)
    {
        await Task.Delay(20);                               // tail 3
        x++;                                                // tail 4
        return x;                                           // tail 5
    }                                                       // tail 6

    public static async Task<int> FailsAsync()
    {
        try
        {
            return await Kept(ThrowsAsync(1));              // fails 1
        }
        catch (InvalidOperationException)                   // fails 2
        {                                                   // fails 3
            return 0;                                       // fails 4
        }
    }

    private static async Task<int> ThrowsAsync(int x)
    {
        await Task.Delay(20);
        if (x > 0)                                          // fails 5
            throw new InvalidOperationException("on purpose"); // fails 6
        return x;
    }

    // The same without async: what a step does there is what one expects of the other.
    public static int FailsSync()
    {
        try
        {
            return Throws(1);                               // fails-sync 1
        }
        catch (InvalidOperationException)                   // fails-sync 2
        {                                                   // fails-sync 3
            return 0;                                       // fails-sync 4
        }
    }

    private static int Throws(int x)
    {
        if (x > 0)                                          // fails-sync 5
            throw new InvalidOperationException("on purpose"); // fails-sync 6
        return x;
    }

    public static async Task<int> AllAsync()
    {
        int[] both = await Task.WhenAll(Kept(HalfAsync(1)), Kept(HalfAsync(2))); // all 1
        return both[0] + both[1];                           // all 2
    }

    private static async Task<int> HalfAsync(int x)
    {
        await Task.Delay(40 * x);
        x++;                                                // all 3
        return x;                                           // all 4
    }                                                       // all 5

    public static async Task<int> LaterAsync()
    {
        Task<int> started = Kept(SlowAsync(1));             // later 1
        int b = 2;                                          // later 2
        b += await started;                                 // later 3
        return b;                                           // later 4
    }

    private static async Task<int> SlowAsync(int x)
    {
        x++;                                                // later 5
        await Task.Delay(20);                               // later 6
        return x;                                           // later 7
    }                                                       // later 8

    // Nobody waits for the call. The pool's threads have other work of the program's to do afterwards.
    public static void Forgotten()
    {
        _ = Kept(AloneAsync(1));
        Thread.Sleep(100);
        for (int i = 0; i < 20; i++) Task.Run(() => Interlocked.Increment(ref _ticks)).Wait();
    }

    private static int _ticks;

    private static async Task<int> AloneAsync(int x)
    {
        await Task.Delay(20);
        x++;                                                // forgotten 1
        return x;                                           // forgotten 2
    }                                                       // forgotten 3

    public static async Task<int> ContextAsync()
    {
        int a = await Kept(PostedAsync(1));                 // context 1
        return a;                                           // context 2
    }

    private static async Task<int> PostedAsync(int x)
    {
        x++;                                                // context 3
        await Task.Delay(20);                               // context 4
        x++;                                                // context 5
        return x;                                           // context 6
    }                                                       // context 7

    public static async Task<int> DownAsync(int which)
    {
        await Task.Delay(5);                                // recursive 1
        if (which == 0)                                     // recursive 2
            return 0;                                       // recursive 3
        int below = await Kept(DownAsync(which - 1));       // recursive 4
        return below + 1;                                   // recursive 5
    }                                                       // recursive 6

    public static async Task<int> CollectedAsync(int which)
    {
        int a = 1;                                          // collected 1
        await MovesAsync();                                 // collected 2
        a++;                                                // collected 3
        return a + which;                                   // collected 4
    }

    private static async Task MovesAsync()
    {
        await Task.Delay(30);
        for (int i = 0; i < 3; i++) GC.Collect(i, GCCollectionMode.Forced, blocking: true, compacting: true);
        await Task.Yield();
    }

    public static async Task<int> LambdaAsync()
    {
        int limit = 2;
        Func<int, Task<int>> add = async n =>
        {                                                   // lambda 2
            await Task.Delay(10);                           // lambda 3
            return n + limit;                               // lambda 4
        };                                                  // lambda 5
        Func<int, Task<int>> twice = async n => 2 *
            await add(n);                                   // lambda 8
        int sum = await Kept(add(1));                       // lambda 6
        sum += await Kept(twice(1));                        // lambda 7
        return sum;                                         // lambda 9
    }

    public static async Task<int> GenericAsync()
    {
        string a = await Kept(EchoAsync("a"));              // generic 1
        int b = await Kept(EchoAsync(2));                   // generic 2
        return a.Length + b;                                // generic 3
    }

    private static async Task<T> EchoAsync<T>(T value)
    {
        await Task.Delay(10);                               // generic 4
        return value;                                       // generic 5
    }                                                       // generic 6

    public static async Task<int> TwoAsync()
    {
        int a = 1;                                          // two 1
        a += await Kept(PairAsync(1)) + await Kept(PairAsync(2)); // two 2
        return a;                                           // two 3
    }

    private static async Task<int> PairAsync(int x)
    {
        await Task.Delay(10);
        return x;                                           // two 4
    }                                                       // two 5

    public static async Task<int> FinallyAsync()
    {
        int a = 1;
        try
        {
            await Task.Delay(10);                           // finally 1
            a++;                                            // finally 2
        }                                                   // finally 3
        finally
        {                                                   // finally 4
            await Task.Delay(10);                           // finally 5
            a++;                                            // finally 6
        }                                                   // finally 7
        return a;                                           // finally 8
    }

    public static async Task<int> RunAsync()
    {
        int a = await Task.Run(async () =>                  // run 1
        {                                                   // run 2
            await Task.Delay(10);                           // run 3
            return 1;                                       // run 4
        });                                                 // run 5
        return a;                                           // run 6
    }

    public static void StartsVoid()
    {
        Rings();
        Thread.Sleep(100);
        for (int i = 0; i < 20; i++) Task.Run(() => Interlocked.Increment(ref _ticks)).Wait();
    }

    private static async void Rings()
    {
        int a = 1;                                          // void 1
        await Task.Delay(20);                               // void 2
        a++;                                                // void 3
        _ticks = a;                                         // void 4
    }                                                       // void 5

    public static async Task<int> CustomAsync()
    {
        int a = 1;                                          // custom 1
        a += await new Bell();                              // custom 2
        return a;                                           // custom 3
    }

    public static async Task<int> ConsumerAsync()
    {
        int sum = 0;
        await foreach (int n in NumbersAsync())             // producer 6
            sum += n;                                       // producer 7
        return sum;                                         // producer 8
    }

    private static async IAsyncEnumerable<int> NumbersAsync()
    {
        await Task.Delay(5);                                // producer 1
        yield return 1;                                     // producer 2
        await Task.Delay(5);                                // producer 3
        yield return 2;                                     // producer 4
    }                                                       // producer 5

    public static async Task<int> AwaitsPooledAsync()
    {
        int a = await PooledAsync(1);                       // pooled 1
        return a;                                           // pooled 2
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private static async ValueTask<int> PooledAsync(int x)
    {
        x++;                                                // pooled 3
        await Task.Delay(10);                               // pooled 4
        return x;                                           // pooled 5
    }                                                       // pooled 6

    public static async Task<int> UsingAsync()
    {
        int a = 1;
        await using (new Closing())
        {                                                   // using 1
            a++;                                            // using 2
        }                                                   // using 3
        return a;                                           // using 4
    }

    // The iterator goes on at once on another thread, before its consumer has come to wait.
    public static async Task<int> TakesAtOnceAsync()
    {
        int sum = 0;
        await foreach (int n in AtOnceAsync())              // race 5
            sum += n;                                       // race 6
        return sum;
    }

    private static async IAsyncEnumerable<int> AtOnceAsync()
    {
        await Task.Yield();                                 // race 1
        int a = 1;                                          // race 2
        yield return a;                                     // race 3
    }                                                       // race 4

    public static async Task<int> RunFailsAsync()
    {
        try
        {
            return await Task.Run(async () =>               // run-fails 1
            {
                int a = 1;
                await Task.Delay(10);
                if (a > 0)
                    throw new InvalidOperationException("on purpose"); // run-fails 2
                return a;
            });
        }
        catch (InvalidOperationException)                   // run-fails 3
        {                                                   // run-fails 4
            return 0;                                       // run-fails 5
        }
    }

    public static async Task<int> RunAtOnceAsync()
    {
        return await Task.Run(async () =>                   // run-race 1
        {
            await Task.Yield();                             // run-race 2
            return 1;                                       // run-race 3
        });                                                 // run-race 4
    }

    public static async Task<int> WithLimitAsync()
    {
        int a = await Kept(LimitedAsync(1)).WaitAsync(TimeSpan.FromMinutes(1)); // limit 1
        return a;                                           // limit 2
    }

    private static async Task<int> LimitedAsync(int x)
    {
        await Task.Delay(10);
        return x;                                           // limit 3
    }                                                       // limit 4

    public static async Task<int> LimitFailsAsync()
    {
        try
        {
            return await Kept(LimitedFailsAsync(1)).WaitAsync(TimeSpan.FromMinutes(1)); // limit-fails 1
        }
        catch (InvalidOperationException)                   // limit-fails 2
        {                                                   // limit-fails 3
            return 0;                                       // limit-fails 4
        }
    }

    private static async Task<int> LimitedFailsAsync(int x)
    {
        await Task.Delay(10);
        if (x > 0)
            throw new InvalidOperationException("on purpose"); // limit-fails 5
        return x;
    }

    // Whoever waits gives up before the call has ended.
    public static async Task<int> LimitOverAsync()
    {
        Task<int> late = Kept(LateAsync(1));
        try
        {
            await late.WaitAsync(TimeSpan.FromMilliseconds(30));
        }
        catch (TimeoutException)
        {
            _ticks++;                                       // limit-over 5
        }
        return await late;                                  // limit-over 6
    }

    private static async Task<int> LateAsync(int x)
    {
        x++;                                                // limit-over 1
        await Task.Delay(300);                              // limit-over 2
        x++;                                                // limit-over 3
        return x;                                           // limit-over 4
    }                                                       // limit-over 7

    public static void Continued()
    {
        Kept(BeforeAsync(1)).ContinueWith(t =>
        {                                                   // continued 3
            _ticks = t.Result;                              // continued 4
        }).Wait();
    }

    private static async Task<int> BeforeAsync(int x)
    {
        await Task.Delay(10);
        return x;                                           // continued 1
    }                                                       // continued 2

    // The framework takes the values.
    public static async Task<int> ListedAsync()
    {
        List<int> all = await ListsAsync().ToListAsync();   // listed 5
        return all.Count;                                   // listed 6
    }

    private static async IAsyncEnumerable<int> ListsAsync()
    {
        await Task.Delay(5);                                // listed 1
        yield return 1;                                     // listed 2
        yield return 2;                                     // listed 3
        await Task.Delay(5);                                // listed 7
        yield return 3;                                     // listed 8
    }                                                       // listed 4

    public static async Task<int> SignalsAsync()
    {
        var signal = new TaskCompletionSource<int>();
        Task<int> waits = Kept(WaitsForAsync(signal.Task));
        signal.SetResult(1);                                // signal 1
        return await waits;                                 // signal 5
    }

    private static async Task<int> WaitsForAsync(Task<int> signal)
    {
        int a = await signal;                               // signal 2
        return a;                                           // signal 3
    }                                                       // signal 4

    public static async Task<int> AwaitsValueAsync()
    {
        int a = await ValueAsync(1);                        // value 1
        return a;                                           // value 2
    }

    private static async ValueTask<int> ValueAsync(int x)
    {
        await Task.Delay(10);                               // value 3
        return x;                                           // value 4
    }                                                       // value 5

    public static async Task<int> AnyAsync()
    {
        Task<int> first = Kept(FirstAsync(1));
        await Task.WhenAny(first, Task.Delay(60_000));      // any 1
        return await first;                                 // any 2
    }

    private static async Task<int> FirstAsync(int x)
    {
        await Task.Delay(10);
        return x;                                           // any 3
    }                                                       // any 4

    // The consumer leaves the loop, and the iterator's finally runs.
    public static async Task<int> ClosesAsync()
    {
        await foreach (int n in GuardedAsync())             // closes 5
            if (n > 0)
                break;                                      // closes 6
        return 1;                                           // closes 7
    }

    private static async IAsyncEnumerable<int> GuardedAsync()
    {
        try
        {
            yield return 1;                                 // closes 1
        }
        finally
        {                                                   // closes 2
            await Task.Delay(10);                           // closes 3
        }                                                   // closes 4
    }                                                       // closes 8

    public static async Task<int> EachAsync()
    {
        await Parallel.ForEachAsync(Enumerable.Range(0, 3), new ParallelOptions { MaxDegreeOfParallelism = 1 }, async (which, _) => // each 4
        {                                                   // each 6
            await Task.Delay(5);                            // each 1
            Interlocked.Increment(ref _ticks);              // each 2
        });                                                 // each 3
        return _ticks;                                      // each 5
    }

    public static async Task<int> CrowdAsync(int which)
    {
        int sum = 0;                                        // crowd 1
        for (int i = 0; i < 3; i++)                         // crowd 2
            await Task.Delay(Random.Shared.Next(1, 20));    // crowd 3
        return sum + which;                                 // crowd 4
    }
}

// The framework reads from it.
sealed class Slow : MemoryStream
{
    private int _reads;

    public override async ValueTask<int> ReadAsync(Memory<byte> into, CancellationToken token = default)
    {                                                       // stream 7
        await Task.Delay(5, token);                         // stream 1
        if (++_reads > 1)                                   // stream 2
            return 0;                                       // stream 3
        into.Span[0] = 65;                                  // stream 4
        return 1;                                           // stream 5
    }                                                       // stream 6
}

// Something to await that is no task.
sealed class Bell : INotifyCompletion
{
    public Bell GetAwaiter() => this;
    public bool IsCompleted => false;
    public void OnCompleted(Action goOn) => new Thread(() => { Thread.Sleep(20); goOn(); }).Start();
    public int GetResult() => 1;
}

sealed class Closing : IAsyncDisposable
{
    public async ValueTask DisposeAsync() => await Task.Delay(10);
}

// One thread that runs what is posted to it, as a window's does.
sealed class OneThread : SynchronizationContext
{
    private readonly BlockingCollection<(SendOrPostCallback Run, object? With)> _posted = [];

    public override void Post(SendOrPostCallback run, object? with) => _posted.Add((run, with));

    public static void Run<T>(Func<Task<T>> work)
    {
        var context = new OneThread();
        SetSynchronizationContext(context);
        Task<T> all = work();
        all.ContinueWith(_ => context._posted.CompleteAdding(), TaskScheduler.Default);
        foreach ((SendOrPostCallback run, object? with) in context._posted.GetConsumingEnumerable())
            run(with);
        all.GetAwaiter().GetResult();
    }
}
