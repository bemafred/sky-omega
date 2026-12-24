// Layer 1 — INTEGRATION TEST: which exceptions stop a session (Martin's decision 2026-11-30, finding 121).
//
// With no exception filter armed, only an unhandled exception stops the session; every phase of a caught one is
// resumed inside the wait. Until then every exception stopped it, at every phase: a test run's failing assertion, and
// the runtime's own caught exceptions, stopped a session 8 times or more before its end (probe 121), and a caught
// exception stopped this suite's TheWork before its breakpoint (CI run 46144451709, Windows arm64). An exception
// breakpoint (ArmExceptionFilter) asks for the other stops; removing it returns the session to the default.
//
// The target is the MTP integration target's RunThrowCatchLoop: 50 exceptions thrown and caught by the target itself,
// about 10 ms apart, then the test method returns and the MTP executable ends. MTP's --debug hold breaks into the
// debugger once it sees one (finding 91), so the first resumes pass a Pause and a Break.
//
// A caught exception costs far more under a session than without one, and most on macOS: the 50 throws take about 1.2 s
// on the Linux runners, 4.8 s on omega, and 48 to 50 s on the macOS x64 runner (finding 124), where a 30 s wait for the
// end failed every run. So each wait for the running target is bounded by the test's own limit (testconfig.json's
// mstest.timeout.test), which cancels TestContext.CancellationToken; the waits for a Pause's stop keep their 5 s.
//
// The target is started through a dotnet host, not its apphost (Martin, 2026-12-14). On the macOS runners how it is
// started decides a throw's cost: 1.1 to 1.6 s through the apphost on the macOS x64 runner, 71 to 82 ms dotnet-hosted
// (probe 124, CI 49002924319). Through the apphost its end came 57 to 86 s after the Break's resume, and in CI 49304034545
// not within the test's 120 s; dotnet-hosted it came in 4.5 to 5.1 s. The suite's other MTP tests keep the apphost.

using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Engine;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class ExceptionStopDefaultTest
{
    public TestContext TestContext { get; set; } = null!;

    private sealed class NullSink : IDebugEventSink
    {
        public void OnEvent(string name) { }
    }

    [TestMethod]
    public void AttachAndOwn_MtpTarget_CaughtExceptions_DoNotStopASessionWithNoExceptionBreakpoint()
    {
        string targetDll = IntegrationTargetPaths.MtpTargetDll();
        Assert.IsTrue(File.Exists(targetDll), $"MTP target dll not found at {targetDll}.");

        using Process bootstrap = TargetSpawn.Mtp([IntegrationTargetPaths.DotnetHost(), targetDll], methodFilter: "RunThrowCatchLoop");
        Console.WriteLine($"{DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}  MTP target started");
        try
        {
            int pid = TargetSpawn.ExtractPid(bootstrap, TimeSpan.FromSeconds(30));
            using (DebugSession session = DebugSession.AttachAndOwn(pid, new NullSink()))
            {
                session.Pause();
                StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(5));
                Console.WriteLine($"{DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}  first stop: {stop?.Reason.ToString() ?? "none"}");
                Assert.IsNotNull(stop, "No stop within 5s of Pause.");

                // Resume past the Pause and MTP's Break; the 50 caught exceptions must not stop it, so the next stop
                // that is neither is the target's end. WaitForStop's deadline is now plus its timeout, so the timeout
                // must be finite: a day stands for none, and the test's limit ends the wait.
                do
                {
                    session.Resume();
                    stop = session.WaitForStop(TimeSpan.FromDays(1), TestContext.CancellationToken);
                    Console.WriteLine($"{DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}  resumed; stop: {stop?.Reason.ToString() ?? "none"} {stop?.ExceptionKind}");
                    Assert.IsNotNull(stop, "Neither a stop nor the target's end.");
                }
                while (stop!.Reason is StopReason.Break or StopReason.Pause);

                Assert.AreEqual(StopReason.ProcessExited, stop.Reason, stop.Reason == StopReason.Exception
                    ? $"an exception stopped the session: {session.GetCurrentExceptionTypeName() ?? "(its type was not read)"}, phase {stop.ExceptionKind}"
                    : "");
            }
            Assert.IsTrue(bootstrap.WaitForExit(5000), "The MTP target had not exited 5 s after its session ended.");
        }
        finally
        {
            try { if (!bootstrap.HasExited) bootstrap.Kill(entireProcessTree: true); } catch { }
        }
    }

    [TestMethod]
    public void AttachAndOwn_MtpTarget_AFirstChanceExceptionBreakpoint_StopsAtTheThrow_AndItsRemovalRestoresTheDefault()
    {
        string targetDll = IntegrationTargetPaths.MtpTargetDll();
        Assert.IsTrue(File.Exists(targetDll), $"MTP target dll not found at {targetDll}.");

        using Process bootstrap = TargetSpawn.Mtp([IntegrationTargetPaths.DotnetHost(), targetDll], methodFilter: "RunThrowCatchLoop");
        Console.WriteLine($"{DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}  MTP target started");
        try
        {
            int pid = TargetSpawn.ExtractPid(bootstrap, TimeSpan.FromSeconds(30));
            using (DebugSession session = DebugSession.AttachAndOwn(pid, new NullSink()))
            {
                int filter = session.ArmExceptionFilter("*", ExceptionStopKind.FirstChance);
                session.Pause();
                StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(5));
                Console.WriteLine($"{DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}  first stop: {stop?.Reason.ToString() ?? "none"}");
                Assert.IsNotNull(stop, "No stop within 5s of Pause.");

                do
                {
                    session.Resume();
                    stop = session.WaitForStop(TimeSpan.FromDays(1), TestContext.CancellationToken);
                    Console.WriteLine($"{DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}  resumed; stop: {stop?.Reason.ToString() ?? "none"} {stop?.ExceptionKind}");
                    Assert.IsNotNull(stop, "Neither a stop nor the target's end.");
                }
                while (stop!.Reason is StopReason.Break or StopReason.Pause);

                Assert.AreEqual(StopReason.Exception, stop.Reason);
                Assert.AreEqual(ExceptionStopKind.FirstChance, stop.ExceptionKind);
                Assert.AreEqual("System.InvalidOperationException", session.GetCurrentExceptionTypeName());

                // With the breakpoint removed, the rest of the loop's caught exceptions do not stop the session.
                Assert.IsTrue(session.RemoveExceptionFilter(filter), "Could not remove the exception breakpoint.");
                session.Resume();
                stop = session.WaitForStop(TimeSpan.FromDays(1), TestContext.CancellationToken);
                Console.WriteLine($"{DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}  after the removal: {stop?.Reason.ToString() ?? "none"} {stop?.ExceptionKind}");
                Assert.AreEqual(StopReason.ProcessExited, stop?.Reason);
            }
            Assert.IsTrue(bootstrap.WaitForExit(5000), "The MTP target had not exited 5 s after its session ended.");
        }
        finally
        {
            try { if (!bootstrap.HasExited) bootstrap.Kill(entireProcessTree: true); } catch { }
        }
    }

    // DrHook audit 2026-12-15, item 6: an exception breakpoint asks for more stops, never for fewer. Until then arming
    // any filter resumed every exception that matched none, the unhandled ones included, so "launch and arm
    // drhook_break_exception to catch a crash" lost the crash: the process died with no stop. The filter armed here
    // matches no type; the target's unhandled exception still stops the session.
    [TestMethod]
    public void AnUnhandledException_StopsTheSession_ThoughAnExceptionBreakpointThatDoesNotMatchItIsArmed()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        Assert.IsTrue(File.Exists(targetDll), $"Snapshot target DLL not found at {targetDll} — build dependency missing?");
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { targetDll, "throw-unhandled" },
            workingDirectory: null, sink: new BoundedAnomalySink(256), entryModule: "DrHookSnapshotTarget");
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.ArmExceptionFilter("NoSuchTypeWillMatch");
            session.Resume();

            StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(20));
            Assert.IsNotNull(stop, "No stop within 20 s: the unhandled exception should stop the session.");
            Assert.AreEqual(StopReason.Exception, stop.Reason, $"The unhandled exception stops the session; it stopped at {stop.Reason}.");
            Assert.AreEqual(ExceptionStopKind.Unhandled, stop.ExceptionKind, "The stop is the exception's unhandled phase.");
        }
        finally
        {
            // Killed at its stop. Let go, it would go on to its crash, and macOS puts up a window and writes a report for each.
            session.Abandon();
            session.Dispose();
        }
    }
}
