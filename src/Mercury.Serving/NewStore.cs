// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using SkyOmega.Mercury.Abstractions;
using SkyOmega.Mercury.Storage;

namespace SkyOmega.Mercury.Serving;

/// <summary>A store given by its name that does not exist (<see cref="QuadStorePool.Exists"/>). A name mistyped would
/// open a new, empty store, so a tool that a person starts asks before it makes one (ADR-065 D7).</summary>
public static class NewStore
{
    /// <summary>
    /// Whether the store is to be made: asked on <paramref name="output"/>, and answered by the next line of
    /// <paramref name="answers"/>, <c>y</c> or <c>yes</c>. With nobody to ask it is not, and the output says that
    /// <c>--create</c> makes it.
    /// </summary>
    /// <param name="name">The name given.</param>
    /// <param name="path">The directory the store would have.</param>
    /// <param name="profile">The profile it would have.</param>
    /// <param name="answers">Where the user answers; null when nobody does, as in a script.</param>
    /// <param name="output">Where the question goes.</param>
    public static bool IsWanted(string name, string path, StoreProfile profile, TextReader? answers, TextWriter output)
    {
        if (answers is null)
        {
            output.WriteLine($"Error: There is no store '{name}' at {path}.");
            output.WriteLine($"With --create it is made, with the {profile} profile. mercury --list names the stores there are.");
            return false;
        }

        output.WriteLine($"There is no store '{name}' at {path}.");
        output.Write($"Make it, with the {profile} profile? [y/N] ");
        output.Flush();
        if (answers.ReadLine()?.Trim().ToLowerInvariant() is "y" or "yes")
            return true;
        output.WriteLine("No store was made. mercury --list names the stores there are.");
        return false;
    }
}
