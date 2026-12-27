#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0
#:property PublishAot=false

// The program that probe 168 steps through. Its argument picks a case. A comment such as `yields 2` names a place in that case: the probe says from which place to which a step goes.

switch (args[0])
{
    case "completed": Cases.CompletedAsync().GetAwaiter().GetResult(); break;
    case "yields": Cases.YieldsAsync().GetAwaiter().GetResult(); break;
    case "loop": Cases.LoopAsync().GetAwaiter().GetResult(); break;
    case "beside": Task.WaitAll(Enumerable.Range(0, 8).Select(i => Cases.BesideAsync(i)).ToArray()); break;
    case "into": Cases.CallsAsync().GetAwaiter().GetResult(); break;
    case "value": Cases.ValueAsync().AsTask().GetAwaiter().GetResult(); break;
    case "iterator": Cases.Sums(); break;
    case "stream": Cases.StreamAsync().GetAwaiter().GetResult(); break;
    case "lambda": Cases.Lambdas([1, 2, 3]); break;
    case "throws": Cases.Throws(); break;
    case "throws-async": Cases.ThrowsAsync().GetAwaiter().GetResult(); break;
}

static class Cases
{
    // Every task is complete when it is awaited: the method runs to its end on one thread.
    public static async Task<int> CompletedAsync()
    {
        int a = 1;                                          // completed 1
        await Task.CompletedTask;                           // completed 2
        a++;                                                // completed 3
        return a;                                           // completed 4
    }

    // No task is complete when it is awaited: the method returns at each await, and goes on later, on another thread or the same.
    public static async Task<int> YieldsAsync()
    {
        int a = 1;                                          // yields 1
        await Task.Yield();                                 // yields 2
        a++;                                                // yields 3
        await Task.Delay(20);                               // yields 4
        a++;                                                // yields 5
        return a;                                           // yields 6
    }

    public static async Task<int> LoopAsync()
    {
        int sum = 0;                                        // loop 1
        while (sum < 2)                                     // loop 2
        {                                                   // loop 3
            await Task.Delay(5);                            // loop 4
            sum++;                                          // loop 5
        }                                                   // loop 6
        return sum;                                         // loop 7
    }

    // Eight of them run at once, and the first to arrive waits longest: a step stays with its own.
    public static async Task<int> BesideAsync(int which)
    {
        await Task.Delay(100);
        int mine = which;                                   // beside 1
        await Task.Delay(Interlocked.Increment(ref _arrived) == 1 ? 300 : 30); // beside 2
        mine += which;                                      // beside 3
        return mine;                                        // beside 4
    }

    private static int _arrived;

    public static async ValueTask<int> ValueAsync()
    {
        int a = 1;                                          // value 1
        await Task.Delay(20).ConfigureAwait(false);         // value 2
        a++;                                                // value 3
        return a;                                           // value 4
    }

    public static async Task<int> CallsAsync()
    {
        int a = 1;
        a += await InnerAsync(a);                           // into 1
        a++;                                                // into 2
        return a;
    }

    private static async Task<int> InnerAsync(int x)
    {                                                       // into 3
        x++;                                                // into 4
        await Task.Delay(20);                               // into 8
        x++;                                                // into 5
        return x;                                           // into 6
    }                                                       // into 7

    public static int Sums()
    {
        int sum = 0;
        foreach (int n in Numbers())                        // iterator 1
            sum += n;                                       // iterator 2
        return sum;                                         // iterator 3
    }

    private static IEnumerable<int> Numbers()
    {
        int one = 1;                                        // iterator 4
        yield return one;                                   // iterator 5
        yield return one + 1;                               // iterator 6
    }

    public static async Task<int> StreamAsync()
    {
        int sum = 0;                                        // stream 1
        await foreach (int n in NumbersAsync())             // stream 2
            sum += n;                                       // stream 3
        return sum;                                         // stream 4
    }

    private static async IAsyncEnumerable<int> NumbersAsync()
    {
        await Task.Delay(5);
        yield return 1;                                     // stream 5
    }

    public static int Lambdas(int[] numbers)
    {
        int limit = 2;                                      // lambda 1
        Func<int, bool> over = n =>                         // lambda 2
            n > limit;                                      // lambda 3
        bool one = over(3);                                 // lambda 4
        int count = numbers.Count(n =>                      // lambda 5
            n > limit);                                     // lambda 6
        return one ? count : 0;                             // lambda 7
    }

    public static int Throws()
    {
        int a = 1;
        try
        {
            a += Fails(a);                                  // throws 1
            a++;
        }
        catch (InvalidOperationException)                   // throws 2
        {                                                   // throws 3
            a = 0;                                          // throws 4
        }
        return a;                                           // throws 5
    }

    private static int Fails(int x) => x > 0 ? throw new InvalidOperationException("on purpose") : x;

    public static async Task<int> ThrowsAsync()
    {
        int a = 1;
        try
        {
            a += await FailsAsync(a);                       // throws-async 1
            a++;
        }
        catch (InvalidOperationException)                   // throws-async 2
        {                                                   // throws-async 3
            a = 0;                                          // throws-async 4
        }
        return a;                                           // throws-async 5
    }

    private static async Task<int> FailsAsync(int x)
    {
        await Task.Delay(20);
        return x > 0 ? throw new InvalidOperationException("on purpose") : x;
    }
}
