// Layer 1 — INTEGRATION TEST: a breakpoint that the compiled code has no place for is told, and never only silent (finding 174).
//
// The runtime binds a breakpoint where the compiled code has a place at that very statement. In a Release build some statements have none. The runtime says so when it
// compiles the method, and until 2026-12-27 DrHook dropped that: a breakpoint was "added", and the program ran past. What the runtime does not say, that it built a
// small method into its caller, is told where the breakpoint is set, and where a wait ends without a hit.

using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Mcp;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class WithoutPlaceTest
{
    [TestMethod]
    public async Task AStatementWithoutAPlace_StopsTheProgramBeforeItRuns_AndTheLinesThatAreNamedAreHit()
    {
        string source = IntegrationTargetPaths.OptimizedTargetSource();
        string[] text = File.ReadAllLines(source);
        int without = Array.FindIndex(text, l => l.EndsWith("// THE_RETURN", StringComparison.Ordinal)) + 1;
        int before = Array.FindIndex(text, l => l.EndsWith("// BEFORE_THE_RETURN", StringComparison.Ordinal)) + 1;
        Assert.IsTrue(without > 0 && before > 0, $"A line was not found in {source}.");
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), Path.Combine(Path.GetTempPath(), $"drhook-test-{Guid.NewGuid():N}.ndjson"));
        var tools = new DrHookTools(supervisor);

        string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), ["exec", IntegrationTargetPaths.OptimizedTargetDll(), "return"], source, without, "stops at the return");
        JsonElement told = JsonDocument.Parse(launch).RootElement;
        Assert.AreEqual("breakpointWithoutPlace", told.GetProperty("stoppedReason").GetString(), launch);
        string prompt = told.GetProperty("prompt").GetString()!;
        StringAssert.Contains(prompt, $"breakpoint 1, at Program.cs:{without}, and the new code has no place for it", launch);
        int[] named = Regex.Match(prompt, @"Lines near it that have one: ([\d, ]+)\.").Groups[1].Value.Split(", ").Select(int.Parse).ToArray();
        CollectionAssert.Contains(named, before, launch);

        JsonElement listed = JsonDocument.Parse(await tools.BreakList()).RootElement.GetProperty("source")[0];
        Assert.IsTrue(listed.GetProperty("withoutPlace").GetBoolean() && listed.GetProperty("mayBeOptimized").GetBoolean() && listed.GetProperty("hits").GetInt32() == 0, listed.GetRawText());

        // Set now, where the reply says, it is in time for the first call.
        foreach (int line in named) StringAssert.Contains(await tools.BreakSource(source, line), "\"status\": \"added\"");
        for (int call = 1; call <= 3; call++)
            foreach (int line in named)
            {
                string stop = await tools.Continue($"line {line} in call {call}");
                StringAssert.EndsWith(JsonDocument.Parse(stop).RootElement.GetProperty("currentState").GetProperty("topFrame").GetString(), $"Program.cs:{line}", stop);
                Assert.AreEqual(call, JsonDocument.Parse(await tools.Locals("x is the call")).RootElement.GetProperty("variables").EnumerateArray().Single(v => v.GetProperty("name").GetString() == "x").GetProperty("value").GetInt32());
            }

        // The method is compiled now: a breakpoint there is refused, with the reason.
        string refused = await tools.BreakSource(source, without);
        StringAssert.Contains(refused, "\"status\": \"error\"", refused);
        StringAssert.Contains(refused, $"the runtime has compiled the method already, and its code has no place for the statement at line {without}.", refused);
        StringAssert.Contains(refused, $"Lines near it that have one in code compiled so far: {string.Join(", ", named)}.", refused);

        string end = await tools.Continue("the program's end");
        StringAssert.Contains(end, "\"stoppedReason\": \"processExited\"", end);
        Assert.IsFalse(end.Contains("Not hit", StringComparison.Ordinal), $"Breakpoint 1 has been told, and the others were hit: {end}");
        Assert.AreEqual("", string.Join("; ", JsonDocument.Parse(tools.DrainAnomalies()).RootElement.GetProperty("anomalies").EnumerateArray().Where(a => a.GetProperty("kind").GetString() != "LaunchRepeated").Select(a => a.GetRawText())));
    }

    // As when one attaches to an installed program, which is a Release build and has run for a while.
    [TestMethod]
    public async Task AnAttachToAStatementWithoutAPlace_IsRefusedWithTheReason_AndTheSessionGoesOnFromThere()
    {
        string source = IntegrationTargetPaths.OptimizedTargetSource(), targetDll = IntegrationTargetPaths.OptimizedTargetDll();
        string[] text = File.ReadAllLines(source);
        int without = Array.FindIndex(text, l => l.EndsWith("// THE_RETURN", StringComparison.Ordinal)) + 1;
        int before = Array.FindIndex(text, l => l.EndsWith("// BEFORE_THE_RETURN", StringComparison.Ordinal)) + 1;
        Assert.IsTrue(without > 0 && before > 0, $"A line was not found in {source}.");
        string report = Path.Combine(Path.GetTempPath(), $"drhook-attach-{Guid.NewGuid():N}.txt");

        // Not this host's child on Linux and macOS (finding 87): a shell starts it in the background, says its pid and ends.
        int pid;
        if (OperatingSystem.IsWindows())
        {
            var direct = new ProcessStartInfo(IntegrationTargetPaths.DotnetHost()) { UseShellExecute = false };
            foreach (string a in new[] { "exec", targetDll, "return-on", report }) direct.ArgumentList.Add(a);
            using Process started = Process.Start(direct)!;
            pid = started.Id;
        }
        else
        {
            var shell = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, RedirectStandardOutput = true };
            foreach (string a in new[] { "-c", "\"$0\" \"$@\" >/dev/null 2>&1 & echo $!", IntegrationTargetPaths.DotnetHost(), "exec", targetDll, "return-on", report }) shell.ArgumentList.Add(a);
            using Process started = Process.Start(shell)!;
            pid = int.Parse(started.StandardOutput.ReadLine()!, CultureInfo.InvariantCulture);
            started.WaitForExit();
        }
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), Path.Combine(Path.GetTempPath(), $"drhook-test-{Guid.NewGuid():N}.ndjson"));
        var tools = new DrHookTools(supervisor);
        try
        {
            Assert.IsTrue(SpinWait.SpinUntil(() => File.Exists(report) && new FileInfo(report).Length > 0, TimeSpan.FromSeconds(30)), "the target did not start within 30 s");

            string refused = await tools.Attach(pid, "stops at the return", source, without);
            StringAssert.Contains(refused, "\"status\": \"error\"", refused);
            StringAssert.Contains(refused, $"its code has no place for the statement at line {without}.", refused);
            StringAssert.Contains(refused, "Lines near it that have one in code compiled so far: ", refused);
            StringAssert.Contains(refused, "The process is attached, and held", refused);

            StringAssert.Contains(await tools.BreakSource(source, before), "\"status\": \"added\"");
            string stop = await tools.Continue("stops at the line before");
            StringAssert.EndsWith(JsonDocument.Parse(stop).RootElement.GetProperty("currentState").GetProperty("topFrame").GetString(), $"Program.cs:{before}", stop);
            string detached = await tools.Detach("it runs on");
            StringAssert.Contains(detached, "\"status\": \"detached\"", detached);
            using Process target = Process.GetProcessById(pid);
            Assert.IsFalse(target.HasExited, "The process that was attached to runs on.");
        }
        finally
        {
            supervisor.Dispose();
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
            try { File.Delete(report); } catch (IOException) { }
        }
    }

    // The first code has the place, and the optimized code that replaces it has not. A logpoint there would go silent in the middle of its log.
    // A method is compiled again only when the runtime compiles in tiers, so the launch says that it does: the Linux arm64 test job runs without
    // them (finding 178).
    [TestMethod]
    public async Task AHotMethodCompiledAgainWithoutThePlace_StopsTheProgramOnce_OnNoThread()
    {
        string source = IntegrationTargetPaths.OptimizedTargetSource();
        int half = Array.FindIndex(File.ReadAllLines(source), l => l.EndsWith("// THE_HALF", StringComparison.Ordinal)) + 1;
        Assert.IsTrue(half > 0, $"The line was not found in {source}.");
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), Path.Combine(Path.GetTempPath(), $"drhook-test-{Guid.NewGuid():N}.ndjson"));
        var tools = new DrHookTools(supervisor);
        string rounds = Path.Combine(Path.GetTempPath(), $"drhook-rounds-{Guid.NewGuid():N}.txt");
        string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), ["exec", IntegrationTargetPaths.OptimizedTargetDll(), "compiled-again", rounds], source, half, "stops at the half",
            env: ["DOTNET_TieredCompilation=1"]);
        StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", launch);
        await tools.BreakClear("source");
        StringAssert.Contains(await tools.BreakSource(source, half, logMessage: "x={x}", suspend: "none"), "\"status\": \"added\"");

        string stop = await tools.Continue("logs until the runtime has compiled the method again");
        JsonElement told = JsonDocument.Parse(stop).RootElement;
        Assert.AreEqual("breakpointWithoutPlace", told.GetProperty("stoppedReason").GetString(), stop);
        JsonElement log = JsonDocument.Parse(tools.DrainLog()).RootElement;
        int logged = log.GetProperty("count").GetInt32() + log.GetProperty("dropped").GetInt32();
        StringAssert.Contains(told.GetProperty("prompt").GetString(), $"The method's older code has one, and it was hit there {logged} times: launched with DOTNET_JITMinOpts=1 and DOTNET_ReadyToRun=0 in env, a program keeps to such code.", stop);
        Assert.IsFalse(stop.Contains("Lines near it", StringComparison.Ordinal), $"Which lines have a place in the new code cannot be told: {stop}");

        // The runtime compiles on a thread of its own, where none of the program's code runs.
        Assert.AreEqual(JsonValueKind.Null, told.GetProperty("currentState").GetProperty("thread").ValueKind, stop);
        Assert.AreEqual(0, told.GetProperty("currentState").GetProperty("stack").GetArrayLength(), stop);
        StringAssert.Contains(await tools.Locals("of no thread"), "This stop names no thread");
        StringAssert.Contains(await tools.StepOver("of no thread"), "This stop names no thread to step");
        StringAssert.Contains(await tools.Threads("the program's own are there"), "Program.<Main>$");

        // Told once, and the program runs on.
        await tools.Continue("runs", waitForBreakpoint: false);
        // It makes its report again in the round after it was taken away, so after two of them the method has been called again.
        for (int round = 1; round <= 2; round++)
        {
            Assert.IsTrue(SpinWait.SpinUntil(() => File.Exists(rounds), TimeSpan.FromSeconds(120)), "The program runs on.");
            File.Delete(rounds);
        }
        Assert.IsTrue(SpinWait.SpinUntil(() => File.Exists(rounds), TimeSpan.FromSeconds(120)), "The program runs on.");
        StringAssert.Contains(await tools.Pause("still running"), "\"stoppedReason\": \"pause\"");
        StringAssert.Contains(await tools.Stop("ends it"), "\"status\": \"stopped\"");
        File.Delete(rounds);
    }

    // Of this the runtime says nothing: Small is part of CallSmall, whose code has no place in Small.
    [TestMethod]
    public async Task ABreakpointInAMethodBuiltIntoItsCaller_IsSaidToMissHits_AndIsHitWhenNothingIsOptimized()
    {
        string source = IntegrationTargetPaths.OptimizedTargetSource();
        string[] text = File.ReadAllLines(source);
        int caller = Array.FindIndex(text, l => l.EndsWith("// CALLS_SMALL", StringComparison.Ordinal)) + 1;
        int small = Array.FindIndex(text, l => l.EndsWith("// IN_SMALL", StringComparison.Ordinal)) + 1;
        Assert.IsTrue(caller > 0 && small > 0, $"A line was not found in {source}.");
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), Path.Combine(Path.GetTempPath(), $"drhook-test-{Guid.NewGuid():N}.ndjson"));
        var tools = new DrHookTools(supervisor);

        await tools.Launch(IntegrationTargetPaths.DotnetHost(), ["exec", IntegrationTargetPaths.OptimizedTargetDll(), "built-in"], source, caller, "stops in the caller");
        string added = await tools.BreakSource(source, small);
        Assert.IsTrue(JsonDocument.Parse(added).RootElement.GetProperty("mayBeOptimized").GetBoolean(), added);
        StringAssert.Contains(added, "No hit, or fewer than expected, does not say that the code did not run.", added);
        StringAssert.Contains(await tools.BreakFunction("WithoutPlace.Small"), "\"mayBeOptimized\": true");
        await tools.BreakRemove(1);
        string end = await tools.Continue("goes by, three times");
        StringAssert.Contains(end, "\"stoppedReason\": \"processExited\"", end);
        StringAssert.Contains(end, "Not hit: breakpoint 2, 3. The code may be optimized", end);

        string plain = await tools.Launch(IntegrationTargetPaths.DotnetHost(), ["exec", IntegrationTargetPaths.OptimizedTargetDll(), "built-in"], source, small, "stops in Small", env: ["DOTNET_JITMinOpts=1", "DOTNET_ReadyToRun=0"]);
        StringAssert.Contains(plain, "\"stoppedReason\": \"breakpoint\"", plain);
        Assert.IsFalse((await tools.BreakList()).Contains("mayBeOptimized", StringComparison.Ordinal), "Nothing is optimized here.");
        for (int call = 2; call <= 3; call++) StringAssert.Contains(await tools.Continue($"call {call}"), "\"stoppedReason\": \"breakpoint\"");
        StringAssert.Contains(await tools.Continue("the end"), "\"stoppedReason\": \"processExited\"");

        // The first setting alone leaves the code in use that a ReadyToRun build brings with it, which is optimized: of 2,400 runs none was hit (probe 167).
        await tools.Launch(IntegrationTargetPaths.DotnetHost(), ["exec", IntegrationTargetPaths.OptimizedTargetDll(), "built-in"], source, small, "stops in Small", env: ["DOTNET_JITMinOpts=1"]);
        StringAssert.Contains(await tools.BreakList(), "\"mayBeOptimized\": true");
        await tools.Stop("ends it");

        // A Debug build has nothing to say of this.
        string debug = await tools.Launch(IntegrationTargetPaths.DotnetHost(), ["exec", IntegrationTargetPaths.SnapshotTargetDll(), "as-written"], Path.Combine(Path.GetDirectoryName(IntegrationTargetPaths.SnapshotTargetSource())!, "Written.cs"), 19, "stops in a Debug build");
        StringAssert.Contains(debug, "\"stoppedReason\": \"breakpoint\"", debug);
        Assert.IsFalse((await tools.BreakList()).Contains("mayBeOptimized", StringComparison.Ordinal));
        await tools.Stop("ends it");
    }
}
