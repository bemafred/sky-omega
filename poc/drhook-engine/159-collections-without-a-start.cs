#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0
#:property PublishAot=false
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj

// Probe 159 — which collections come without their start event in a session of GC events, and when?
//
// Why: probe 156 on GitHub's runners, and NettraceReaderTests in CI, had sessions where some of 5 collections had no GCStart
// while their other events were there and none was lost (finding 156). By the source GCStart alone asks a setting of the whole provider first
// (ETW::GCLog::FireGcStart, eventtrace.cpp, v11.0.1), which the opening and the closing of a session write.
//
// What: this process opens a session of its own GC events, collects 5 times, closes it and reads the trace, one session after
// the other. In turn at once after the open, and 20 ms after it. For each session that lacks a start: which collections have
// one, and how long after the open's answer each ended.
//
// Hypothesis: the setting comes into force late, so the FIRST collections lack their start, and none does after 20 ms.
// Falsified by a session whose first collection has its start and a later one has not, or by a loss after 20 ms.
//
// Arguments: [seconds] (default 50). Run from anywhere.

using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Tracing;

int seconds = args.Length > 0 ? int.Parse(args[0], CultureInfo.InvariantCulture) : 50;
Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, .NET {Environment.Version}, {Environment.ProcessorCount} cores");
var client = new DiagnosticsClient(Environment.ProcessId);
int[] sessions = new int[2], lacking = new int[2], first = new int[2], other = new int[2];
var ran = Stopwatch.StartNew();
for (int round = 0; ran.Elapsed.TotalSeconds < seconds; round++)
{
    int late = round % 2;
    using var trace = new MemoryStream();
    var ended = new List<double>();
    int before;
    using (EventPipeSession session = client.StartEventPipeSession(new EventPipeProvider("Microsoft-Windows-DotNETRuntime", EventLevel.Informational, 0x1), requestRundown: false, circularBufferMB: 4))
    {
        long answered = Stopwatch.GetTimestamp();
        Task copied = session.EventStream.CopyToAsync(trace);
        if (late == 1) Thread.Sleep(20);
        before = GC.CollectionCount(0);
        for (int n = 0; n < 5; n++) { GC.Collect(n % 3); ended.Add(Stopwatch.GetElapsedTime(answered).TotalMilliseconds); }
        session.Stop();
        await copied;
    }
    var starts = new HashSet<int>();
    var ends = new SortedSet<int>();
    using (var source = new EventPipeEventSource(new MemoryStream(trace.ToArray())))
    {
        source.Clr.GCStart += e => starts.Add(e.Count);
        source.Clr.GCStop += e => ends.Add(e.Count);
        source.Process();
    }
    sessions[late]++;
    if (ends.All(starts.Contains) && ends.Count >= 5) continue;
    lacking[late]++;
    int[] without = [.. ends.Where(c => !starts.Contains(c))];
    bool onlyFirst = ends.Count >= 5 && ends.Take(without.Length).SequenceEqual(without);
    if (onlyFirst) first[late]++; else other[late]++;
    if (lacking[late] <= 12)
        Console.WriteLine($"  {(late == 1 ? "20 ms after" : "at once")}, session {round}: {string.Join(' ', ends.Select(c => starts.Contains(c) ? "start" : "NONE"))}; the collections returned {string.Join(", ", ended.Select(m => m.ToString("F2", CultureInfo.InvariantCulture)))} ms after the open");
}
for (int late = 0; late < 2; late++)
    Console.WriteLine($"RESULT collecting {(late == 1 ? "20 ms after the open" : "at once")}: {lacking[late]} of {sessions[late]} sessions lacked a start or an end; in {first[late]} only the first collections, in {other[late]} otherwise");
return 0;
