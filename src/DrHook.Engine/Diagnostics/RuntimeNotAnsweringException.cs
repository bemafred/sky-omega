namespace SkyOmega.DrHook.Engine.Diagnostics;

/// <summary>A process's runtime did not answer a diagnostics request in its time. It is a finding about the process, not a
/// failure of the request: a healthy runtime answers in milliseconds, whatever the program does.</summary>
public sealed class RuntimeNotAnsweringException(int processId, string request, TimeSpan bound) : Exception(
    $"The runtime of process {processId} did not {request} within {bound.TotalSeconds:0.#} s. A runtime answers nothing while a " +
    "debugger holds the process at a stop, while the process is stopped by a signal, or while it cannot finish suspending its own " +
    "threads, as when one of them runs a tight loop that it fails to interrupt (finding 139).")
{
    /// <summary>The process asked.</summary>
    public int ProcessId { get; } = processId;
}
