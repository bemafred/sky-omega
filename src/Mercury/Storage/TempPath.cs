using System.Diagnostics;

namespace Canyala.Mercury.Storage;

/// <summary>
/// Provides standardized temporary path generation for Mercury projects.
/// All paths use the "mercury-" prefix for easy identification and cleanup.
/// </summary>
/// <remarks>
/// <para>
/// To clean up all Mercury temp files manually:
/// <code>rm -rf /tmp/mercury-*</code>
/// Or programmatically via <see cref="CleanupAll"/>.
/// </para>
/// <para>
/// For crash-safe cleanup, use <see cref="MarkOwnership"/> after creating a temp path,
/// then call <see cref="CleanupStale"/> at startup. This ensures only directories from
/// terminated processes are cleaned up, never active ones.
/// </para>
/// </remarks>
internal readonly record struct TempPath
{
    private const string Prefix = "mercury";
    private const string LockFileName = ".mercury.lock";

    /// <summary>
    /// How far apart two readings of one process's start time may be, in the units of
    /// <see cref="DateTime.ToFileTimeUtc"/>: one second.
    /// </summary>
    /// <remarks>
    /// On Linux, .NET gives a process's start time as the boot time plus the kernel's count since boot, and each process
    /// computes the boot time itself. So another process reads the owner's start time a little off the value the owner
    /// wrote: measured on zbook, 2026-11-21, 20 of 20 readings were 0.47 to 0.62 ms off. Compared for equality, every
    /// owner that was alive was taken for gone, and a test run's sweep deleted another test project's directories while
    /// they were used (CI 44891150639 and 44892395960, Linux arm64). A process ID given again to another process is told
    /// by a start time further off than this: its first owner has ended, and the system has gone through its other IDs.
    /// The clock's own adjustments while the owner runs move the reading too, slowly; an owner taken for alive keeps its
    /// directory, which is the side this errs on.
    /// </remarks>
    private static readonly long SameStartTolerance = TimeSpan.FromSeconds(1).Ticks;

    /// <summary>
    /// The full path to the temporary file or directory.
    /// </summary>
    public string FullPath { get; }

    private TempPath(string category, string name, bool unique, string? extension)
    {
        var suffix = unique ? $"-{Guid.NewGuid():N}" : "";
        var path = Path.Combine(Path.GetTempPath(), $"{Prefix}-{category}-{name}{suffix}");
        FullPath = extension != null ? path + extension : path;
    }

    /// <summary>
    /// Creates a temp path for test isolation.
    /// Pattern: mercury-test-{name}-{guid}
    /// </summary>
    public static TempPath Test(string name) => new("test", name, unique: true, extension: null);

    /// <summary>
    /// Creates a temp path for benchmark isolation.
    /// Pattern: mercury-bench-{name}-{guid}
    /// </summary>
    public static TempPath Benchmark(string name) => new("bench", name, unique: true, extension: null);

    /// <summary>
    /// Creates a temp path for examples (deterministic, no guid).
    /// Pattern: mercury-example-{name}
    /// </summary>
    public static TempPath Example(string name) => new("example", name, unique: false, extension: null);

    /// <summary>
    /// Creates a temp path for CLI runtime sessions.
    /// Pattern: mercury-cli-{name}-{guid}
    /// </summary>
    public static TempPath Cli(string name) => new("cli", name, unique: true, extension: null);

    /// <summary>
    /// Creates a temp path with a custom category.
    /// Pattern: mercury-{category}-{name}[-{guid}]
    /// </summary>
    /// <param name="category">Category prefix (e.g., "custom", "cache")</param>
    /// <param name="name">Descriptive name for the temp path</param>
    /// <param name="unique">If true, appends a GUID for isolation</param>
    public static TempPath Create(string category, string name, bool unique = true) =>
        new(category, name, unique, extension: null);

    /// <summary>
    /// Returns a new TempPath with the specified file extension appended.
    /// </summary>
    public TempPath WithExtension(string extension) =>
        new(this.FullPath + extension);

    // Private constructor for WithExtension
    private TempPath(string fullPath) => FullPath = fullPath;

    /// <summary>
    /// Ensures the path is clean by deleting any existing file or directory.
    /// </summary>
    public void EnsureClean()
    {
        if (Directory.Exists(FullPath))
            Directory.Delete(FullPath, recursive: true);
        if (File.Exists(FullPath))
            File.Delete(FullPath);
    }

    /// <summary>
    /// Cleans up the file or directory at this path if it exists.
    /// </summary>
    public void Cleanup()
    {
        try
        {
            if (Directory.Exists(FullPath))
                Directory.Delete(FullPath, recursive: true);
            else if (File.Exists(FullPath))
                File.Delete(FullPath);
        }
        catch (IOException)
        {
            // Ignore cleanup failures (file in use, etc.)
        }
    }

    /// <summary>
    /// Safely cleans up a directory or file, handling Windows file locking issues.
    /// Forces GC to release memory-mapped handles, then deletes with retry.
    /// If cleanup still fails, the path is left for <see cref="CleanupStale"/> at next startup.
    /// </summary>
    /// <param name="path">Path to the directory or file to clean up</param>
    /// <param name="maxRetries">Maximum retry attempts (default 3)</param>
    /// <remarks>
    /// This method is designed for parallel test execution where memory-mapped files
    /// may briefly hold handles after disposal. The GC.Collect() forces handle release,
    /// and the retry loop handles brief Windows file system delays.
    /// </remarks>
    public static void SafeCleanup(string path, int maxRetries = 3)
    {
        if (string.IsNullOrEmpty(path))
            return;

        if (!Directory.Exists(path) && !File.Exists(path))
            return;

        // Force GC to release memory-mapped file handles (critical on Windows)
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        for (int attempt = 0; attempt < maxRetries; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                    Directory.Delete(path, recursive: true);
                else if (File.Exists(path))
                    File.Delete(path);
                return; // Success
            }
            catch (IOException) when (attempt < maxRetries - 1)
            {
                // Brief pause before retry - Windows often releases handles after short delay
                Thread.Sleep(50 * (attempt + 1));
            }
            catch (IOException)
            {
                // Final attempt failed - leave for CleanupStale at next startup
                // This is safe because TempPath.Test() uses unique GUIDs
            }
            catch (UnauthorizedAccessException)
            {
                // Permission issue - leave for CleanupStale
            }
        }
    }

    /// <summary>
    /// Creates the directory and writes a lock file marking ownership by the current process.
    /// The lock file contains the process ID and start time, enabling <see cref="CleanupStale"/>
    /// to safely identify and remove directories from terminated processes.
    /// </summary>
    /// <remarks>
    /// Call this immediately after obtaining a TempPath to establish ownership.
    /// This enables bulletproof cleanup that never deletes active directories,
    /// even during long-running benchmarks or parallel test executions.
    /// </remarks>
    public void MarkOwnership()
    {
        Directory.CreateDirectory(FullPath);
        var lockFile = Path.Combine(FullPath, LockFileName);
        var process = Process.GetCurrentProcess();
        var content = $"{Environment.ProcessId}\n{process.StartTime.ToFileTimeUtc()}";
        File.WriteAllText(lockFile, content);
    }

    /// <summary>
    /// Cleans up temp directories for a category whose owning process has terminated.
    /// Safe to call at any time - will never delete directories from running processes.
    /// </summary>
    /// <param name="category">Category to clean (e.g., "test", "bench")</param>
    /// <remarks>
    /// <para>
    /// This method checks each directory's lock file to determine if the owning process
    /// is still running. Only directories from terminated processes are deleted.
    /// </para>
    /// <para>
    /// The check uses both process ID and start time to handle PID reuse by the OS.
    /// If a new process has the same PID but different start time, the directory is
    /// considered stale and will be cleaned up.
    /// </para>
    /// <para>
    /// A directory whose lock file is missing, empty or not in the written format has no owner
    /// that can be read. Its owner may be between creating the file and writing it, so the
    /// directory counts as in use for 24 hours after it was created, and as stale after that.
    /// </para>
    /// </remarks>
    public static void CleanupStale(string category)
    {
        var tempDir = Path.GetTempPath();
        var pattern = $"{Prefix}-{category}-*";

        foreach (var dir in Directory.GetDirectories(tempDir, pattern))
        {
            if (IsDirectoryInUse(dir))
                continue;

            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // Also clean up any stale files (not directories) with the pattern
        foreach (var file in Directory.GetFiles(tempDir, pattern))
        {
            var lockFile = file + LockFileName;
            if (File.Exists(lockFile) && ReadLockFileOwner(lockFile) == LockFileOwner.Alive)
                continue;

            // No lock file for plain files - use age-based fallback
            try
            {
                if ((DateTime.UtcNow - File.GetCreationTimeUtc(file)) > TimeSpan.FromHours(24))
                    File.Delete(file);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Cleans up all stale temp directories across all categories.
    /// </summary>
    public static void CleanupAllStale()
    {
        var tempDir = Path.GetTempPath();
        var pattern = $"{Prefix}-*";

        foreach (var dir in Directory.GetDirectories(tempDir, pattern))
        {
            if (IsDirectoryInUse(dir))
                continue;

            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>What a lock file says about the process that wrote it.</summary>
    private enum LockFileOwner
    {
        /// <summary>The process named in the lock file is running.</summary>
        Alive,
        /// <summary>The process named in the lock file is not running.</summary>
        Gone,
        /// <summary>
        /// The lock file does not name a process: it is missing, empty, or not in the format
        /// <see cref="MarkOwnership"/> writes. Its owner may be between creating the file and
        /// writing it, so this is never taken to mean that the owner is gone.
        /// </summary>
        Unknown
    }

    private static bool IsDirectoryInUse(string dir)
    {
        var lockFile = Path.Combine(dir, LockFileName);
        var owner = File.Exists(lockFile) ? ReadLockFileOwner(lockFile) : LockFileOwner.Unknown;

        return owner switch
        {
            LockFileOwner.Alive => true,
            LockFileOwner.Gone => false,
            // No owner can be read: in use for 24 hours after the directory was created, stale after that.
            _ => (DateTime.UtcNow - Directory.GetCreationTimeUtc(dir)) < TimeSpan.FromHours(24),
        };
    }

    private static LockFileOwner ReadLockFileOwner(string lockFile)
    {
        try
        {
            var lines = File.ReadAllLines(lockFile);
            if (lines.Length < 2)
                return LockFileOwner.Unknown; // Created and not yet written, or cut short

            if (!int.TryParse(lines[0], out var pid))
                return LockFileOwner.Unknown;

            if (!long.TryParse(lines[1], out var startTimeFileTime))
                return LockFileOwner.Unknown;

            // Check if process with that PID is still running
            Process process;
            try
            {
                process = Process.GetProcessById(pid);
            }
            catch (ArgumentException)
            {
                return LockFileOwner.Gone; // Process not found
            }

            // The same process, not another that was given its ID since, by its start time (SameStartTolerance)
            try
            {
                var actualStartTime = process.StartTime.ToFileTimeUtc();
                return Math.Abs(actualStartTime - startTimeFileTime) <= SameStartTolerance
                    ? LockFileOwner.Alive
                    : LockFileOwner.Gone;
            }
            catch (Exception)
            {
                // Can't get start time (permission issue, process exited, etc.)
                // Be conservative - assume it might be active
                return LockFileOwner.Alive;
            }
        }
        catch (IOException)
        {
            // Can't read lock file - might be in use, be conservative
            return LockFileOwner.Alive;
        }
    }

    /// <summary>
    /// Removes all Mercury temp files and directories from the system temp folder.
    /// </summary>
    /// <remarks>
    /// WARNING: This removes ALL Mercury temp files regardless of whether they are
    /// in use. For safe cleanup, use <see cref="CleanupStale"/> instead.
    /// </remarks>
    public static void CleanupAll()
    {
        var tempDir = Path.GetTempPath();

        foreach (var dir in Directory.GetDirectories(tempDir, $"{Prefix}-*"))
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }

        foreach (var file in Directory.GetFiles(tempDir, $"{Prefix}-*"))
        {
            try { File.Delete(file); }
            catch (IOException) { }
        }
    }

    /// <summary>
    /// Removes all temp files and directories for a specific category.
    /// </summary>
    public static void CleanupCategory(string category)
    {
        var tempDir = Path.GetTempPath();
        var pattern = $"{Prefix}-{category}-*";

        foreach (var dir in Directory.GetDirectories(tempDir, pattern))
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }

        foreach (var file in Directory.GetFiles(tempDir, pattern))
        {
            try { File.Delete(file); }
            catch (IOException) { }
        }
    }

    /// <summary>
    /// Implicit conversion to string for seamless use with APIs expecting paths.
    /// </summary>
    public static implicit operator string(TempPath path) => path.FullPath;

    /// <inheritdoc />
    public override string ToString() => FullPath;
}
