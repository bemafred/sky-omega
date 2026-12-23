// Layer 1 — the tools' descriptions are what an MCP client's model knows of them, and DRHOOK.md is what a person reads. Both go stale silently: on 2026-12-23
// drhook_threads had been built, and drhook_pause still sent its reader to the snapshot to see the threads. No test can read a text for its sense. This one holds what can be
// held: every tool that is named exists, every tool that exists is in the guide, and the tools for a halted program lead to drhook_threads.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModelContextProtocol.Server;
using SkyOmega.DrHook.Mcp;
using DescriptionAttribute = System.ComponentModel.DescriptionAttribute;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class ToolDescriptionsTest
{
    [TestMethod]
    public void EveryToolThatIsNamedExists_AndEveryToolIsInTheGuide()
    {
        Dictionary<string, string> tools = typeof(DrHookTools).GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.GetCustomAttribute<McpServerToolAttribute>() is not null)
            .ToDictionary(m => m.GetCustomAttribute<McpServerToolAttribute>()!.Name!,
                m => m.GetCustomAttribute<DescriptionAttribute>()!.Description + " " + string.Join(" ", m.GetParameters().Select(p => p.GetCustomAttribute<DescriptionAttribute>()?.Description)));

        string[] named = tools.SelectMany(t => Regex.Matches(t.Value, @"drhook_[a-z]+(_[a-z]+)*").Where(m => !tools.ContainsKey(m.Value)).Select(m => $"{t.Key} names {m.Value}")).ToArray();
        Assert.AreEqual(0, named.Length, $"A description names a tool that does not exist: {string.Join("; ", named)}");

        DirectoryInfo? repository = new(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "DRHOOK.md"))) repository = repository.Parent;
        string guide = File.ReadAllText(Path.Combine(repository!.FullName, "DRHOOK.md"));
        string[] missing = tools.Keys.Where(t => !guide.Contains($"| `{t}` |", StringComparison.Ordinal)).ToArray();
        Assert.AreEqual(0, missing.Length, $"DRHOOK.md's tables have no row for: {string.Join(", ", missing)}");
        StringAssert.Contains(guide, $"\n{tools.Count} tools. ", "DRHOOK.md says how many tools there are.");

        foreach (string tool in new[] { "drhook_attach", "drhook_pause", "drhook_snapshot", "drhook_locals" })
            StringAssert.Contains(tools[tool], "drhook_threads", $"{tool} leads to the tool that shows every thread at a stop.");
    }
}
