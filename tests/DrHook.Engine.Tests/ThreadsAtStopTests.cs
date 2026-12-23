using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace SkyOmega.DrHook.Engine.Tests;

/// <summary>Finding the threads that wait for each other (ADR-018), from who waits for whom.</summary>
public sealed class ThreadsAtStopTests
{
    [Theory]
    [InlineData("", "")]                                // nobody waits
    [InlineData("1>2", "")]                             // 2 holds it and works on
    [InlineData("1>2 2>3", "")]                         // a queue, and 3 works on
    [InlineData("1>2 2>1", "1 2")]
    [InlineData("1>2 2>3 3>1", "1 2 3")]
    [InlineData("4>1 1>2 2>1", "1 2")]                  // 4 waits for a thread in the circle, and is not in it
    [InlineData("1>2 2>1 4>1 5>4", "1 2")]              // two that lead to it
    [InlineData("1>2 2>1 3>4 4>3", "1 2|3 4")]          // two circles
    [InlineData("1>1", "")]                             // its own lock is no circle: it entered it more than once
    [InlineData("1>? 2>1", "")]                         // a holder that is not known
    public void Circles_AreTheThreadsThatWaitForEachOther_AndNoOthers(string waits, string circles)
    {
        var threads = new List<StoppedThread>();
        foreach (string wait in waits.Split(' ', System.StringSplitOptions.RemoveEmptyEntries))
        {
            string[] ends = wait.Split('>');
            threads.Add(new StoppedThread(int.Parse(ends[0]), 0, null, [], new LockAwaited("monitor", ends[1] == "?" ? null : int.Parse(ends[1]), -1, [], null, false)));
        }

        IReadOnlyList<IReadOnlyList<int>> found = DebugSession.Circles(threads);

        Assert.Equal(circles, string.Join("|", found.Select(c => string.Join(" ", c.Order())).Order()));
    }
}
