// Layer 1 — INTEGRATION TEST promoting probe 127: a step over or into runs to the next statement with a line.
//
// Until 2026-12-15 a step over or into was one IL instruction (ICorDebugStepper::Step): a step over
// `Total += contribution;` stayed on its line. The switch from netcoredbg, which stepped by line, to DrHook.Engine
// (1.8.1) left line stepping undone. Now a step runs over the current statement's IL range and the method's hidden
// code (StepRange, the ranges from the PDB), and it is a Just My Code step: it stops only in modules with a PDB, so a
// step into a call to the framework passes over it. Probe 127 walked the Snapshot target this way on omega.
//
// The lines are found by their text in the target's source, so an edit elsewhere in it does not move them.

using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Engine;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class LineSteppingTest
{
    [TestMethod]
    public void AStepOver_RunsToTheNextLine_AndFromAMethodsLastLineToItsCaller()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        Assert.IsTrue(File.Exists(targetDll), $"Snapshot target DLL not found at {targetDll} — build dependency missing?");
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        string[] lines = File.ReadAllLines(source);
        int snapshot = Array.FindIndex(lines, l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        int keepAlive = Array.FindIndex(lines, l => l.Contains("GC.KeepAlive(tags);", StringComparison.Ordinal)) + 1;
        int returnTotal = Array.FindIndex(lines, l => l.Contains("return Total;", StringComparison.Ordinal)) + 1;
        int computeCall = Array.FindIndex(lines, l => l.Contains("worker.Compute(beat, \"tick\");", StringComparison.Ordinal)) + 1;
        int scanCall = Array.FindIndex(lines, l => l.Contains("worker.Scan(", StringComparison.Ordinal)) + 1;
        Assert.IsTrue(snapshot > 0 && keepAlive > 0 && returnTotal > 0 && computeCall > 0 && scanCall > 0, $"A line was not found in {source}.");
        Assert.AreEqual("}", lines[returnTotal].Trim(), "Compute's closing brace follows `return Total;`.");

        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { targetDll },
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookSnapshotTarget");
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, snapshot);
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at SNAPSHOT_HERE is hit.");
            session.ClearBreakpoints();

            // Each step over lands on the next statement's line; from Compute's closing brace it returns to the line in
            // Main that called it, and the next one goes on to Main's next line.
            string[] expected =
            [
                $"Worker.Compute @ Program.cs:{keepAlive}",
                $"Worker.Compute @ Program.cs:{returnTotal}",
                $"Worker.Compute @ Program.cs:{returnTotal + 1}",
                $"Program.<Main>$ @ Program.cs:{computeCall}",
                $"Program.<Main>$ @ Program.cs:{scanCall}",
            ];
            foreach (string where in expected)
            {
                session.StepOver();
                StopInfo? step = session.WaitForStop(TimeSpan.FromSeconds(10));
                Assert.AreEqual(StopReason.Step, step?.Reason, $"A step over toward {where} completed.");
                Assert.AreEqual(where, session.GetStackFrames()[0], "The step over lands on the next statement's line.");
            }
        }
        finally
        {
            session.Dispose();
        }
    }

    [TestMethod]
    public void AStepInto_PassesOverTheFrameworkCall_ToTheUsersMethod_AndAStepOutReturns()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        Assert.IsTrue(File.Exists(targetDll), $"Snapshot target DLL not found at {targetDll} — build dependency missing?");
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        string[] lines = File.ReadAllLines(source);
        int scanCall = Array.FindIndex(lines, l => l.Contains("worker.Scan(", StringComparison.Ordinal)) + 1;
        int scanSignature = Array.FindIndex(lines, l => l.Contains("public void Scan(", StringComparison.Ordinal)) + 1;
        Assert.IsTrue(scanCall > 0 && scanSignature > 0, $"A line was not found in {source}.");
        Assert.AreEqual("{", lines[scanSignature].Trim(), "Scan's opening brace follows its signature.");

        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { targetDll },
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookSnapshotTarget");
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, scanCall);
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at the call to Scan is hit.");
            session.ClearBreakpoints();

            // `worker.Scan(alphabet.AsSpan(0, ...))` calls the framework's AsSpan first, which has no PDB here: the step
            // into passes over it and stops in Scan, at its opening brace.
            session.StepInto();
            Assert.AreEqual(StopReason.Step, session.WaitForStop(TimeSpan.FromSeconds(10))?.Reason, "The step into completed.");
            Assert.AreEqual($"Worker.Scan @ Program.cs:{scanSignature + 1}", session.GetStackFrames()[0],
                "The step into passes over AsSpan and stops at Scan's first line.");

            session.StepOut();
            Assert.AreEqual(StopReason.Step, session.WaitForStop(TimeSpan.FromSeconds(10))?.Reason, "The step out completed.");
            Assert.AreEqual($"Program.<Main>$ @ Program.cs:{scanCall}", session.GetStackFrames()[0], "The step out returns to the line that called Scan.");
        }
        finally
        {
            session.Dispose();
        }
    }

    [TestMethod]
    public void AStepOver_PassesOverTheLoopsHiddenCode()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        Assert.IsTrue(File.Exists(targetDll), $"Snapshot target DLL not found at {targetDll} — build dependency missing?");
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        string[] lines = File.ReadAllLines(source);
        int sleep = Array.FindIndex(lines, l => l.Contains("Thread.Sleep(50);", StringComparison.Ordinal)) + 1;
        int loop = Array.FindIndex(lines, l => l.Contains("for (int beat = 1; beat <= 600; beat++)", StringComparison.Ordinal)) + 1;
        Assert.IsTrue(sleep > 0 && loop > 0, $"A line was not found in {source}.");
        Assert.AreEqual("}", lines[sleep].Trim(), "The loop body's closing brace follows the Sleep.");
        Assert.AreEqual("{", lines[loop].Trim(), "The loop body's opening brace follows the for.");

        var anomalies = new BoundedAnomalySink(256);
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { targetDll },
            workingDirectory: null, sink: anomalies, entryModule: "DrHookSnapshotTarget");
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, sleep);
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at the Sleep is hit.");
            session.ClearBreakpoints();

            // The for's line holds two statements, `beat++` and `beat <= 600`, and after them a hidden sequence point,
            // the branch back to the body. The steps stop at each statement, and the hidden code passes on to the body's
            // opening brace.
            string[] expected =
            [
                $"Program.<Main>$ @ Program.cs:{sleep + 1}",
                $"Program.<Main>$ @ Program.cs:{loop}",
                $"Program.<Main>$ @ Program.cs:{loop}",
                $"Program.<Main>$ @ Program.cs:{loop + 1}",
            ];
            foreach (string where in expected)
            {
                session.StepOver();
                StopInfo? step = session.WaitForStop(TimeSpan.FromSeconds(10));
                Assert.AreEqual(StopReason.Step, step?.Reason, $"A step over toward {where} completed. Anomalies: " +
                    string.Join("; ", anomalies.Drain().Anomalies.Select(a => $"{a.Kind} at {a.Operation}: {a.Observed}")));
                Assert.AreEqual(where, session.GetStackFrames()[0], "The step over stops at each statement, and passes over hidden code.");
            }
        }
        finally
        {
            session.Dispose();
        }
    }

    // Finding 136: the runtime refuses to mark an optimized module as the user's code, and until 2026-12-21 a step there
    // was a Just My Code step all the same, which stops in no such module: the target ran free.
    [TestMethod]
    public void AStepInAnOptimizedModule_StopsAtTheNextLine_AndTheModuleIsNoAnomaly()
    {
        string targetDll = IntegrationTargetPaths.OptimizedTargetDll();
        Assert.IsTrue(File.Exists(targetDll), $"Optimized target DLL not found at {targetDll} — build dependency missing?");
        string source = IntegrationTargetPaths.OptimizedTargetSource();
        string[] lines = File.ReadAllLines(source);
        int first = Array.FindIndex(lines, l => l.Contains("// FIRST_HERE", StringComparison.Ordinal)) + 1;
        int second = Array.FindIndex(lines, l => l.Contains("// SECOND_HERE", StringComparison.Ordinal)) + 1;
        int inAdd = Array.FindIndex(lines, l => l.Contains("// IN_ADD_HERE", StringComparison.Ordinal)) + 1;
        Assert.IsTrue(first > 0 && second > 0 && inAdd > 0, $"A line was not found in {source}.");

        var anomalies = new BoundedAnomalySink(256);
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { targetDll },
            workingDirectory: null, sink: anomalies, entryModule: "DrHookOptimizedTarget");
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, first);
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at FIRST_HERE is hit.");
            session.ClearBreakpoints();

            session.StepOver();
            Assert.AreEqual(StopReason.Step, session.WaitForStop(TimeSpan.FromSeconds(10))?.Reason, "The step over completed.");
            Assert.AreEqual($"Optimized.Work @ Program.cs:{second}", session.GetStackFrames()[0], "The step over lands on the next line.");

            session.StepInto();
            Assert.AreEqual(StopReason.Step, session.WaitForStop(TimeSpan.FromSeconds(10))?.Reason, "The step into completed.");
            Assert.AreEqual($"Optimized.Add @ Program.cs:{inAdd}", session.GetStackFrames()[0], "The step into stops at the called method's first line.");

            Assert.AreEqual("", string.Join("; ", anomalies.Drain().Anomalies.Where(a => a.Kind != AnomalyKind.LaunchRepeated).Select(a => $"{a.Kind} {a.Operation}: {a.Observed}")), "An optimized module is no anomaly.");
        }
        finally
        {
            session.Dispose();
        }
    }
}
