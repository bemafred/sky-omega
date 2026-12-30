// Layer 1 — INTEGRATION TEST: a program's variables have the names and the values their author gave them, wherever the compiler keeps them (finding 173).
//
// The compiler moves the variables of async methods, iterators and lambdas, and those a lambda uses of the method around it, into objects it makes. Until
// 2026-12-27 drhook_locals showed those objects: in an async method one variable, `this`, with `<said>5__2` inside it. A condition on `said` was refused,
// and a parameter that a lambda uses was shown with the value it had at the call. The lines marked SEE in the snapshot target's Written.cs say what is there.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Mcp;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class AsWrittenTest
{
    // A Debug build has everything its source says. An optimized one has lost variables, and places to stop, but what is told of it is as true.
    [TestMethod]
    [DataRow(false, DisplayName = "a Debug build: each line has the variables its author wrote")]
    [DataRow(true, DisplayName = "an optimized build: nothing that is told is untrue")]
    public async Task TheVariablesOfEachMarkedLine_AreThoseItsAuthorWrote(bool optimized)
    {
        string source = Path.Combine(Path.GetDirectoryName(IntegrationTargetPaths.SnapshotTargetSource())!, "Written.cs");
        string[] text = File.ReadAllLines(source);
        var says = new Dictionary<int, List<(string Name, string? Value, bool Around)>>();
        for (int i = 0; i < text.Length; i++)
            if (text[i].IndexOf("   // SEE ", StringComparison.Ordinal) is >= 0 and int at)
                says[i + 1] = Regex.Matches(text[i][(at + 10)..], """(\^?)(\w+)(?:=("[^"]*"|\S+))?""")
                    .Select(m => (m.Groups[2].Value, m.Groups[3].Success ? m.Groups[3].Value : null, m.Groups[1].Length > 0)).ToList();
        Assert.AreEqual(39, says.Count, "The marked lines of Written.cs, read as this test reads them.");

        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), Path.Combine(Path.GetTempPath(), $"drhook-test-{Guid.NewGuid():N}.ndjson"));
        var tools = new DrHookTools(supervisor);
        int first = Array.FindIndex(text, l => l.Contains("await shop.SellAsync(2", StringComparison.Ordinal)) + 1;
        string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), ["exec", optimized ? IntegrationTargetPaths.OptimizedTargetDll() : IntegrationTargetPaths.SnapshotTargetDll(), "as-written"],
            source, first, "stops before the first of the marked lines",
            // The optimized build is one the runtime compiles in tiers, as it does unless told otherwise: a small method's first code is its own, and its
            // lines are reached. Compiled without tiers it is built into its caller at once, and of that the runtime says nothing. The Linux arm64
            // test job runs without tiers (finding 178), so the launch says which it is about.
            env: optimized ? ["DOTNET_TieredCompilation=1"] : null);
        StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", launch);
        await tools.BreakClear("source");

        // Of a Debug build each line's condition has the values too: a wrong one never stops there, and a name that is not known stops as a fault.
        var breakpoints = new Dictionary<int, int>();
        foreach ((int line, var variables) in says)
        {
            string condition = string.Join(" && ", variables.Where(v => v.Value is not null).Select(v => $"{v.Name} == {v.Value}"));
            breakpoints[line] = JsonDocument.Parse(await tools.BreakSource(source, line, optimized || condition.Length == 0 ? null : condition)).RootElement.GetProperty("id").GetInt32();
        }

        var wrong = new List<string>();
        int told = 0;
        while (true)
        {
            string stop = await tools.Continue("the next marked line that is reached for the first time");
            JsonElement reply = JsonDocument.Parse(stop).RootElement;
            if (reply.GetProperty("stoppedReason").GetString() == "processExited") break;
            // Optimized code has no place for some of the lines, and says so as it is compiled (finding 174).
            if (optimized && reply.GetProperty("stoppedReason").GetString() == "breakpointWithoutPlace")
            {
                Assert.IsTrue(says.Remove(int.Parse(Regex.Match(reply.GetProperty("prompt").GetString()!, @"at Written\.cs:(\d+),").Groups[1].Value)), stop);
                continue;
            }
            int line = int.Parse(Regex.Match(reply.GetProperty("currentState").GetProperty("topFrame").GetString()!, @":(\d+)$").Groups[1].Value);
            Assert.AreEqual("breakpoint", reply.GetProperty("stoppedReason").GetString(), $"line {line}, {text[line - 1].Trim()}: {stop} {tools.DrainLog()}");
            Assert.IsTrue(says.Remove(line, out var expected), $"A second stop at line {line}: {stop}");
            await tools.BreakRemove(breakpoints[line]);

            JsonElement[] listed = JsonDocument.Parse(await tools.Locals("what the line says", depth: 0)).RootElement.GetProperty("variables").EnumerateArray().ToArray();
            foreach ((string name, string? value, bool around) in expected)
            {
                JsonElement[] found = listed.Where(v => v.GetProperty("name").GetString() == name).ToArray();
                if (found.Length == 0 || found[0].TryGetProperty("notAvailable", out _))
                {
                    if (!optimized) wrong.Add($"{line}: no {name}");
                    continue;
                }
                told++;
                if (found.Length > 1) wrong.Add($"{line}: {found.Length} of {name}");
                string shown = found[0].TryGetProperty("string", out JsonElement s) ? $"\"{s.GetString()}\"" : found[0].TryGetProperty("value", out JsonElement v) ? v.GetRawText() : "";
                if (value is not null && shown != value) wrong.Add($"{line}: {name} is {shown}, not {value}");
                if (found[0].GetProperty("scope").GetString() == "captured" != around) wrong.Add($"{line}: the scope of {name} is {found[0].GetProperty("scope").GetString()}");
                if (found[0].TryGetProperty("typeName", out JsonElement type) && type.GetString()!.StartsWith('<')) wrong.Add($"{line}: {name} is {type.GetString()}");
            }
            wrong.AddRange(listed.Select(v => v.GetProperty("name").GetString()!).Where(n => expected.All(e => e.Name != n)).Select(n => $"{line}: {n} is not in scope"));
        }

        Assert.AreEqual("", string.Join("; ", wrong));
        Assert.AreEqual("", string.Join(", ", says.Keys), "The marked lines that were never reached with the values they say, and of which nothing was said.");
        Assert.IsTrue(told > (optimized ? 60 : 120), $"{told} variables were told: the test has seen what it is for.");
    }

    [TestMethod]
    public async Task AVariableIsExpandedByTheNameItIsShownWith_AndEachFrameHasItsOwn()
    {
        string source = Path.Combine(Path.GetDirectoryName(IntegrationTargetPaths.SnapshotTargetSource())!, "Written.cs");
        string[] text = File.ReadAllLines(source);
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), Path.Combine(Path.GetTempPath(), $"drhook-test-{Guid.NewGuid():N}.ndjson"));
        var tools = new DrHookTools(supervisor);
        int lambda = Array.FindIndex(text, l => l.Contains("return start + _sold;", StringComparison.Ordinal)) + 1;
        string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), ["exec", IntegrationTargetPaths.SnapshotTargetDll(), "as-written"], source, lambda, "stops in an async lambda that uses `this`");
        StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", launch);

        string shop = await tools.Expand("this", "the shop of the method around the lambda");
        Assert.IsTrue(JsonDocument.Parse(shop).RootElement.GetProperty("children").EnumerateArray().Any(c => c.GetProperty("name").GetString() == "_sold" && c.GetProperty("value").GetInt32() == 11), shop);
        StringAssert.Contains(await tools.Expand("start", "a variable of the method around"), "'start' is 5, a value with no children.");
        StringAssert.Contains(await tools.Expand("nosuch", "a name that is not there"), "There is no variable 'nosuch' at this stop. There are: start, this.");
        // What the compiler made is there for whoever asks for it.
        string machine = await tools.Expand("arg0", "the state machine that runs the lambda");
        Assert.IsTrue(JsonDocument.Parse(machine).RootElement.GetProperty("children").EnumerateArray().Any(c => c.GetProperty("name").GetString() == "<>4__this"), machine);

        // A lambda in a lambda in a method, called by an async one: each has what its author sees there, also where it waits for the one it called.
        int deepest = Array.FindIndex(text, l => l.Contains("return f;", StringComparison.Ordinal)) + 1;
        StringAssert.Contains(await tools.BreakSource(source, deepest), "\"status\": \"added\"");
        StringAssert.Contains(await tools.Continue("stops in the inner lambda"), $"Written.cs:{deepest}\"");
        var frames = new List<string>();
        for (int frame = 0; frame < 4; frame++)
            frames.Add(string.Join(" ", JsonDocument.Parse(await tools.Locals("the frame's own", depth: 0, frame: frame)).RootElement.GetProperty("variables").EnumerateArray()
                .Select(v => v.GetProperty("name").GetString() + (v.TryGetProperty("value", out JsonElement value) ? $"={value}" : "")).Order(StringComparer.Ordinal)));
        Assert.AreEqual("a=1 b=5 c=2 d=7 e=3 f=18 | a=1 b=5 c=2 d=7 inner | a=1 b=5 i=5 outer total=0 | shop sold=11", string.Join(" | ", frames));
        StringAssert.Contains(await tools.Stop("ends as any launched target"), "\"status\": \"stopped\"");
    }
}
