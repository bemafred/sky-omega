// The turn that DrHook's diagnostics requests take on Windows (finding 157). The turn itself works on every platform, so it is
// tested on every platform; the process ids are ones no process has. That a target stays reachable is probe 158's, on Windows.

using SkyOmega.DrHook.Engine.Diagnostics;
using Xunit;

namespace SkyOmega.DrHook.Engine.Tests;

public sealed class RequestTurnTests
{
    [Fact]
    public async Task RequestsToOneTarget_AreMadeOneAtATime()
    {
        int processId = -Random.Shared.Next(1, int.MaxValue);
        int now = 0, most = 0, made = 0;
        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => RequestTurn.InTurn(processId, async () =>
        {
            most = Math.Max(most, Interlocked.Increment(ref now));
            await Task.Delay(5); // time: room for a fault, two requests at once
            Interlocked.Decrement(ref now);
            return ++made;
        }, CancellationToken.None))));
        Assert.Equal(1, most);
        Assert.Equal(20, made);
    }

    [Fact]
    public async Task ATurnLastsUntilTheAnswer_AndAWaitThatIsCancelledMakesNoRequest()
    {
        int processId = -Random.Shared.Next(1, int.MaxValue);
        var answer = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<int> first = RequestTurn.InTurn(processId, () => { asked.SetResult(); return answer.Task; }, CancellationToken.None);
        await asked.Task;

        bool made = false;
        using var limit = new CancellationTokenSource(300);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RequestTurn.InTurn(processId, () => { made = true; return Task.FromResult(0); }, limit.Token));
        Assert.False(made);

        answer.SetResult(7);
        Assert.Equal(7, await first);
        Assert.Equal(8, await RequestTurn.InTurn(processId, () => Task.FromResult(8), CancellationToken.None));
    }

    [Fact]
    public async Task ARequestThatFails_GivesTheTurnOn()
    {
        int processId = -Random.Shared.Next(1, int.MaxValue);
        await Assert.ThrowsAsync<IOException>(() => RequestTurn.InTurn<int>(processId, () => throw new IOException("no such target"), CancellationToken.None));
        Assert.Equal(1, await RequestTurn.InTurn(processId, () => Task.FromResult(1), CancellationToken.None));
    }

    [Fact]
    public async Task AHolderThatEndsWithoutGivingTheTurnOn_LeavesItToTheNext()
    {
        int processId = -Random.Shared.Next(1, int.MaxValue);
        using var kept = new Mutex(false, RequestTurn.NameOf(processId)); // keeps the mutex there after the thread below has ended
        var holder = new Thread(() => kept.WaitOne());
        holder.Start();
        holder.Join();
        Assert.Equal(1, await RequestTurn.InTurn(processId, () => Task.FromResult(1), CancellationToken.None));
    }
}
