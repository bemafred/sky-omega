// Probe 121's MTP target: one test passes, one fails. The probe stops in the failing one at the line marked BREAK_HERE,
// reads expected, removes the breakpoints and continues to the end of the run.

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Probe121.Mtp;

[TestClass]
public sealed class TheRun
{
    [TestMethod]
    public void Passes()
    {
        int sum = 2 + 2;
        Assert.AreEqual(4, sum);
    }

    [TestMethod]
    public void Fails()
    {
        int expected = 3;
        int actual = 1 + 1; // BREAK_HERE
        Assert.AreEqual(expected, actual);
    }
}
