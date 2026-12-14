// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using SkyOmega.Mercury.Runtime.IO;

namespace SkyOmega.Mercury.Serving;

/// <summary>What <c>mercury --attach</c> attaches to: a Mercury process that serves its REPL on a pipe.</summary>
/// <param name="Description">The process, as the client names it to the user.</param>
/// <param name="PipeName">Its pipe.</param>
public sealed record AttachTarget(string Description, string PipeName)
{
    /// <summary>
    /// The target named: <c>mcp</c> (in any case) for the server of the default store, <c>mcp</c>, and any other target
    /// for the pipe of that name, as it is. The CLI hosts no pipe, so there is no <c>cli</c> target (ADR-065 D7).
    /// </summary>
    public static AttachTarget Named(string target) =>
        string.Equals(target, "mcp", StringComparison.OrdinalIgnoreCase)
            ? ServerOf(MercuryPaths.Store("mcp"))
            : new(target, target);

    /// <summary>
    /// The process that serves the store at <paramref name="storePath"/>, on the store's attach pipe
    /// (<see cref="MercuryPorts.StorePipeName"/>; ADR-065 D7, ADR-068 D3). One process holds a store, mercury-mcp or
    /// mercuryd, and the client does not know which, so it names the store.
    /// </summary>
    public static AttachTarget ServerOf(string storePath) =>
        new($"the server of {Path.TrimEndingDirectorySeparator(Path.GetFullPath(storePath))}",
            MercuryPorts.StorePipeName(storePath));
}
