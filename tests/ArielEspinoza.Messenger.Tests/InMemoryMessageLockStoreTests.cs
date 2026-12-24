using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Messenger.Locking;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace ArielEspinoza.Messenger.Tests;

public sealed class InMemoryMessageLockStoreTests
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly InMemoryMessageLockStore _store;

    public InMemoryMessageLockStoreTests() => _store = new InMemoryMessageLockStore(_time);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AFreeKey_IsAcquiredUntilItsDurationEnds()
    {
        var acquired = await _store.TryAcquireAsync("report", Minute, Ct);

        Assert.NotNull(acquired);
        Assert.Equal("report", acquired.Key);
        Assert.Equal(_time.GetUtcNow() + Minute, acquired.ExpiresAt);
    }

    [Fact]
    public async Task AHeldKey_IsNotAcquired_ButOtherKeysAre()
    {
        await using var held = await _store.TryAcquireAsync("customer:42", Minute, Ct);

        Assert.Null(await _store.TryAcquireAsync("customer:42", Minute, Ct));
        Assert.NotNull(await _store.TryAcquireAsync("customer:7", Minute, Ct));
    }

    [Fact]
    public async Task AReleasedKey_CanBeAcquiredAgain()
    {
        var first = await _store.TryAcquireAsync("report", Minute, Ct);

        Assert.True(await first!.ReleaseAsync(Ct));
        Assert.NotNull(await _store.TryAcquireAsync("report", Minute, Ct));
    }

    [Fact]
    public async Task DisposingALock_ReleasesIt()
    {
        await using (await _store.TryAcquireAsync("report", Minute, Ct))
        {
        }

        Assert.NotNull(await _store.TryAcquireAsync("report", Minute, Ct));
    }

    [Fact]
    public async Task AnExpiredLock_CanBeAcquired_AndItsOwnerCannotReleaseTheNewOne()
    {
        var expired = await _store.TryAcquireAsync("report", Minute, Ct);
        _time.Advance(Minute + TimeSpan.FromSeconds(1));

        var current = await _store.TryAcquireAsync("report", Minute, Ct);
        Assert.NotNull(current);

        Assert.False(await expired!.ReleaseAsync(Ct));
        Assert.Null(await _store.TryAcquireAsync("report", Minute, Ct));
        Assert.True(await current.ReleaseAsync(Ct));
    }

    [Fact]
    public async Task ReleasingAfterTheLockExpired_ReportsIt_EvenIfNobodyAcquiredItSince()
    {
        var expired = await _store.TryAcquireAsync("report", Minute, Ct);
        _time.Advance(Minute + TimeSpan.FromSeconds(1));

        Assert.False(await expired!.ReleaseAsync(Ct));
        Assert.NotNull(await _store.TryAcquireAsync("report", Minute, Ct));
    }

    [Fact]
    public async Task ReleasingTwice_ReportsTheFirstOutcome_AndLeavesTheNextLockAlone()
    {
        var first = await _store.TryAcquireAsync("report", Minute, Ct);
        Assert.True(await first!.ReleaseAsync(Ct));
        var next = await _store.TryAcquireAsync("report", Minute, Ct);

        Assert.True(await first.ReleaseAsync(Ct));
        await first.DisposeAsync();

        Assert.Null(await _store.TryAcquireAsync("report", Minute, Ct));
        Assert.True(await next!.ReleaseAsync(Ct));
    }

    [Fact]
    public async Task AcquiringAtTheSameTime_OnlyOneWins()
    {
        var attempts = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => _store.TryAcquireAsync("report", Minute, Ct), Ct)));

        Assert.Single(attempts, a => a is not null);
    }

    [Fact]
    public async Task InvalidArguments_Throw()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _store.TryAcquireAsync("", Minute, Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _store.TryAcquireAsync("report", TimeSpan.Zero, Ct));
    }

    [Fact]
    public void TheStore_IsRegisteredOnlyWhenATypeIsDeclaredWithoutOverlapping()
    {
        Assert.Null(new ServiceCollection().AddMessenger(_ => { }).BuildServiceProvider().GetService<IMessageLockStore>());

        var store = new ServiceCollection()
            .AddMessenger(m => m.WithoutOverlapping<InMemoryMessageLockStoreTests>())
            .BuildServiceProvider()
            .GetService<IMessageLockStore>();
        Assert.IsType<InMemoryMessageLockStore>(store);
    }
}