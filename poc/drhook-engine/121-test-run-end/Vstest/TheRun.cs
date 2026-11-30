// Probe 121's VSTest target: one test passes, one fails. The probe stops in the failing one at the line marked
// BREAK_HERE, reads expected, removes the breakpoints and continues to the end of the run.

using Xunit;

namespace Probe121.Vstest;

public sealed class TheRun
{
    [Fact]
    public void Passes()
    {
        int sum = 2 + 2;
        Assert.Equal(4, sum);
    }

    [Fact]
    public void Fails()
    {
        int expected = 3;
        int actual = 1 + 1; // BREAK_HERE
        Assert.Equal(expected, actual);
    }
}
