#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0
#:property PublishAot=false
//
// DrHook.Engine probe 120 target — a program its debugger stops at a breakpoint, and that the probe then freezes.
//
// Arguments: <stop file>. Prints one line with its PID (on Windows the probe reads it to know the runtime is up), calls
// Probe120.Mark once, so that it is compiled before the debugger sets a breakpoint on it, and then calls Probe120.Beat
// every 20 ms until the stop file exists or 15 minutes have passed. Returns 0.

using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;

var started = Stopwatch.StartNew();
Console.WriteLine($"PROBE120_TARGET pid={Environment.ProcessId}");
Console.Out.Flush();
Probe120.Mark();
while (!File.Exists(args[0]) && started.Elapsed < TimeSpan.FromMinutes(15))
{
    Probe120.Beat();
    Thread.Sleep(20);
}
return 0;

static class Probe120
{
    [MethodImpl(MethodImplOptions.NoInlining)] public static void Beat() { }
    [MethodImpl(MethodImplOptions.NoInlining)] public static void Mark() { }
}
