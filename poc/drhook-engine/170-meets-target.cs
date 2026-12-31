#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0
#:property PublishAot=false

// The program that probe 170 steps through while something else happens. A comment such as `meets 2` names a place. A line of its output that ends in `marked` tells how many of
// its tasks are marked for the debugger at that moment.

using System.Collections.Concurrent;
using System.Reflection;

switch (args[0])
{
    case "meets": Cases.MeetsAsync(new Work(1), exits: false).GetAwaiter().GetResult(); break;
    case "exits": Cases.MeetsAsync(new Work(1), exits: true).GetAwaiter().GetResult(); break;
    case "crowd": Task.WaitAll(Enumerable.Range(0, 30).Select(i => Cases.CrowdAsync(i, new Work(i))).ToArray()); break;
    case "threads":
        Thread[] threads = Enumerable.Range(0, 30).Select(i => new Thread(() => Cases.OnAThread(i, new Work(i)))).ToArray();
        foreach (Thread thread in threads) thread.Start();
        foreach (Thread thread in threads) thread.Join();
        break;
    case "laps": Cases.LapsAsync().GetAwaiter().GetResult(); break;
}
Cases.Say("at the end");

sealed class Work(int number)
{
    private int _asked;
    public int Number { get { _asked++; return number; } } // to read it runs the program's code
    public int Waited => Task.Run(() => number).Result;     // and this needs a thread of the pool
}

static class Cases
{
    private static readonly ConcurrentBag<Task> _tasks = [];
    private static readonly FieldInfo _flags = typeof(Task).GetField("m_stateFlags", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static int _ticks;

    // To a file too: after a detach nobody reads the program's output.
    public static void Say(string when)
    {
        string line = $"{when}, {_tasks.Count(t => ((int)_flags.GetValue(t)! & 0x10000000) != 0)} marked";
        Console.WriteLine(line);
        File.AppendAllText(Environment.GetEnvironmentVariable("PROBE_170")!, line + "\n");
    }

    private static Task<T> Kept<T>(Task<T> task) { _tasks.Add(task); return task; }

    public static async Task<int> MeetsAsync(Work work, bool exits)
    {
        Task<int> slow = Kept(SlowAsync(1));
        await Task.Delay(150);
        _ticks += work.Number;                              // meets 5
        Say("while it waits");
        if (exits) Environment.Exit(7);
        try { throw new InvalidOperationException("on purpose"); }
        catch (InvalidOperationException) { _ticks++; }
        await Task.Delay(300);
        _ticks += work.Number;                              // meets 6
        Say("after its end");
        try { throw new ArgumentException("on purpose"); }
        catch (ArgumentException) { _ticks++; }
        await Task.Delay(100);
        return await slow;                                  // meets 7
    }

    private static async Task<int> SlowAsync(int x)
    {
        await Task.Delay(1);
        x++;                                                // meets 1
        await Task.Delay(300);                              // meets 2
        x++;                                                // meets 3
        return x;                                           // meets 4
    }                                                       // meets 8

    public static async Task<int> CrowdAsync(int which, Work work)
    {
        int sum = 0;                                        // crowd 1
        for (int i = 0; i < 4; i++)                         // crowd 2
        {                                                   // crowd 3
            await Task.Delay(Random.Shared.Next(1, 15));    // crowd 4
            sum += work.Number;                             // crowd 5
        }                                                   // crowd 6
        return sum + which;                                 // crowd 7
    }

    // The same with a thread for each.
    public static int OnAThread(int which, Work work)
    {
        int sum = 0;                                        // threads 1
        for (int i = 0; i < 4; i++)                         // threads 2
        {                                                   // threads 3
            Thread.Sleep(Random.Shared.Next(1, 15));        // threads 4
            sum += work.Number;                             // threads 5
        }                                                   // threads 6
        return sum + which;                                 // threads 7
    }

    public static async Task<int> LapsAsync()
    {
        int sum = 0;
        while (sum < 300)                                   // laps 1
        {                                                   // laps 2
            await Task.Yield();                             // laps 3
            sum++;                                          // laps 4
        }                                                   // laps 5
        return sum;                                         // laps 6
    }
}
