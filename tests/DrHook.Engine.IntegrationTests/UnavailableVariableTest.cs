// Layer 1 — INTEGRATION TEST: a parameter the runtime cannot read is told as not available, and hides no other.
//
// Optimized code does not keep a parameter it has no more use for, and ICorDebugILFrame.GetArgument then answers
// CORDBG_E_IL_VAR_NOT_AVAILABLE, the same as for an argument past the last one there. Until 2026-12-22 the reader took it for
// the end, so that parameter and every one after it were missing from drhook_locals, with nothing said (finding 138). The
// method's declared parameters say how many there are.

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Worker;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class UnavailableVariableTest
{
    [TestMethod]
    public async Task AParameterOptimizedCodeDoesNotKeep_IsToldAsNotAvailable_AndTheNextIsStillRead()
    {
        string source = IntegrationTargetPaths.OptimizedTargetSource();
        int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// UNUSED_IS_GONE_HERE", StringComparison.Ordinal)) + 1;
        Assert.IsTrue(marker > 0, $"The marker was not found in {source}.");
        using var session = new EngineSteppingSession(new CompositeEventSink());
        string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.OptimizedTargetDll() }, cwd: null,
            source, marker, "stops where `unused` is no longer kept", env: null, CancellationToken.None);
        using (JsonDocument doc = JsonDocument.Parse(launch))
            Assert.AreEqual("breakpoint", doc.RootElement.GetProperty("stoppedReason").GetString(), $"launch: {launch}");

        string locals = await session.InspectVariablesAsync(1, "both parameters: unused, not available, and used, 101", CancellationToken.None);
        using (JsonDocument doc = JsonDocument.Parse(locals))
        {
            JsonElement[] parameters = doc.RootElement.GetProperty("variables").EnumerateArray().Where(v => v.GetProperty("scope").GetString() == "argument").ToArray();
            Assert.AreEqual("unused, used", string.Join(", ", parameters.Select(p => p.GetProperty("name").GetString())), $"Each declared parameter is told. locals: {locals}");
            Assert.AreEqual(101, parameters[1].GetProperty("value").GetInt32(), $"`used` is still to be used. locals: {locals}");
            Assert.IsTrue(parameters[0].TryGetProperty("notAvailable", out JsonElement gone) && gone.GetBoolean(), $"`unused` is marked as not available. locals: {locals}");
            Assert.IsFalse(parameters[0].TryGetProperty("value", out _), $"It has no value to tell. locals: {locals}");
        }

        string stopped = await session.StopAsync("ends as any launched target", CancellationToken.None);
        using (JsonDocument doc = JsonDocument.Parse(stopped))
            Assert.AreEqual("stopped", doc.RootElement.GetProperty("status").GetString(), $"stop: {stopped}");
    }
}
