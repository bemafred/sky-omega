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
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Worker;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class DisplaysTest
{
    [TestMethod]
    public async Task ADisplayOfFields_IsFilledIn_AndOneThatTakesACallIsNot()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int line = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// DISPLAYS_HERE", StringComparison.Ordinal)) + 1;
        using var session = new EngineSteppingSession(new BoundedLogSink(64));
        string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll(), "displays" }, cwd: null,
            source, line, hypothesis: "stops with the values assigned", env: null, CancellationToken.None);
        StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
        int pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
        try
        {
            string locals = await session.InspectVariablesAsync(1, "each as its type's author wrote it", CancellationToken.None);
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
            Assert.AreEqual(6, JsonDocument.Parse(await session.ExpandAsync("secretive", ["Internal"], "reached by its name", CancellationToken.None)).RootElement.GetProperty("value").GetInt32());

            // What the compiler made a field for goes by the name the program has for it.
            foreach ((string name, string fields) in new[] { ("anonymous", "X Y"), ("ada", "name _age"), ("pairOfInts", "second First") })
                Assert.AreEqual(fields, string.Join(" ", variables.Single(v => v.GetProperty("name").GetString() == name).GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString())), name);
            Assert.AreEqual("two", JsonDocument.Parse(await session.ExpandAsync("anonymous", ["Y"], "reached by it too", CancellationToken.None)).RootElement.GetProperty("string").GetString());

            // Nothing of the program's ran for all this: its own count of the two getters says so.
            int after = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// DISPLAYS_RAN", StringComparison.Ordinal)) + 1;
            await session.SetBreakpointAsync(source, after, null, null, null, null, CancellationToken.None);
            string there = await session.ContinueAsync("its count is read", waitForBreakpoint: true, CancellationToken.None);
            StringAssert.Contains(there, "breakpoint", there);
            Assert.AreEqual(0, JsonDocument.Parse(await session.InspectVariablesAsync(0, "none ran", CancellationToken.None)).RootElement.GetProperty("variables").EnumerateArray()
                .Single(v => v.GetProperty("name").GetString() == "runs").GetProperty("value").GetInt32());
        }
        finally
        {
            session.Dispose();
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
        using var session = new EngineSteppingSession(new BoundedLogSink(64));
        string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll(), "displays" }, cwd: null,
            source, line, hypothesis: "stops with the values assigned", env: null, CancellationToken.None);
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
                JsonElement node = JsonDocument.Parse(await session.ExpandAsync(name, [], "its author's text", CancellationToken.None, evaluateDisplay: true)).RootElement;
                Assert.IsTrue(node.TryGetProperty(key, out JsonElement said), $"{name}: {node}");
                StringAssert.StartsWith(said.GetString(), text, name);
            }

            // A condition reaches a generic type's getter that takes a call, and a plain field.
            int after = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// DISPLAYS_RAN", StringComparison.Ordinal)) + 1;
            await session.SetBreakpointAsync(source, after, "keyed.Twice == \"99\" && ada._age == 36 && boxedPair.First == \"a\"", null, null, null, CancellationToken.None);
            string there = await session.ContinueAsync("the condition holds", waitForBreakpoint: true, CancellationToken.None);
            StringAssert.Contains(there, "\"stoppedReason\": \"breakpoint\"", there);
        }
        finally
        {
            session.Dispose();
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }
}
