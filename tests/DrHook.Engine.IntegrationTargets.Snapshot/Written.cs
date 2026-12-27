// Variables as their author writes them, for AsWrittenTest (finding 173). Compiled into the snapshot target and into the optimized one.
//
// A line marked SEE says which variables its author has there when it is first reached: every one that is in scope, by the name it is written with, and some
// with their values; ^ before one that belongs to the method around, of which a lambda has those that are used in one. The compiler keeps most of them in
// fields of classes it makes, under names of its own.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DrHook.Engine.IntegrationTargets;

internal static class Written
{
    public static async Task RunAsync()
    {
        var shop = new Shop("Ada's");
        int sold = await shop.SellAsync(2, "tea");
        Shop.Over([1, 5, 9], 2);                                                   // SEE shop sold=11
        shop.Sum([1, 2]);
        shop.Evens(4).ToList();
        await foreach (int one in shop.CountAsync(2)) GC.KeepAlive(one);
        await Shop.LaterAsync(5);
        await shop.SoonAsync(5);
        shop.Local(1);
        Shop.Query([1, 2]);
        Shop.Shadow(1);
        await Shop.CatchAsync("tea");
        await new Box<string>("x").GetAsync(4);
        await new Pair(3).AAsync();
        await Shop.TwoAsync(1);
        Shop.Two(1);
        Shop.Deep(1);
        Shop.Upto(3).ToList();
        new Box<int>(2).Pairs([1, 2]);
        await Shop.InsideAsync(1);
    }
}

internal sealed class Shop(string name)
{
    private int _sold;

    public async Task<int> SellAsync(int count, string what)
    {
        int before = _sold;
        for (int i = 0; i < count; i++)
        {
            await Task.Yield();
            _sold += i;                                                    // SEE this count=2 what="tea" before=0 i=0
        }
        for (int i = 10; i < 11; i++)
        {
            await Task.Yield();
            _sold += i;                                                    // SEE this count=2 what="tea" before=0 i=10
        }
        await Task.Yield();
        return what.Length > before ? _sold : name.Length;                 // SEE this count=2 what="tea" before=0
    }

    public static int Over(int[] numbers, int limit)
    {
        int first = numbers.Count(n =>
            n > limit);                                                    // SEE n=1 ^limit=2
        limit = 6;
        int second = numbers.Count(n => n > limit);
        return first * 10 + second;                                        // SEE numbers limit=6 first=2 second=1
    }

    public int Sum(int[] numbers)
    {
        int limit = 1, sum = 0;
        foreach (int number in numbers)
        {
            int twice = number * 2;
            Action add = () =>
            {
                int before = sum;
                if (before + twice > limit) sum += twice + _sold;          // SEE this ^limit=1 ^sum=0 ^twice=2 before=0
            };
            add();                                                         // SEE this numbers limit=1 sum=0 number=1 twice=2 add
        }
        return sum;                                                        // SEE this numbers limit=1 sum=28
    }

    public IEnumerable<int> Evens(int upTo)
    {
        for (int i = 0; i < upTo; i += 2)
            yield return i + _sold;                                        // SEE this upTo=4 i=0
    }

    public async IAsyncEnumerable<int> CountAsync(int upTo)
    {
        for (int i = 1; i <= upTo; i++)
        {
            await Task.Yield();
            yield return i + _sold;                                        // SEE this upTo=2 i=1
        }
    }

    public static async Task<int> LaterAsync(int start)
    {
        Func<int, Task<int>> later = async x =>
        {
            await Task.Yield();
            int y = x + start;
            return y;                                                      // SEE x=1 ^start=5 y=6
        };
        return await later(1);                                             // SEE start=5 later
    }

    public Task<int> SoonAsync(int start) => Task.Run(async () =>
    {
        await Task.Yield();
        return start + _sold;                                              // SEE this ^start=5
    });

    public int Local(int a)
    {
        int b = 2;
        int Add(int c)
        {
            int d = a + b + c + _sold;
            return d;                                                      // SEE this ^a=1 ^b=2 c=3 d=17
        }
        return Add(3);                                                     // SEE this a=1 b=2
    }

    public static int Query(int[] numbers) =>
        (from n in numbers
         let square = n * n
         where square > 1                                                  // SEE ^n=1 ^square=1
         select square + n).Sum();

    public static int Shadow(int limit)
    {
        Func<int, int> outer = n =>
        {
            Func<int, int> inner = static limit =>
                limit + 1;                                                 // SEE limit=7
            return inner(n) + limit;                                       // SEE n=7 ^limit=1 inner
        };
        return outer(7);                                                   // SEE limit=1 outer
    }

    public static async Task<string> CatchAsync(object o)
    {
        try
        {
            await Task.Yield();
            if (o is string { Length: > 2 } text) throw new InvalidOperationException(text);
            return "no";
        }
        catch (InvalidOperationException e)
        {
            await Task.Yield();
            return e.Message + o;                                          // SEE o="tea" e
        }
    }

    // Two blocks, each with an `a` of its own that a lambda shares, in one state machine: the first one's is still there while the second runs.
    public static async Task<int> TwoAsync(int start)
    {
        int sum = 0;
        start += 1;
        {
            int a = 10;
            Func<int> get = () => a + start;
            await Task.Yield();
            sum += get();                                                  // SEE start=2 sum=0 a=10 get
        }
        {
            int a = 20;
            Func<int> get = () => a + sum;
            await Task.Yield();
            sum += get();                                                  // SEE start=2 sum=12 a=20 get
        }
        start = 5;
        await Task.Yield();
        return sum + start;                                                // SEE start=5 sum=44
    }

    public static int Two(int start)
    {
        int sum = 0;
        {
            int a = 10;
            Func<int> get = () => a + start;
            sum += get();                                                  // SEE start=1 sum=0 a=10 get
        }
        {
            int a = 20;
            Func<int> get = () => a + sum;
            sum += get();                                                  // SEE start=1 sum=11 a=20 get
        }
        return sum;                                                        // SEE start=1 sum=42
    }

    // A closure that holds the one around it, and a lambda that makes one of its own.
    public static int Deep(int a)
    {
        int total = 0;
        for (int i = 5; i < 6; i++)
        {
            int b = i;
            Func<int, int> outer = c =>
            {
                int d = c + b;
                Func<int, int> inner = e =>
                {
                    int f = a + b + c + d + e;
                    return f;                                              // SEE ^a=1 ^b=5 ^c=2 ^d=7 e=3 f=18
                };
                return inner(3) + a;                                       // SEE ^a=1 ^b=5 c=2 d=7 inner
            };
            total += outer(2);                                             // SEE a=1 total=0 i=5 b=5 outer
        }
        return total;                                                      // SEE a=1 total=19
    }

    public static IEnumerable<int> Upto(int last)
    {
        for (int i = 1; i <= last; i++)
        {
            int at = i;
            Func<int> twice = () => at * 2 + last;
            yield return twice();                                          // SEE last=3 i=1 at=1 twice
        }
    }

    public static async Task<int> InsideAsync(int a)
    {
        int b = a + 1;
        async Task<int> AddAsync(int c)
        {
            await Task.Yield();
            return a + b + c;                                              // SEE ^a=1 ^b=2 c=3
        }
        int Twice(int c) =>
            c * 2 + b;                                                     // SEE c=4 ^a=1 ^b=2
        return await AddAsync(3) + Twice(4);                               // SEE a=1 b=2
    }
}

internal sealed class Box<T>(T held)
{
    public async Task<T> GetAsync<U>(U other)
    {
        T mine = held;
        await Task.Yield();
        GC.KeepAlive((other, mine));                                       // SEE this other=4 mine="x"
        return mine;
    }

    public int Pairs(T[] of)
    {
        T first = of[0];
        int same = of.Count(o =>
            Equals(o, first) || Equals(o, held));                          // SEE this o=1 ^first=1
        return same;                                                       // SEE this of first=1 same=2
    }
}

internal struct Pair(int a)
{
    public int A = a;

    public async Task<int> AAsync()
    {
        await Task.Yield();
        return A;                                                          // SEE this
    }
}
