#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0
//
// Counts the tests of a run that ended inconclusive by a known cause, and writes the count to the job's summary.
//
// Some failures have a cause that is known and is not ours to mend: a fault in .NET's debugging library, say. A test
// that meets one, and whose session names it, ends inconclusive and says so in fixed words (Martin, 2027-01-01). Every
// other failure stays a failure; nothing is run again and no platform is excused. An inconclusive test is printed as a
// skipped one, among some two hundred that are skipped for other reasons, so nobody would see one of these causes grow.
// This puts them in the summary of each CI job, by finding.
//
// The words are DrHook's: KnownCause.Words in tests/DrHook.Engine.IntegrationTests/KnownCause.cs. A test's message is
// the words, then " (finding N): ", then what the session said. This reads what `dotnet test` printed, where such a test
// is two lines or more, once the colours are taken away:
//   skipped <the test's name>
//     Assert.Inconclusive. Known cause, not DrHook's to mend (finding 180): <text>
// A change to the words there must be made here too.
//
// It takes the folder where the workflow kept each pass's output (.github/workflows/test.yml), one file a pass. A pass
// without its closing "Test run summary" was cut short (a time limit, a cancel): its count is of what it got to print.
// The result of the job is not this program's to change: it ends with 0 whatever it finds.
//
// Usage:  dotnet run tools/count-known-causes.cs -- <folder with the passes' output>
// Writes to the file named by GITHUB_STEP_SUMMARY when that is set, and always to its own output.
// Exit codes: 0 always when given a folder; 2 no folder given.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

if (args.Length != 1)
{
    Console.WriteLine("Usage: dotnet run tools/count-known-causes.cs -- <folder with the passes' output>");
    return 2;
}

var skipped = new Regex(@"^skipped (.+)$");
var known = new Regex(@"^\s*Assert\.Inconclusive\. Known cause, not DrHook's to mend \(finding (\d+)\): (.*)$");
var nextTest = new Regex(@"^(skipped|failed|passed) ");
var colour = new Regex(@"\x1b\[[0-9;]*[A-Za-z]");   // dotnet test colours the word, on a CI runner too

var met = new List<(int Finding, string Pass, string Test, string Message)>();
var cutShort = new List<string>();
string[] files = Directory.Exists(args[0])
    ? Directory.GetFiles(args[0], "*.txt").Order(StringComparer.Ordinal).ToArray()
    : [];

foreach (string file in files)
{
    string pass = Path.GetFileNameWithoutExtension(file);
    string[] lines = File.ReadAllLines(file).Select(line => colour.Replace(line, "")).ToArray();
    if (!lines.Any(line => line.StartsWith("Test run summary:", StringComparison.Ordinal)))
        cutShort.Add(pass);

    for (int i = 0; i + 1 < lines.Length; i++)
    {
        Match test = skipped.Match(lines[i]);
        if (!test.Success) continue;
        Match cause = known.Match(lines[i + 1]);
        if (!cause.Success) continue;

        // The message runs on until an empty line, the line that says which test project it is from, or the next test.
        var message = new StringBuilder(cause.Groups[2].Value.Trim());
        for (int j = i + 2; j < lines.Length; j++)
        {
            string more = lines[j].Trim();
            if (more.Length == 0 || more.StartsWith("from ", StringComparison.Ordinal) || nextTest.IsMatch(lines[j])) break;
            message.Append(' ').Append(more);
        }
        met.Add((int.Parse(cause.Groups[1].Value), pass, test.Groups[1].Value.Trim(), message.ToString()));
    }
}

var summary = new StringBuilder();
summary.AppendLine("### Tests that ended inconclusive by a known cause");
summary.AppendLine();
if (files.Length == 0)
    summary.AppendLine("No test output was kept: the tests did not start.");
else if (met.Count == 0)
    summary.AppendLine("None.");
else
{
    summary.AppendLine("| Finding | Tests |");
    summary.AppendLine("|---|---|");
    foreach (var finding in met.GroupBy(m => m.Finding).OrderBy(g => g.Key))
        summary.AppendLine($"| {finding.Key} | {finding.Count()} |");
    summary.AppendLine();
    foreach (var m in met.OrderBy(m => m.Finding).ThenBy(m => m.Pass, StringComparer.Ordinal))
        summary.AppendLine($"- Finding {m.Finding}, {m.Pass}: `{m.Test}`: {m.Message}");
}
foreach (string pass in cutShort)
{
    summary.AppendLine();
    summary.AppendLine($"The {pass} was cut short, so this counts only what it got to print.");
}

Console.Write(summary);
string? target = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY");
if (!string.IsNullOrEmpty(target))
    File.AppendAllText(target, summary.ToString());
return 0;
