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
            JsonElement[] utc = JsonDocument.Parse(await session.ExpandAsync("utc", [], "its one field", CancellationToken.None)).RootElement.GetProperty("children").EnumerateArray().ToArray();
            JsonElement[] span = JsonDocument.Parse(await session.ExpandAsync("span", [], "its one field", CancellationToken.None)).RootElement.GetProperty("children").EnumerateArray().ToArray();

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

    // Finding 160: a value reads as its type writes it, with its type's name; a struct that is no single value has its fields, and never its
    // bytes as one number.
    [TestMethod]
    public async Task EverydayValues_ReadAsWhatTheyAre()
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
            string locals = await session.InspectVariablesAsync(1, "each value as its type writes it", CancellationToken.None);
            JsonElement[] variables = JsonDocument.Parse(locals).RootElement.GetProperty("variables").EnumerateArray().ToArray();

            (string Name, string Value, string? Type)[] expected =
            [
                ("utc", "\"2026-12-26T01:02:03Z\"", "System.DateTime"),
                ("local", "\"2026-06-01T12:00:00 (local)\"", "System.DateTime"),
                ("offset", "\"2026-12-26T01:02:03-02:30\"", "System.DateTimeOffset"),
                ("day", "\"2026-12-26\"", "System.DateOnly"),
                ("time", "\"13:14:15\"", "System.TimeOnly"),
                ("span", "\"01:30:30\"", "System.TimeSpan"),
                ("price", "1234.50", "System.Decimal"),
                ("negative", "-0.001", "System.Decimal"),
                ("guid", "\"0f8fad5b-d9cb-469f-a165-70867728950e\"", "System.Guid"),
                ("some", "42", "System.Nullable<Int32>"),
                ("none", "null", "System.Nullable<Int32>"),
                ("maybe", "9.99", "System.Nullable<System.Decimal>"),
                ("dow", "\"Friday (5)\"", "System.DayOfWeek"),
                ("noDay", "9", "System.DayOfWeek"),
                ("share", "\"Read, Delete (5)\"", "System.IO.FileShare"),
                ("small", "\"Least (-128)\"", "Values.Small"),
                ("half", "\"1.5\"", "System.Half"),
                ("big", "\"170141183460469231731687303715884105727\"", "System.Int128"),
                ("notANumber", "\"NaN\"", null),
                ("boxedPrice", "5.25", "System.Decimal"),
                ("boxedInt", "7", "System.Int32"),
                ("boxedDay", "\"Monday (1)\"", "System.DayOfWeek"),
                ("nothing", "null", null),
            ];
            Assert.AreEqual(
                string.Join("\n", expected.Select(e => $"{e.Name} = {e.Value} : {e.Type}")),
                string.Join("\n", expected.Select(e => variables.Single(v => v.GetProperty("name").GetString() == e.Name)).Select(v =>
                    $"{v.GetProperty("name").GetString()} = {(v.TryGetProperty("value", out JsonElement value) ? value.GetRawText() : "nothing")} : {(v.TryGetProperty("typeName", out JsonElement type) ? type.GetString() : null)}")));

            // A struct that is no single value: its type and its fields, a property by its name; in a box and in a T? too.
            foreach ((string name, string fields) in new[] { ("point", "X=3 Y=4"), ("boxedPoint", "X=3 Y=4"), ("where", "X=1 Y=2"), ("days", "[0]=\"Saturday (6)\" [1]=\"Sunday (0)\"") })
            {
                JsonElement variable = variables.Single(v => v.GetProperty("name").GetString() == name);
                Assert.IsFalse(variable.TryGetProperty("value", out _), $"{name} has no value of its own: {variable}");
                Assert.AreEqual(fields, string.Join(" ", variable.GetProperty("fields").EnumerateArray().Select(f => $"{f.GetProperty("name").GetString()}={f.GetProperty("value").GetRawText()}")), name);
            }
            JsonElement[] order = variables.Single(v => v.GetProperty("name").GetString() == "order").GetProperty("fields").EnumerateArray().ToArray();
            Assert.AreEqual("Id, Total, Note", string.Join(", ", order.Select(f => f.GetProperty("name").GetString())));
            Assert.AreEqual("99.95", order[1].GetProperty("value").GetRawText());

            // The program has another "nothing" and a "collected" in a block of its own, which this stop is not in (finding 161).
            Assert.IsFalse(variables.Any(v => v.GetProperty("name").GetString() == "collected"), "a local of another block");

            // The path's names are the shown ones.
            StringAssert.Contains(await session.ExpandAsync("order", ["Total"], "the decimal's parts", CancellationToken.None), "_lo64");
        }
        finally
        {
            session.Dispose();
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }

    // Finding 162: a collection's elements are its children, named as C# reaches them.
    [TestMethod]
    public async Task ACollection_ShowsItsElements()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int line = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// VALUES_HERE", StringComparison.Ordinal)) + 1;
        using var session = new EngineSteppingSession(new BoundedLogSink(64));
        string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll(), "values" }, cwd: null,
            source, line, hypothesis: "stops with the collections filled", env: null, CancellationToken.None);
        StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
        int pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
        try
        {
            JsonElement[] variables = JsonDocument.Parse(await session.InspectVariablesAsync(1, "elements, not internals", CancellationToken.None)).RootElement.GetProperty("variables").EnumerateArray().ToArray();
            foreach ((string name, int count, string children) in new[]
            {
                ("list", 3, "[0]=1 [1]=2 [2]=3"),
                ("prices", 2, "[\"tea\"]=12.5 [\"a/\\\"b\\\"\"]=9"),
                ("set", 2, "[#0]=\"x\" [#1]=\"y\""),
                ("byDay", 1, "[Friday (5)]=System.Collections.Generic.List<Int32>"),
                ("byPoint", 1, "[#0]=Entry<Values.Point, String>"),
                ("empty", 0, ""),
            })
            {
                JsonElement variable = variables.Single(v => v.GetProperty("name").GetString() == name);
                Assert.AreEqual(count, variable.GetProperty("count").GetInt32(), name);
                Assert.AreEqual(children, variable.TryGetProperty("fields", out JsonElement fields) ? string.Join(" ", fields.EnumerateArray().Select(f =>
                    $"{f.GetProperty("name").GetString()}={(f.TryGetProperty("value", out JsonElement value) || f.TryGetProperty("string", out value) ? value.GetRawText() : f.GetProperty("typeName").GetString())}")) : "", name);
            }
            foreach (string name in new[] { "many", "manyInArray" })
            {
                JsonElement variable = variables.Single(v => v.GetProperty("name").GetString() == name);
                Assert.AreEqual(200, variable.GetProperty("count").GetInt32(), name);
                Assert.AreEqual("[…136 more]", variable.GetProperty("fields").EnumerateArray().Last().GetProperty("name").GetString(), name);
                JsonElement past = JsonDocument.Parse(await session.ExpandAsync(name, ["[150]"], "an element past those shown", CancellationToken.None)).RootElement;
                Assert.AreEqual(150, past.GetProperty("value").GetInt32(), $"{name}: {past}");
                StringAssert.Contains(await session.ExpandAsync(name, ["[200]"], "none there", CancellationToken.None), "has no child '[200]'", name);
            }

            Assert.AreEqual(9m, JsonDocument.Parse(await session.ExpandAsync("prices", ["[\"a/\\\"b\\\"\"]"], "by its key", CancellationToken.None)).RootElement.GetProperty("value").GetDecimal());
            Assert.AreEqual(2, JsonDocument.Parse(await session.ExpandAsync("byDay", ["[Friday (5)]", "[1]"], "a list within", CancellationToken.None)).RootElement.GetProperty("value").GetInt32());
            StringAssert.Contains(await session.ExpandAsync("byPoint", ["[#0]", "key"], "the key that is no single value", CancellationToken.None), "\"X\"");
            StringAssert.Contains(await session.ExpandAsync("prices", ["[\"gone\"]"], "removed", CancellationToken.None), "has no child");
            StringAssert.Contains(await session.ExpandAsync("list", ["_items"], "the internals by name", CancellationToken.None), "Int32[]");
        }
        finally
        {
            session.Dispose();
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }

    [TestMethod]
    public async Task WhatARefRefersTo_IsShown()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int line = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// VALUES_BYREF", StringComparison.Ordinal)) + 1;
        using var session = new EngineSteppingSession(new BoundedLogSink(64));
        string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll(), "values" }, cwd: null,
            source, line, hypothesis: "stops in the method with two refs", env: null, CancellationToken.None);
        StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
        int pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
        try
        {
            string locals = await session.InspectVariablesAsync(1, "the caller's price and point", CancellationToken.None);
            JsonElement[] variables = JsonDocument.Parse(locals).RootElement.GetProperty("variables").EnumerateArray().ToArray();
            Assert.AreEqual("1234.50", variables.Single(v => v.GetProperty("name").GetString() == "price").GetProperty("value").GetRawText(), locals);
            Assert.AreEqual("X=3 Y=4", string.Join(" ", variables.Single(v => v.GetProperty("name").GetString() == "point").GetProperty("fields").EnumerateArray()
                .Select(f => $"{f.GetProperty("name").GetString()}={f.GetProperty("value").GetRawText()}")), locals);
        }
        finally
        {
            session.Dispose();
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }

    [TestMethod]
    public async Task AConditionOnADecimal_IsExact_AndALogMessageWritesValuesTheSame()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        string[] lines = File.ReadAllLines(source);
        int here = Array.FindIndex(lines, l => l.Contains("// VALUES_HERE", StringComparison.Ordinal)) + 1;
        int each = Array.FindIndex(lines, l => l.Contains("// VALUES_EACH", StringComparison.Ordinal)) + 1;
        var logs = new BoundedLogSink(64);
        using var session = new EngineSteppingSession(logs);
        string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll(), "values" }, cwd: null,
            source, here, hypothesis: "stops before the orders", env: null, CancellationToken.None);
        StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
        int pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
        try
        {
            // The totals are 98.6, 99 and 99.4: as whole numbers all three are 99.
            await session.SetBreakpointAsync(source, each, "each.Total == 99 && list.Count == 3 && prices.Count == 2 && manyInArray.Length > 199 && guidText.Length == 36", null, "{each.Id} {each.Total} {utc} {none}", "none", CancellationToken.None);
            string end = await session.ContinueAsync("only the second order is logged", waitForBreakpoint: true, CancellationToken.None);
            StringAssert.Contains(end, "processExited", end);
            Assert.AreEqual("2 99 2026-12-26T01:02:03Z null", string.Join("|", logs.Drain().Records.Select(l => l.Message)));
        }
        finally
        {
            session.Dispose();
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }
    // Finding 164: an enum's member goes by its name in a condition, checked against the value's type.
    [TestMethod]
    public async Task AConditionNamesAnEnumsMember()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        string[] lines = File.ReadAllLines(source);
        int here = Array.FindIndex(lines, l => l.Contains("// VALUES_HERE", StringComparison.Ordinal)) + 1;
        int each = Array.FindIndex(lines, l => l.Contains("// VALUES_EACH", StringComparison.Ordinal)) + 1;
        var logs = new BoundedLogSink(64);
        using var session = new EngineSteppingSession(logs);
        string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll(), "values" }, cwd: null,
            source, here, hypothesis: "stops before the loop", env: null, CancellationToken.None);
        StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
        int pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
        try
        {
            await session.SetBreakpointAsync(source, each,
                "each.Id == 1 && dow == DayOfWeek.Friday && dow != System.DayOfWeek.Monday && DayOfWeek.Monday < dow && dow == 5 && noDay > DayOfWeek.Saturday"
                + " && small == Small.Least && small < Values.Small.One && maybeDay == DayOfWeek.Friday && noDayAtAll != DayOfWeek.Friday && noDayAtAll == null"
                + " && visit.Day == DayOfWeek.Sunday && visit.Length == Visit.Kind.Long && visit.Computed == Kind.Short && maybeDay == dow",
                null, "{dow} {noDay} {share} {visit.Length} {maybeDay} {noDayAtAll}", "none", CancellationToken.None);
            await session.SetBreakpointAsync(source, each, "each.Id == 2 && dow == Small.One", null, null, null, CancellationToken.None);

            string wrong = await session.ContinueAsync("the wrong enum is told", waitForBreakpoint: true, CancellationToken.None);
            StringAssert.Contains(wrong, "conditionError", wrong);
            Assert.AreEqual("Friday (5) 9 Read, Delete (5) Long (200) Friday (5) null", logs.Peek().Records.First().Message);
            StringAssert.Contains(string.Join("|", logs.Peek().Records.Select(l => l.Message)), "'dow' is a System.DayOfWeek, not a Small");
        }
        finally
        {
            session.Dispose();
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }
}
