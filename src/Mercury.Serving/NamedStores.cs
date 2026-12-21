// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using SkyOmega.Mercury.Storage;

namespace SkyOmega.Mercury.Serving;

/// <summary>The stores that <c>--store</c> and <c>--attach</c> reach by their names.</summary>
public static class NamedStores
{
    /// <summary>Writes the names of the stores in <paramref name="directory"/>, and which of them a process holds. It
    /// opens none of them, and makes nothing.</summary>
    public static void Write(string directory, TextWriter output)
    {
        string[] stores = Directory.Exists(directory)
            ? [.. Directory.GetDirectories(directory).Where(QuadStorePool.Exists).Order(StringComparer.Ordinal)]
            : [];
        if (stores.Length == 0)
        {
            output.WriteLine($"There are no stores in {directory}.");
            return;
        }

        output.WriteLine($"Stores in {directory}:");
        var width = stores.Max(store => Path.GetFileName(store).Length);
        foreach (var store in stores)
            output.WriteLine(QuadStorePool.IsInUse(store)
                ? $"  {Path.GetFileName(store).PadRight(width)}  in use"
                : $"  {Path.GetFileName(store)}");
    }
}
