using ArielEspinoza.Messenger.Abstractions;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;

namespace ArielEspinoza.Messenger.EntityFrameworkCore.Tests;

public sealed class ScheduleStateStoreTests : IAsyncDisposable
{
    public sealed record Tick;

    private static readonly DateTimeOffset First = new(2026, 1, 1, 14, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Second = First.AddHours(1);

    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"messenger-schedule-{Guid.NewGuid():N}.db");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 14, 59, 0, TimeSpan.Zero));
    private readonly ServiceProvider _provider;

    public ScheduleStateStoreTests()
    {
        var services = new ServiceCollection();
        services.AddFakeLogging();
        services.AddSingleton<TimeProvider>(_time);
        services.AddDbContext<AppDbContext>(o => o.UseSqlite($"Data Source={_databasePath}"));
        services.AddMessenger(m => m
            .AddEntityFrameworkCoreTransport<AppDbContext>(Queues.Async)
            .AddEntityFrameworkCoreScheduleStore<AppDbContext>()
            .Route<Tick>().To(Queues.Async)
            .Schedule(s => s.Send(new Tick()).Hourly().Named("tick")));

        _provider = services.BuildServiceProvider();
        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = _provider.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private Task<DateTimeOffset?> LastRunAsync() =>
        InScopeAsync(sp => sp.GetRequiredService<IScheduleStateStore>().GetLastRunAsync("tick", Ct));

    private Task<List<MessengerMessage>> MessagesAsync() =>
        InScopeAsync(sp => sp.GetRequiredService<AppDbContext>().Set<MessengerMessage>().AsNoTracking().ToListAsync(Ct));

    private Task<bool> ClaimAndCompleteAsync(DateTimeOffset? previous, DateTimeOffset occurrence) => InScopeAsync(async sp =>
    {
        await using var claim = await sp.GetRequiredService<IScheduleStateStore>().TryClaimAsync("tick", previous, occurrence, Ct);
        await claim!.CompleteAsync(Ct);
        return true;
    });

    [Fact]
    public void TheStore_IsTheEntityFrameworkCoreOne()
    {
        using var scope = _provider.CreateScope();

        Assert.IsType<EntityFrameworkCoreScheduleStateStore<AppDbContext>>(scope.ServiceProvider.GetRequiredService<IScheduleStateStore>());
    }

    [Fact]
    public async Task CompletedClaims_AreSaved_AsUtc()
    {
        Assert.Null(await LastRunAsync());

        await ClaimAndCompleteAsync(null, First);
        Assert.Equal(First, await LastRunAsync());

        await ClaimAndCompleteAsync(First, Second.ToOffset(TimeSpan.FromHours(-6)));
        var lastRun = await LastRunAsync();
        Assert.Equal(Second, lastRun);
        Assert.Equal(TimeSpan.Zero, lastRun!.Value.Offset);
    }

    [Fact]
    public async Task ClaimsDisposedWithoutCompleting_AreRolledBack()
    {
        await InScopeAsync(async sp =>
        {
            await using var claim = await sp.GetRequiredService<IScheduleStateStore>().TryClaimAsync("tick", null, First, Ct);
            return claim;
        });
        Assert.Null(await LastRunAsync());

        await ClaimAndCompleteAsync(null, First);
        await InScopeAsync(async sp =>
        {
            await using var claim = await sp.GetRequiredService<IScheduleStateStore>().TryClaimAsync("tick", First, Second, Ct);
            return claim;
        });
        Assert.Equal(First, await LastRunAsync());
    }

    [Fact]
    public async Task AClaimWithAStalePreviousRun_Fails()
    {
        await ClaimAndCompleteAsync(null, First);

        var stale = await InScopeAsync(sp => sp.GetRequiredService<IScheduleStateStore>().TryClaimAsync("tick", null, Second, Ct));
        var wrong = await InScopeAsync(sp => sp.GetRequiredService<IScheduleStateStore>().TryClaimAsync("tick", Second, Second.AddHours(1), Ct));

        Assert.Null(stale);
        Assert.Null(wrong);
        Assert.Equal(First, await LastRunAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoSchedulersClaimingTheSameOccurrence_OnlyOneWins(bool entryRanBefore)
    {
        DateTimeOffset? previous = entryRanBefore ? First : null;
        if (entryRanBefore)
            await ClaimAndCompleteAsync(null, First);

        await using var winnerScope = _provider.CreateAsyncScope();
        await using var winner = await winnerScope.ServiceProvider.GetRequiredService<IScheduleStateStore>()
            .TryClaimAsync("tick", previous, Second, Ct);
        Assert.NotNull(winner);

        // The second claim waits for the first transaction, then finds the occurrence taken. SQLite waits for its lock
        // synchronously, so it runs on another thread.
        var loser = Task.Run(() => InScopeAsync(sp => sp.GetRequiredService<IScheduleStateStore>().TryClaimAsync("tick", previous, Second, Ct)), Ct);
        await Task.Delay(100, Ct);
        await winner.CompleteAsync(Ct);

        Assert.Null(await loser);
        Assert.Equal(Second, await LastRunAsync());
    }

    [Fact]
    public async Task TheClaimAndAMessageSentInItsScope_AreCommittedTogether()
    {
        await InScopeAsync(async sp =>
        {
            await using var claim = await sp.GetRequiredService<IScheduleStateStore>().TryClaimAsync("tick", null, First, Ct);
            await sp.GetRequiredService<IMessageBus>().DispatchAsync(new Tick(), Ct);
            await sp.GetRequiredService<EntityFrameworkCoreTransport<AppDbContext>>().CommitAsync(Ct);
            return claim;
        });
        Assert.Empty(await MessagesAsync());
        Assert.Null(await LastRunAsync());

        await InScopeAsync(async sp =>
        {
            await using var claim = await sp.GetRequiredService<IScheduleStateStore>().TryClaimAsync("tick", null, First, Ct);
            await sp.GetRequiredService<IMessageBus>().DispatchAsync(new Tick(), Ct);
            await sp.GetRequiredService<EntityFrameworkCoreTransport<AppDbContext>>().CommitAsync(Ct);
            await claim!.CompleteAsync(Ct);
            return claim;
        });
        Assert.Single(await MessagesAsync());
        Assert.Equal(First, await LastRunAsync());
    }

    [Fact]
    public async Task TheScheduler_SavesTheOccurrenceAndItsMessage()
    {
        var scheduler = Assert.Single(_provider.GetServices<IHostedService>());
        await scheduler.StartAsync(Ct);
        // Lets the scheduler read the clock before it moves.
        await Task.Delay(100, Ct);
        try
        {
            for (var i = 0; i < 200 && (await MessagesAsync()).Count == 0; i++)
            {
                _time.Advance(TimeSpan.FromSeconds(30));
                await Task.Delay(10, Ct);
            }
        }
        finally
        {
            await scheduler.StopAsync(CancellationToken.None);
        }

        var message = Assert.Single(await MessagesAsync());
        Assert.Equal("async", message.QueueName);
        Assert.Contains(nameof(ScheduledStamp), message.Headers, StringComparison.Ordinal);
        var lastRun = await LastRunAsync();
        Assert.NotNull(lastRun);
        Assert.Equal(0, lastRun.Value.Minute);
        Assert.True(lastRun > First);
    }

    [Fact]
    public async Task ANameLongerThanTheColumn_Throws()
    {
        var name = new string('a', 201);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InScopeAsync(sp => sp.GetRequiredService<IScheduleStateStore>().TryClaimAsync(name, null, First, Ct)));

        Assert.EndsWith("give the entry a shorter name with Named(...).", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AddingTheStoreTwice_Throws()
    {
        var services = new ServiceCollection();

        var exception = Assert.Throws<InvalidOperationException>(() => services.AddMessenger(m => m
            .AddEntityFrameworkCoreScheduleStore<AppDbContext>()
            .AddEntityFrameworkCoreScheduleStore<AppDbContext>()));

        Assert.Equal("A schedule store is already added; the schedule keeps its state in one store.", exception.Message);
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        SqliteConnection.ClearAllPools();
        File.Delete(_databasePath);
    }
}