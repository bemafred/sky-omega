// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using SkyOmega.Mercury.Runtime;

namespace SkyOmega.Mercury.Hosting.Tests;

/// <summary>
/// The directory a test keeps the stores it serves in, deleted with it.
/// </summary>
/// <remarks>
/// A served store's attach socket is <c>mercury.sock</c> in the store's directory (ADR-068 D3), and a socket's path is
/// at most 107 bytes on Linux and 103 on macOS. macOS's own temporary directory is already 49 bytes
/// (<c>/var/folders/…/T/</c>), and a <see cref="TempPath"/> in it is about 50 more, so a store there has no socket. On
/// Linux and macOS the directory is a short one under <c>/tmp</c>; on Windows, where the attach pipe is named by the
/// store's name and has no path, it is a <see cref="TempPath"/>.
/// </remarks>
internal sealed class ServedStoresDirectory : IDisposable
{
    private readonly TempPath? _temp;

    public ServedStoresDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            _temp = TempPath.Test("served");
            _temp.Value.MarkOwnership();
            FullPath = _temp.Value.FullPath;
        }
        else
        {
            FullPath = Directory.CreateDirectory(Path.Combine("/tmp", $"mercury-{Guid.NewGuid():N}"[..16])).FullName;
        }
    }

    /// <summary>The directory's full path.</summary>
    public string FullPath { get; }

    public void Dispose()
    {
        if (_temp is { } temp)
            temp.Cleanup();
        else
            TempPath.SafeCleanup(FullPath);
    }
}
