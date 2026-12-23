#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 141's target: loads module i, and calls its one method, when the driver says i in the shared file; then says i back.
// Arguments: <directory of the modules> <number of modules> <shared file>.

using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Runtime.Loader;

int count = int.Parse(args[1], CultureInfo.InvariantCulture);
using MemoryMappedFile shared = MemoryMappedFile.CreateFromFile(   // opened for sharing: Windows refuses it otherwise
    new FileStream(args[2], FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite), null, 0, MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, leaveOpen: false);
using MemoryMappedViewAccessor said = shared.CreateViewAccessor();
Console.WriteLine("ready");   // RUNS_FROM_HERE
for (int i = 1; i <= count; i++)
{
    while (said.ReadInt32(0) < i) Thread.SpinWait(20);
    string name = $"M{i:D4}";
    AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(args[0], name + ".dll")).GetType(name)!.GetMethod("Run")!.Invoke(null, [i]);
    said.Write(4, i);
}
while (said.ReadInt32(0) <= count) Thread.Sleep(5);
