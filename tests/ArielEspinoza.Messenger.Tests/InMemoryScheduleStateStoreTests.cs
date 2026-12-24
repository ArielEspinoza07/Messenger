using ArielEspinoza.Messenger.Scheduling;

namespace ArielEspinoza.Messenger.Tests;

public sealed class InMemoryScheduleStateStoreTests
{
    private static readonly DateTimeOffset First = new(2026, 1, 1, 14, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Second = First.AddHours(1);

    private readonly InMemoryScheduleStateStore _store = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AnEntryThatNeverRan_HasNoLastRun()
    {
        Assert.Null(await _store.GetLastRunAsync("tick", Ct));
    }

    [Fact]
    public async Task ACompletedClaim_BecomesTheLastRun()
    {
        await using (var claim = await _store.TryClaimAsync("tick", null, First, Ct))
            await claim!.CompleteAsync(Ct);

        Assert.Equal(First, await _store.GetLastRunAsync("tick", Ct));
    }

    [Fact]
    public async Task AClaimDisposedWithoutCompleting_IsReverted()
    {
        await using (var claim = await _store.TryClaimAsync("tick", null, First, Ct))
            await claim!.CompleteAsync(Ct);

        await using (await _store.TryClaimAsync("tick", First, Second, Ct))
            Assert.Equal(Second, await _store.GetLastRunAsync("tick", Ct));

        Assert.Equal(First, await _store.GetLastRunAsync("tick", Ct));
    }

    [Fact]
    public async Task AClaimOfAnEntryThatNeverRan_IsRevertedToNoLastRun()
    {
        await using (await _store.TryClaimAsync("tick", null, First, Ct))
        {
        }

        Assert.Null(await _store.GetLastRunAsync("tick", Ct));
    }

    [Fact]
    public async Task AClaimHeldByAnotherScheduler_CannotBeTaken()
    {
        await using var claim = await _store.TryClaimAsync("tick", null, First, Ct);

        Assert.NotNull(claim);
        Assert.Null(await _store.TryClaimAsync("tick", null, First, Ct));
        Assert.Null(await _store.TryClaimAsync("tick", null, Second, Ct));
    }

    [Fact]
    public async Task AClaimWithAStalePreviousRun_Fails()
    {
        await using (var claim = await _store.TryClaimAsync("tick", null, First, Ct))
            await claim!.CompleteAsync(Ct);

        Assert.Null(await _store.TryClaimAsync("tick", null, Second, Ct));
    }

    [Fact]
    public async Task Entries_AreIndependent()
    {
        await using var tick = await _store.TryClaimAsync("tick", null, First, Ct);
        await using var tock = await _store.TryClaimAsync("tock", null, First, Ct);

        Assert.NotNull(tick);
        Assert.NotNull(tock);
    }
}