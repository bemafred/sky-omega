#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0
//
// Checks that every fixed sleep in the tests, and in the programs they run, says what its time stands for.
//
// Order is shown by events, not by time: a test that sleeps "until the target runs" or "until the wait has begun" fails
// on a machine that is slower than the sleep, and a longer sleep only moves the failure. About eleven commits from
// 2026-11-21 to 2026-12-27 mended such tests one by one in DrHook. Eleven of Mercury's could fail the other way: on a
// slow machine they passed without the rule they test, and nothing would have said so. CI runs this, so that the next
// one is seen when it is written.
//
// A Thread.Sleep or Task.Delay needs a comment on its line, or on the line above, with one of these reasons:
//   // time: asks again                     a pause between two looks; the condition it looks for decides, not the pause
//   // time: is tested, <what>              the time itself is what the test is about
//   // time: the program's own, <what>      what the program under test does meanwhile; no test may count on how long
//   // time: room for a fault, <which>      a fault may show in it; without the fault the test is green however long it takes
// There is no reason for "until something has happened": let the program say that it has happened, and wait for that.
// A sleep without end (Timeout.Infinite) waits for no time and needs none. Waits with a limit (Wait, WaitForExit) are not
// looked at: a limit that is passed must only ever mean "no answer".
//
// Usage (from anywhere in the repository):  dotnet run tools/check-test-waits.cs
// Exit codes: 0 every one has its reason; 1 some have not (each printed); 2 SkyOmega.sln not found.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

string? root = Directory.GetCurrentDirectory();
while (root is not null && !File.Exists(Path.Combine(root, "SkyOmega.sln")))
    root = Path.GetDirectoryName(root);
if (root is null)
{
    Console.WriteLine("SkyOmega.sln not found in this directory or above it.");
    return 2;
}

var sleep = new Regex(@"\b(Thread\.Sleep|Task\.Delay)\s*\((?!\s*Timeout\.Infinite)");
var reason = new Regex(@"//.*\btime: (asks again|(is tested|the program's own|room for a fault), \S)");
var text = new Regex(@"""(\\.|[^""\\])*""");   // a sleep named in a string, as a test does that looks for its line, is not one

var problems = new List<string>();
int found = 0;
foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "tests"), "*.cs", SearchOption.AllDirectories)
             .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
             .Order(StringComparer.Ordinal))
{
    string[] lines = File.ReadAllLines(file);
    for (int i = 0; i < lines.Length; i++)
    {
        if (!sleep.IsMatch(text.Replace(lines[i], "").Split("//")[0])) continue;
        found++;
        bool above = i > 0 && lines[i - 1].TrimStart().StartsWith("//", StringComparison.Ordinal) && reason.IsMatch(lines[i - 1]);
        if (!above && !reason.IsMatch(lines[i]))
            problems.Add($"{Path.GetRelativePath(root, file).Replace('\\', '/')}:{i + 1}: {lines[i].Trim()}");
    }
}

foreach (string problem in problems)
    Console.WriteLine(problem);
Console.WriteLine(problems.Count == 0
    ? $"OK: each of the {found} fixed sleeps in the tests says what its time stands for."
    : $"{problems.Count} of {found} fixed sleeps do not say what their time stands for. Does it stand for \"this has happened by now\"? Then let the program say so, and wait for that. Otherwise give the reason in a comment: see tools/check-test-waits.cs.");
return problems.Count == 0 ? 0 : 1;
