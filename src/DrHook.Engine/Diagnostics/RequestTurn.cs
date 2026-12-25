namespace SkyOmega.DrHook.Engine.Diagnostics;

/// <summary>
/// DrHook's requests to one target's diagnostics port, one at a time on Windows, from whichever of its processes they come:
/// drhook-mcp takes the snapshots, and each session's worker opens and closes the monitor.
/// </summary>
/// <remarks>
/// On Windows a client that connects just as the runtime makes its next pipe ready can silence the port for the rest of the target's life,
/// and a client that waits for a free pipe connects exactly then (finding 157). The runtime makes the next pipe ready before
/// it reads a request (<c>ds_ipc_accept</c>, v10.0.16 and v11.0.1), so whoever asks after an answer finds it ready. A turn therefore lasts until
/// the answer, also when nobody waits for that answer any longer. Other tools' requests do not take turns with these.
/// macOS and Linux listen on a socket, which has no such gap.
/// </remarks>
internal static class RequestTurn
{
    // How often a wait for the turn looks whether it has been cancelled. The turn itself is given at once.
    private static readonly TimeSpan CancellationCheck = TimeSpan.FromMilliseconds(50);

    /// <summary>The name of the mutex that is a target's turn. It is the logon session's, as DrHook's processes are.</summary>
    internal static string NameOf(int processId) => $"drhook-diagnostics-request-{processId}";

    /// <summary>Make a request when it is its turn. <paramref name="ct"/> ends the wait for the turn; the request has its own.</summary>
    public static Task<T> Ask<T>(int processId, Func<Task<T>> request, CancellationToken ct) =>
        OperatingSystem.IsWindows() ? InTurn(processId, request, ct) : request();

    /// <inheritdoc cref="Ask{T}"/>
    public static Task Ask(int processId, Func<Task> request, CancellationToken ct) =>
        Ask(processId, async () => { await request().ConfigureAwait(false); return true; }, ct);

    internal static async Task<T> InTurn<T>(int processId, Func<Task<T>> request, CancellationToken ct)
    {
        var given = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var answered = new ManualResetEventSlim();
        // A mutex belongs to a thread, and a request goes from one to another, so a thread of its own holds it. The system passes a mutex on
        // when its holder's process ends, which a semaphore or an event would not do.
        var holder = new Thread(() => Hold(processId, given, answered, ct)) { IsBackground = true, Name = "drhook-request-turn" };
        holder.Start();
        await given.Task.ConfigureAwait(false);
        try { return await request().ConfigureAwait(false); }
        finally
        {
            answered.Set();
            holder.Join(); // it has only the mutex left to release
        }
    }

    private static void Hold(int processId, TaskCompletionSource given, ManualResetEventSlim answered, CancellationToken ct)
    {
        try
        {
            using var turn = new Mutex(initiallyOwned: false, NameOf(processId));
            try
            {
                while (!turn.WaitOne(CancellationCheck))
                    if (ct.IsCancellationRequested) { given.SetCanceled(ct); return; }
            }
            catch (AbandonedMutexException) { /* its holder ended before the answer; the turn is ours */ }
            given.SetResult();
            answered.Wait(CancellationToken.None);
            turn.ReleaseMutex();
        }
        catch (Exception ex) { given.TrySetException(ex); } // the mutex could not be made or opened: the caller's request fails, and says why
    }
}
