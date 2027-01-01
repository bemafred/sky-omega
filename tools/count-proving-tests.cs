#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0
//
// Counts how often each proving test passed, on each platform, and says which have come through.
//
// A new DrHook integration test carries TestCategory("Proving") and is kept out of the gate (test.yml) until it has
// passed every time in the proving workflow (drhook-proving.yml), which runs the proving tests many times on the six
// runners. This reads the result files of those passes and writes one table.
//
// It takes the folder with the results: one folder for each job, named for its platform and its targets' .NET, and in
// it one TRX file for each pass (pass-1.trx, pass-2.trx, ...). A pass that left no result file was ended before it
// could write one, by a crash of the test host or a time limit: no test is known to have passed in it, and it is listed.
//
// A test has come through when every job has the asked number of passes of it, and no other outcome. One that a platform
// skips has no passes there, so such a test is judged by reading the table, not by this program.
//
// Usage:  dotnet run tools/count-proving-tests.cs -- <folder> <passes asked for> <jobs asked for>
// Writes to the file named by GITHUB_STEP_SUMMARY when that is set, and always to its own output.
// Exit codes: 0 the results were counted, whatever they say; 1 there are none; 2 wrong arguments.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;

if (args.Length != 3
    || !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out int asked)
    || !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out int jobsAsked))
{
    Console.WriteLine("Usage: dotnet run tools/count-proving-tests.cs -- <folder> <passes asked for> <jobs asked for>");
    return 2;
}

XNamespace trx = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
var results = new List<(string Job, int Pass, string Test, string Outcome, string Message)>();
var withoutResult = new List<(string Job, int Pass)>();
string[] jobs = Directory.Exists(args[0]) ? Directory.GetDirectories(args[0]).Order(StringComparer.Ordinal).ToArray() : [];

foreach (string folder in jobs)
{
    string job = Path.GetFileName(folder);
    for (int pass = 1; pass <= asked; pass++)
    {
        string file = Path.Combine(folder, $"pass-{pass.ToString(CultureInfo.InvariantCulture)}.trx");
        if (!File.Exists(file)) { withoutResult.Add((job, pass)); continue; }

        XDocument document = XDocument.Load(file);
        // A row's result is named by its display name alone, so the method comes from the test's definition.
        Dictionary<string, string> methods = document.Descendants(trx + "UnitTest")
            .ToDictionary(test => test.Attribute("id")!.Value, test => test.Element(trx + "TestMethod")!.Attribute("name")!.Value);
        foreach (XElement result in document.Descendants(trx + "UnitTestResult"))
        {
            string method = methods[result.Attribute("testId")!.Value];
            string name = result.Attribute("testName")!.Value;
            string message = result.Descendants(trx + "Message").FirstOrDefault()?.Value.ReplaceLineEndings(" ").Trim() ?? "";
            results.Add((job, pass, name.StartsWith(method, StringComparison.Ordinal) ? name : $"{method} ({name})",
                result.Attribute("outcome")!.Value, message));
        }
    }
}

if (results.Count == 0)
{
    Console.WriteLine("No result file was found: no proving test ran.");
    return 1;
}

var summary = new StringBuilder();
summary.AppendLine($"### Proving tests, {asked} passes asked for on each of {jobsAsked} jobs");
summary.AppendLine();
summary.AppendLine("Each cell: passed, and what else it ended as.");
summary.AppendLine();
string[] columns = jobs.Select(folder => Path.GetFileName(folder)).ToArray();
summary.AppendLine($"| Test | {string.Join(" | ", columns)} | Came through |");
summary.AppendLine($"|---|{string.Concat(Enumerable.Repeat("---|", columns.Length))}---|");
foreach (var test in results.GroupBy(result => result.Test).OrderBy(group => group.Key, StringComparer.Ordinal))
{
    var cells = new List<string>();
    foreach (string job in columns)
    {
        var here = test.Where(result => result.Job == job).ToArray();
        string others = string.Concat(here.Where(result => result.Outcome != "Passed").GroupBy(result => result.Outcome)
            .OrderBy(group => group.Key, StringComparer.Ordinal).Select(group => $", {group.Count()} {group.Key}"));
        cells.Add($"{here.Count(result => result.Outcome == "Passed")}{others}");
    }
    bool through = columns.Length == jobsAsked && test.Count() == asked * jobsAsked && test.All(result => result.Outcome == "Passed");
    summary.AppendLine($"| `{test.Key}` | {string.Join(" | ", cells)} | {(through ? "yes" : "no")} |");
}

if (columns.Length != jobsAsked)
{
    summary.AppendLine();
    summary.AppendLine($"Only {columns.Length} of {jobsAsked} jobs left results.");
}
foreach (var job in withoutResult.GroupBy(missing => missing.Job))
{
    summary.AppendLine();
    summary.AppendLine($"{job.Key}: no result file from pass {string.Join(", ", job.Select(missing => missing.Pass))}.");
}
summary.AppendLine();
foreach (var result in results.Where(result => result.Outcome != "Passed"))
    summary.AppendLine($"- {result.Job}, pass {result.Pass}, {result.Outcome}: `{result.Test}`: {result.Message}");

Console.Write(summary);
string? target = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY");
if (!string.IsNullOrEmpty(target))
    File.AppendAllText(target, summary.ToString());
return 0;
