// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Xunit;

namespace SkyOmega.Mercury.Hosting.Tests;

/// <summary>
/// A mercuryd process a test started, as a service manager starts it: no input, and its standard error read as it
/// comes; started by the test, or by a parent the test names, which starts it as its child. Disposing it kills it, and
/// its parent, if it still runs.
/// </summary>
internal sealed class Mercuryd : IDisposable
{
    /// <summary>The stop signals' numbers, the same on Linux and macOS.</summary>
    public const int Sigint = 2, Sigterm = 15;

    private readonly Process _process;
    private readonly ConcurrentQueue<string> _errorLines = new();
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Mercuryd(IReadOnlyDictionary<string, string> environment, string[] args, string[] parent)
    {
        // The test project references mercuryd, so its launcher is beside the tests.
        string[] command = [.. parent, Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "mercuryd.exe" : "mercuryd"), .. args];
        var start = new ProcessStartInfo(command[0])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in command[1..])
            start.ArgumentList.Add(arg);
        foreach (var (name, value) in environment)
            start.Environment[name] = value;
        _process = new Process { StartInfo = start };
        _process.ErrorDataReceived += (_, line) =>
        {
            if (line.Data is null)
                return;
            _errorLines.Enqueue(line.Data);
            if (line.Data == "Ready.")
                _ready.TrySetResult();
        };
        _process.OutputDataReceived += (_, _) => { };
        _process.Start();
        _process.BeginErrorReadLine();
        _process.BeginOutputReadLine();
        // A service manager gives a service no input, so its input ends at once. mercury-mcp stops there (ADR-065 Why).
        _process.StandardInput.Close();
    }

    /// <summary>Starts mercuryd with <paramref name="args"/>, and <paramref name="environment"/> over this process's
    /// environment.</summary>
    public static Mercuryd Start(IReadOnlyDictionary<string, string> environment, params string[] args) =>
        new(environment, args, []);

    /// <summary>
    /// Starts mercuryd with <paramref name="args"/> on a port the system chooses (<c>-p 0</c>), with
    /// <paramref name="environment"/> over this process's, waits until it is ready, and gives it and the port, which it
    /// said at its start. Fails, with what it said, when it ends before it is ready.
    /// </summary>
    /// <param name="parent">The command, and its arguments, of a process that starts mercuryd as its child, with
    /// mercuryd's launcher and arguments after its own; none, and the test starts mercuryd.</param>
    public static async Task<(Mercuryd Mercuryd, int Port)> Serve(IReadOnlyDictionary<string, string> environment,
        string[] args, CancellationToken ct, params string[] parent)
    {
        var mercuryd = new Mercuryd(environment, [.. args, "-p", "0"], parent);
        await mercuryd.WhenReady(ct);
        return (mercuryd, mercuryd.Port);
    }

    /// <summary>The port it serves on, as it said at its start.</summary>
    public int Port
    {
        get
        {
            // "  HTTP: http://localhost:43121/sparql", once for each address it listens on, all on one port
            var said = _errorLines.First(line => line.StartsWith("  HTTP: ", StringComparison.Ordinal));
            return int.Parse(said[(said.LastIndexOf(':') + 1)..said.LastIndexOf('/')], CultureInfo.InvariantCulture);
        }
    }

    /// <summary>The process's id: its parent's, when it has one.</summary>
    public int Id => _process.Id;

    /// <summary>What it has written to standard error so far.</summary>
    public string Errors => string.Join(Environment.NewLine, _errorLines);

    /// <summary>Waits until it says it is ready, its endpoints started. Fails, with what it said, when it ends
    /// first.</summary>
    public async Task WhenReady(CancellationToken ct)
    {
        if (!await ReadyOrEnded(ct))
            Assert.Fail($"mercuryd ended with {_process.ExitCode} before it was ready:{Environment.NewLine}{Errors}");
    }

    /// <summary>Whether it said it is ready, its endpoints started, before it ended.</summary>
    private async Task<bool> ReadyOrEnded(CancellationToken ct)
    {
        var ended = _process.WaitForExitAsync(ct);
        return await Task.WhenAny(_ready.Task, ended).WaitAsync(TimeSpan.FromSeconds(60), ct) == _ready.Task;
    }

    /// <summary>Its exit code, once it has ended and its standard error has been read to the end.</summary>
    public async Task<int> Ended(CancellationToken ct)
    {
        await _process.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
        return _process.ExitCode;
    }

    /// <summary>How many handles it holds (Windows).</summary>
    public int Handles
    {
        get
        {
            _process.Refresh();
            return _process.HandleCount;
        }
    }

    /// <summary>
    /// Gives it a handle of its own to what <paramref name="handle"/> is a handle to in this process, and says its
    /// value in mercuryd (Windows). Nothing closes it but mercuryd: IIS's module gives a login's handle so.
    /// </summary>
    public nint Give(nint handle)
    {
        const uint sameAccess = 2; // DUPLICATE_SAME_ACCESS
        Assert.True(DuplicateHandle(GetCurrentProcess(), handle, _process.Handle, out var given, 0, false, sameAccess));
        return given;
    }

    /// <summary>Sends it a signal (Linux and macOS).</summary>
    public void Signal(int signal) => Assert.Equal(0, kill(_process.Id, signal));

    /// <summary>
    /// Whether SIGINT is ignored in this process, and so in every mercuryd it starts (Linux and macOS). A command that a
    /// non-interactive shell starts in the background (<c>&amp;</c>, <c>nohup</c>) has SIGINT ignored, by POSIX, and its
    /// children inherit that. .NET keeps a signal that is ignored at the start ignored, so mercuryd's handler for SIGINT
    /// never runs: SIGINT is not a stop signal for it then. Measured on zbook and elite, 2026-11-22.
    /// </summary>
    public static bool SigintIsIgnoredHere
    {
        get
        {
            // The handler is the first field of struct sigaction on Linux and on macOS; SIG_IGN is 1 on both.
            var current = Marshal.AllocHGlobal(256);
            try
            {
                Assert.Equal(0, sigaction(Sigint, IntPtr.Zero, current));
                return Marshal.ReadIntPtr(current) == 1;
            }
            finally
            {
                Marshal.FreeHGlobal(current);
            }
        }
    }

    /// <summary>Kills it: SIGKILL on Linux and macOS, TerminateProcess on Windows.</summary>
    public void Kill() => _process.Kill();

    public void Dispose()
    {
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
            _process.WaitForExit(10_000);
        }
        _process.Dispose();
    }

    [DllImport("kernel32", SetLastError = true)]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateHandle(nint fromProcess, nint handle, nint toProcess, out nint given,
        uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint options);

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int signal);

    [DllImport("libc", SetLastError = true)]
    private static extern int sigaction(int signal, IntPtr action, IntPtr oldAction);
}
