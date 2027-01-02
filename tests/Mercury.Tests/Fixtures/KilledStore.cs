using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Canyala.Mercury.Tests.Fixtures;

/// <summary>The files of a store whose process has been killed.</summary>
/// <remarks>
/// On Linux a killed process's exit can be seen before its files are free. A store's files are mapped, and the kernel
/// lets go of them, and of their locks, when the last user of the process's memory map is done. Whoever reads
/// <c>/proc/&lt;pid&gt;/maps</c> at that moment is such a user. Measured on zbook 2027-01-02: with such readers 47 of 240
/// killed stores were still locked after WaitForExit, for 2 to 4 ms; with none, 0 of 120. In CI 53238984911 three tests
/// that opened the store at once found a file locked; who read the map there is not known.
/// </remarks>
internal static class KilledStore
{
    /// <summary>Returns when no process holds a file under <paramref name="storePath"/>. The process must have ended.</summary>
    /// <remarks>It waits for the locks themselves: flock without LOCK_NB returns when the holder's lock is gone. .NET
    /// takes the same lock for <see cref="FileShare.None"/>, but never waits for it. On Windows nothing is waited for.</remarks>
    public static void WaitUntilReleased(string storePath)
    {
        if (OperatingSystem.IsWindows()) return;

        foreach (var file in Directory.EnumerateFiles(storePath, "*", SearchOption.AllDirectories))
        {
            if (file.EndsWith(".sock", StringComparison.Ordinal)) continue;   // a socket can be neither opened nor locked

            var descriptor = Open(file, ReadOnly);
            if (descriptor < 0) throw new IOException($"{file} could not be opened: errno {Marshal.GetLastPInvokeError()}");
            try
            {
                while (Flock(descriptor, Exclusive) != 0)
                    if (Marshal.GetLastPInvokeError() != Interrupted)
                        throw new IOException($"{file} could not be locked: errno {Marshal.GetLastPInvokeError()}");
                _ = Flock(descriptor, Unlock);
            }
            finally { _ = Close(descriptor); }
        }
    }

    // The same values on Linux and macOS.
    private const int ReadOnly = 0, Exclusive = 2, Unlock = 8, Interrupted = 4;

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open(string path, int flags);

    [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static extern int Flock(int descriptor, int operation);

    [DllImport("libc", EntryPoint = "close")]
    private static extern int Close(int descriptor);
}
