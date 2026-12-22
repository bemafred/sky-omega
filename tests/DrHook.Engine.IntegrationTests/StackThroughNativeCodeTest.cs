// Layer 1 — INTEGRATION TEST: a stop's stack goes on below native code.
//
// ICorDebug keeps a thread's stack as chains, and ICorDebugFrame.GetCaller ends at its chain's oldest frame. Until
// 2026-12-22 the walk read one chain, so a stop in managed code that native code had called (a callback from a UI
// toolkit's run loop, or here from qsort) showed the callback alone: not the native call, nor who made it. An evaluation has
// a chain of its own too, which is how it was found (finding 138); EvaluationNotReturnedTest covers that one.

using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Engine;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class StackThroughNativeCodeTest
{
    [TestMethod]
    public void AStopInAMethodThatNativeCodeCalled_ShowsWhoCalledTheNativeCode()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        string[] lines = File.ReadAllLines(source);
        int calls = Array.FindIndex(lines, l => l.Contains("// CALLS_NATIVE_HERE", StringComparison.Ordinal)) + 1;
        int called = Array.FindIndex(lines, l => l.Contains("// CALLED_FROM_NATIVE_HERE", StringComparison.Ordinal)) + 1;
        Assert.IsTrue(calls > 0 && called > 0, $"A marker was not found in {source}.");
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { IntegrationTargetPaths.SnapshotTargetDll(), "called-from-native" },
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookSnapshotTarget");
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, called);
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "qsort calls Compare, and its breakpoint is hit.");

            string[] frames = session.GetStackFrames().ToArray();
            StringAssert.EndsWith(frames[0], $"Program.cs:{called}", "The top frame is the method native code called.");
            Assert.IsTrue(frames.Skip(1).Any(f => f.EndsWith($"Program.cs:{calls}", StringComparison.Ordinal)),
                $"The line that called native code is below it: {string.Join(" | ", frames)}");
        }
        finally { session.Dispose(); }
    }
}
