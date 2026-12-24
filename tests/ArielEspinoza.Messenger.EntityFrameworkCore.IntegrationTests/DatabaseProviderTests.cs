using System.Collections.Concurrent;
using System.Globalization;

using ArielEspinoza.Messenger.Abstractions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ArielEspinoza.Messenger.EntityFrameworkCore.IntegrationTests;

public sealed class PostgreSqlTests(PostgreSqlServer server) : DatabaseProviderTests(server);

public sealed class SqlServerTests(SqlServerServer server) : DatabaseProviderTests(server);

// What depends on the database provider: concurrent writers, the errors and locks of the claims, and the column
// types. Each test runs once per provider, on a database of its own.
public abstract class DatabaseProviderTests(IDatabaseServer server) : IAsyncDisposable
{
    private static readonly DateTimeOffset First = new(2026, 1, 1, 14, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Second = First.AddHours(1);

    private readonly string _database = $"messenger_{Guid.NewGuid():N}";
    private readonly Probe _probe = new();
    private ServiceProvider? _provider;
    private IHostedService? _worker;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ServiceProvider Provider => _provider ?? throw new InvalidOperationException("Call BuildAsync first.");

    private async Task BuildAsync(bool withFailureQueue = true)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(_probe);
        services.AddDbContext<AppDbContext>(o => server.Use(o, _database));
        services.AddMessenger(m =>
        {
            m.AddEntityFrameworkCoreTransport<AppDbContext>(
                    [Queues.Async, Queues.Failed],
                    o => o.PollingInterval = TimeSpan.FromMilliseconds(50))
                .AddEntityFrameworkCoreScheduleStore<AppDbContext>()
                .AddHandler<OrderPlacedHandler>()
                .Route<OrderPlaced>().To(Queues.Async)
                .AddWorker(Queues.Async);
            if (withFailureQueue)
                m.FailureQueue(Queues.Failed);
        });

        _provider = services.BuildServiceProvider();
        await using var scope = _provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync(Ct);
    }

    private async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = Provider.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private static EntityFrameworkCoreTransport<AppDbContext> Transport(IServiceProvider services) =>
        services.GetRequiredService<EntityFrameworkCoreTransport<AppDbContext>>();

    private Task<List<MessengerMessage>> RowsAsync() =>
        InScopeAsync(sp => sp.GetRequiredService<AppDbContext>().Set<MessengerMessage>().AsNoTracking().OrderBy(m => m.Id).ToListAsync(Ct));

    // Saves the messages in one SaveChanges, as an application would.
    private async Task SendAsync(QueueName queue, params Envelope[] envelopes)
    {
        await using var scope = Provider.CreateAsyncScope();
        var transport = Transport(scope.ServiceProvider);
        foreach (var envelope in envelopes)
            await transport.SendAsync(queue, envelope, Ct);
        await transport.CommitAsync(Ct);
    }

    private static Envelope Failed(object message) =>
        new(message, new ErrorDetailsStamp("Orders.Down", "It failed.", Queues.Async, First));

    private static Task<IScheduleClaim?> ClaimAsync(IServiceProvider services, DateTimeOffset? previous, DateTimeOffset occurrence) =>
        services.GetRequiredService<IScheduleStateStore>().TryClaimAsync("tick", previous, occurrence, Ct);

    private Task<DateTimeOffset?> LastRunAsync() =>
        InScopeAsync(sp => sp.GetRequiredService<IScheduleStateStore>().GetLastRunAsync("tick", Ct));

    [Fact]
    public async Task ReceiversCompetingForAQueue_GetEachMessageOnce()
    {
        const int receivers = 5;
        const int messages = 200;
        await BuildAsync();
        await SendAsync(Queues.Async, [.. Enumerable.Range(0, messages).Select(i => new Envelope(new OrderPlaced($"{i}"), []))]);

        var received = new ConcurrentQueue<string>();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(TimeSpan.FromSeconds(60));

        // Without acknowledging, so every message stays reserved and a second delivery would be counted.
        async Task ReceiveUntilCancelledAsync()
        {
            await using var scope = Provider.CreateAsyncScope();
            try
            {
                await foreach (var message in Transport(scope.ServiceProvider).ReceiveAsync(Queues.Async, cts.Token))
                    received.Enqueue(((OrderPlaced)message.Envelope.Message).Number);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
            }
        }

        var receiving = Enumerable.Range(0, receivers).Select(_ => Task.Run(ReceiveUntilCancelledAsync, Ct)).ToList();
        while (received.Count < messages && !cts.IsCancellationRequested)
            await Task.Delay(20, Ct);

        // Give a duplicate time to arrive, then stop the receivers.
        await Task.Delay(500, Ct);
        await cts.CancelAsync();
        await Task.WhenAll(receiving);

        Assert.Equal(Enumerable.Range(0, messages).Select(i => $"{i}").Order(), received.Order());
    }

    [Fact]
    public async Task BatchesClaimedAtTheSameTime_DoNotShareMessages()
    {
        const int stored = 30;
        await BuildAsync();
        await SendAsync(Queues.Failed, [.. Enumerable.Range(0, stored).Select(i => Failed(new OrderPlaced($"{i}")))]);

        var batches = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(
            () => InScopeAsync(sp => Transport(sp).ClaimBatchAsync(Queues.Failed, 10, null, Ct)), Ct)));
        var rest = await InScopeAsync(sp => Transport(sp).ClaimBatchAsync(Queues.Failed, stored, null, Ct));

        var claimed = batches.SelectMany(b => b).Concat(rest).Select(m => m.Id).ToList();
        Assert.Equal(stored, claimed.Count);
        Assert.Equal(stored, claimed.Distinct().Count());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AMessageThatCannotBeDeserialized_IsSetAside(bool withFailureQueue)
    {
        await BuildAsync(withFailureQueue);
        await SendAsync(Queues.Async, new Envelope(NotDeserializable.Create(), []), new Envelope(new OrderPlaced("A-2"), []));

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        await using (var scope = Provider.CreateAsyncScope())
        {
            await foreach (var message in Transport(scope.ServiceProvider).ReceiveAsync(Queues.Async, cts.Token))
            {
                Assert.Equal(new OrderPlaced("A-2"), message.Envelope.Message);
                await message.AckAsync(Ct);
                break;
            }
        }

        var row = Assert.Single(await RowsAsync());
        if (withFailureQueue)
        {
            Assert.Equal("failed", row.QueueName);
            Assert.Equal(MessengerErrorCodes.NotDeserializable, row.ErrorCode);
            Assert.Null(row.LockedUntil);
        }
        else
        {
            Assert.Equal("async", row.QueueName);
            Assert.True(row.LockedUntil > DateTime.UtcNow.AddYears(1000), $"Reserved until {row.LockedUntil:O}.");
        }
    }

    [Fact]
    public async Task ARow_KeepsItsValuesInTheDatabaseColumns()
    {
        await BuildAsync();
        var number = new string('9', 20_000);
        var before = DateTimeOffset.UtcNow;
        await SendAsync(Queues.Failed, Failed(new OrderPlaced(number)));

        var row = Assert.Single(await RowsAsync());
        var stored = await InScopeAsync(
            sp => Transport(sp).FindAsync(Queues.Failed, row.Id.ToString(CultureInfo.InvariantCulture), Ct));

        Assert.NotNull(stored);
        Assert.Equal(new OrderPlaced(number), stored.Envelope?.Message);
        Assert.Equal("Orders.Down", stored.Envelope?.Last<ErrorDetailsStamp>()?.Code);
        Assert.Equal("Orders.Down", row.ErrorCode);
        Assert.Equal(TimeSpan.Zero, stored.StoredAt.Offset);
        Assert.InRange(stored.StoredAt, before.AddSeconds(-5), DateTimeOffset.UtcNow.AddSeconds(5));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoSchedulersClaimingTheSameOccurrence_OnlyOneWins(bool entryRanBefore)
    {
        await BuildAsync();
        DateTimeOffset? previous = entryRanBefore ? First : null;
        if (entryRanBefore)
        {
            await InScopeAsync(async sp =>
            {
                await using var claim = await ClaimAsync(sp, null, First);
                await claim!.CompleteAsync(Ct);
                return 0;
            });
        }

        await using var winnerScope = Provider.CreateAsyncScope();
        await using var winner = await ClaimAsync(winnerScope.ServiceProvider, previous, Second);
        Assert.NotNull(winner);

        // The second claim waits for the first transaction, then finds the occurrence taken.
        var loser = Task.Run(() => InScopeAsync(sp => ClaimAsync(sp, previous, Second)), Ct);
        await Task.Delay(300, Ct);
        Assert.False(loser.IsCompleted, "The second claim did not wait for the first transaction.");
        await winner.CompleteAsync(Ct);

        Assert.Null(await loser);
        Assert.Equal(Second, await LastRunAsync());
    }

    [Fact]
    public async Task TheClaimAndAMessageSentInItsScope_AreCommittedTogether()
    {
        await BuildAsync();

        await InScopeAsync(async sp =>
        {
            await using var claim = await ClaimAsync(sp, null, First);
            await sp.GetRequiredService<IMessageBus>().DispatchAsync(new OrderPlaced("A-1"), Ct);
            await Transport(sp).CommitAsync(Ct);
            return 0;
        });
        Assert.Empty(await RowsAsync());
        Assert.Null(await LastRunAsync());

        await InScopeAsync(async sp =>
        {
            await using var claim = await ClaimAsync(sp, null, First);
            await sp.GetRequiredService<IMessageBus>().DispatchAsync(new OrderPlaced("A-1"), Ct);
            await Transport(sp).CommitAsync(Ct);
            await claim!.CompleteAsync(Ct);
            return 0;
        });
        Assert.Single(await RowsAsync());
        Assert.Equal(First, await LastRunAsync());
        Assert.Equal(TimeSpan.Zero, (await LastRunAsync())!.Value.Offset);
    }

    [Fact]
    public async Task TheWorker_HandlesAMessageDispatchedAndSavedByTheApplication()
    {
        await BuildAsync();
        _worker = Assert.Single(Provider.GetServices<IHostedService>());
        await _worker.StartAsync(Ct);

        await InScopeAsync(async sp =>
        {
            await sp.GetRequiredService<IMessageBus>().DispatchAsync(new OrderPlaced("A-1"), Ct);
            return await sp.GetRequiredService<AppDbContext>().SaveChangesAsync(Ct);
        });

        await _probe.WaitForAsync(1);
        Assert.Equal(["OrderPlaced:A-1"], _probe.Entries);
        for (var i = 0; i < 100 && (await RowsAsync()).Count > 0; i++)
            await Task.Delay(50, Ct);
        Assert.Empty(await RowsAsync());
    }

    public async ValueTask DisposeAsync()
    {
        if (_worker is not null)
            await _worker.StopAsync(CancellationToken.None);
        if (_provider is not null)
            await _provider.DisposeAsync();
        _probe.Dispose();
        GC.SuppressFinalize(this);
    }
}