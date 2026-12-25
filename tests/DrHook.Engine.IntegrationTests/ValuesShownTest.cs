// Layer 1 — INTEGRATION TEST: a stop shows of a value what is the value's own.
//
// Seen live on 2026-12-26 (finding 159): for a static field of a struct of 8 bytes the runtime answers GetFieldValue with the struct's own bits,
// not with an error. drhook_locals showed them, so DateTime.MinValue looked equal to the variable, and TimeSpan.Zero was 90 minutes. A condition
// that names such a field read the same.

using System;
using System.Diagnostics;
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
public sealed class ValuesShownTest
{
    [TestMethod]
    public async Task AStructsStaticFields_AreNotShownAsItsOwn()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int line = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// VALUES_HERE", StringComparison.Ordinal)) + 1;
        using var session = new EngineSteppingSession(new BoundedLogSink(64));
        string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll(), "values" }, cwd: null,
            source, line, hypothesis: "stops with the values assigned", env: null, CancellationToken.None);
        StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
        int pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
        try
        {
            string locals = await session.InspectVariablesAsync(1, "each struct has its one field", CancellationToken.None);
            JsonElement[] variables = JsonDocument.Parse(locals).RootElement.GetProperty("variables").EnumerateArray().ToArray();
            JsonElement[] utc = variables.Single(v => v.GetProperty("name").GetString() == "utc").GetProperty("fields").EnumerateArray().ToArray();
            JsonElement[] span = variables.Single(v => v.GetProperty("name").GetString() == "span").GetProperty("fields").EnumerateArray().ToArray();

            Assert.AreEqual("_dateData", string.Join(", ", utc.Select(f => f.GetProperty("name").GetString())), "A DateTime has one field of its own.");
            Assert.AreEqual("_ticks", string.Join(", ", span.Select(f => f.GetProperty("name").GetString())), "A TimeSpan has one field of its own.");
            Assert.AreEqual(TimeSpan.FromMinutes(90.5).Ticks, span[0].GetProperty("value").GetInt64(), "It is the variable's.");

            // By name too: the way drhook_expand and a condition reach a field.
            string zero = await session.ExpandAsync("span", ["Zero"], "a static field is not the variable's", CancellationToken.None);
            Assert.IsFalse(zero.Contains(TimeSpan.FromMinutes(90.5).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal), $"span/Zero is not span: {zero}");
        }
        finally
        {
            session.Dispose();
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }
}
