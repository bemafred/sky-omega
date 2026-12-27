#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0
#:property PublishAot=false

// The program that probe 167 debugs. Its first argument picks a case. It counts for itself how often the marked statement ran, and writes the number to the file
// that the second argument names.

using System.Runtime.CompilerServices;

switch (args[0])
{
    // A statement that a Release build leaves no place for: the value is on the evaluation stack when `return` begins.
    case "return":
        for (int i = 0; i < 3; i++) Work.Kept += Work.Return(i);
        break;
    // The same, in a method that has run before the breakpoint is set.
    case "return-later":
        Work.Kept += Work.Return(7);
        Work.Ran = 0;
        Work.Ready();
        for (int i = 0; i < 3; i++) Work.Kept += Work.Return(i);
        break;
    // A small method, called from one that becomes hot: the runtime compiles the caller again, with the small one's code in it.
    case "small":
        for (int i = 0; i < 120; i++) { Work.Kept += Work.CallsSmall(20); Thread.Sleep(5); }
        break;
    // The same, hot before the breakpoint is set.
    case "small-later":
        for (int i = 0; i < 120; i++) { Work.Kept += Work.CallsSmall(20); Thread.Sleep(5); }
        Work.Ran = 0;
        Work.Ready();
        for (int i = 0; i < 10; i++) Work.Kept += Work.CallsSmall(20);
        break;
    // A method of its own that becomes hot: compiled again, and never part of another.
    case "hot":
        for (int i = 0; i < 400; i++) { Work.Kept += Work.Hot(i); Thread.Sleep(1); }
        break;
    // A statement whose value nobody uses. The first code compiled has it, and the optimized code has not.
    case "unused":
        for (int i = 0; i < 400; i++) { Work.Kept += Work.Unused(i); Thread.Sleep(1); }
        break;
    // The same, hot before the breakpoint is set.
    case "unused-later":
        for (int i = 0; i < 400; i++) { Work.Kept += Work.Unused(i); Thread.Sleep(1); }
        Work.Ran = 0;
        Work.Ready();
        for (int i = 0; i < 50; i++) Work.Kept += Work.Unused(i);
        break;
    // One long call: the runtime exchanges the running method for an optimized one in the middle of its loop.
    case "loop":
        Work.Kept += Work.Loop(60_000);
        break;
}
GC.KeepAlive(Work.Kept);
File.WriteAllText(args[1], Work.Ran.ToString());

static class Work
{
    public static int Ran;
    public static long Kept;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Ready() => Kept++;                                     // READY

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Return(int x)
    {
        Ran++;
        int y = x + 1;
        return y;                                                             // RETURN
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static long CallsSmall(int times)
    {
        long sum = 0;
        for (int i = 0; i < times; i++) sum += Small(i);
        return sum;
    }

    static int Small(int x)
    {
        Ran++;                                                                // SMALL
        return x * 3;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static long Hot(int x)
    {
        long sum = x;
        for (int i = 0; i < 4; i++) sum += i * x;
        Ran++;                                                                // HOT
        return sum + Ran;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static long Unused(int x)
    {
        Ran++;
        long sum = x;
        for (int i = 0; i < 4; i++) sum += i * x;
        int half = Half(x);                                                   // UNUSED
        return sum + Ran;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int Half(int x) => x / 2;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static long Loop(int times)
    {
        long sum = 0;
        for (int i = 0; i < times; i++)
        {
            sum += i ^ sum;
            if (i % 200 == 0)
                Ran++;                                                        // LOOP
        }
        return sum;
    }
}
