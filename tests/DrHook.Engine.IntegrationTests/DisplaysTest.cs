// Layer 1 — INTEGRATION TEST: a stop shows an object as its type's author wrote it for a debugger, and runs none of the program's code for it
// (finding 163).

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Mcp;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class DisplaysTest
{
    [TestMethod]
    public async Task ADisplayOfFields_IsFilledIn_AndOneThatTakesACallIsNot()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int line = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// DISPLAYS_HERE", StringComparison.Ordinal)) + 1;
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), Path.Combine(Path.GetTempPath(), $"drhook-test-{Guid.NewGuid():N}.ndjson"));
        var tools = new DrHookTools(supervisor);
        string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll(), "displays" }, source, line, "stops with the values assigned");
        StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
        int pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
        try
        {
            string locals = await tools.Locals("each as its type's author wrote it");
            JsonElement[] variables = JsonDocument.Parse(locals).RootElement.GetProperty("variables").EnumerateArray().ToArray();
            (string Name, string Key, string? Text)[] expected =
            [
                ("ada", "display", "Ada (36)"),
                ("parcel", "display", "{7} for \"Ada\" aged 36: 12.50 False Friday {Displays.Person}"),
                ("nobodys", "displayNotEvaluated", @"\{{Id}\} for {To.Name} aged {this.To.Age}: {Price} {Sent} {On} {To}"), // To is null
                ("cat", "display", "\"miaow\" 4"),
                ("hiding", "display", "\"none\" 4"),
                ("counted", "displayNotEvaluated", "{DebuggerText(),nq} {Computed}"),
                ("pairOfInts", "display", "<1, 2>"),
                ("boxedPair", "display", "<\"a\", \"b\">"),
                ("maybePair", "display", "<1, 2>"),
                ("anonymous", "display", "{ X = 1, Y = \"two\" }"),
            ];
            foreach ((string name, string key, string? text) in expected)
            {
                JsonElement variable = variables.Single(v => v.GetProperty("name").GetString() == name);
                Assert.AreEqual(text, variable.TryGetProperty(key, out JsonElement display) ? display.GetString() : null, $"{variable}");
                Assert.IsFalse(variable.TryGetProperty(key == "display" ? "displayNotEvaluated" : "display", out _), $"one of the two: {variable}");
            }
            Assert.AreEqual("Ada (36), Bo (5)", string.Join(", ", variables.Single(v => v.GetProperty("name").GetString() == "people").GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("display").GetString())));

            // The members that the author hides are named and not shown; those that only the compiler marks are shown.
            string[] members = variables.Single(v => v.GetProperty("name").GetString() == "secretive").GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString()!).Order(StringComparer.Ordinal).ToArray();
            Assert.AreEqual("Changed | Collapsed | Shown | […2 hidden by the type: _cache, Internal]", string.Join(" | ", members));
            Assert.AreEqual(6, JsonDocument.Parse(await tools.Expand("secretive", "reached by its name", "Internal")).RootElement.GetProperty("value").GetInt32());

            // What the compiler made a field for goes by the name the program has for it.
            foreach ((string name, string fields) in new[] { ("anonymous", "X Y"), ("ada", "name _age"), ("pairOfInts", "second First") })
                Assert.AreEqual(fields, string.Join(" ", variables.Single(v => v.GetProperty("name").GetString() == name).GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString())), name);
            Assert.AreEqual("two", JsonDocument.Parse(await tools.Expand("anonymous", "reached by it too", "Y")).RootElement.GetProperty("string").GetString());

            // Nothing of the program's ran for all this: its own count of the two getters says so.
            int after = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// DISPLAYS_RAN", StringComparison.Ordinal)) + 1;
            await tools.BreakSource(source, after);
            string there = await tools.Continue("its count is read");
            StringAssert.Contains(there, "breakpoint", there);
            Assert.AreEqual(0, JsonDocument.Parse(await tools.Locals("none ran", depth: 0)).RootElement.GetProperty("variables").EnumerateArray()
                .Single(v => v.GetProperty("name").GetString() == "runs").GetProperty("value").GetInt32());
        }
        finally
        {
            supervisor.Dispose();
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }
    // Asked to, a stop runs the program's code for a display: a generic type's and a struct's too; and what the code does instead of answering
    // is told, with the session as it was.
    [TestMethod]
    public async Task ADisplayThatTakesACall_IsEvaluatedWhenAskedFor()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int line = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// DISPLAYS_HERE", StringComparison.Ordinal)) + 1;
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), Path.Combine(Path.GetTempPath(), $"drhook-test-{Guid.NewGuid():N}.ndjson"));
        var tools = new DrHookTools(supervisor);
        string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll(), "displays" }, source, line, "stops with the values assigned");
        StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
        int pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
        try
        {
            foreach ((string name, string key, string text) in new[]
            {
                ("counted", "display", "run 1 2"),
                ("keyed", "display", "k is 9 \"99\""),
                ("boxedPair", "display", "<\"a\", \"b\">"),
                ("nobodys", "displayFailed", "{To.Name} threw System.NullReferenceException"),
                ("secretive", "displayFailed", "its type has no [DebuggerDisplay]"),
                ("thrower", "displayFailed", "{Fails} threw System.InvalidOperationException"),
                ("stuck", "displayFailed", "stuck's display {Forever()} did not return within 10 s"),
                ("ada", "display", "Ada (36)"),
            })
            {
                JsonElement node = JsonDocument.Parse(await tools.Expand(name, "its author's text", evaluateDisplay: true)).RootElement;
                Assert.IsTrue(node.TryGetProperty(key, out JsonElement said), $"{name}: {node}");
                StringAssert.StartsWith(said.GetString(), text, name);
            }

            // A condition reaches a generic type's getter that takes a call, and a plain field.
            int after = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// DISPLAYS_RAN", StringComparison.Ordinal)) + 1;
            await tools.BreakSource(source, after, "keyed.Twice == \"99\" && ada._age == 36 && boxedPair.First == \"a\"");
            string there = await tools.Continue("the condition holds");
            StringAssert.Contains(there, "\"stoppedReason\": \"breakpoint\"", there);
        }
        finally
        {
            supervisor.Dispose();
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }
}
