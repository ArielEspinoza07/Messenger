using System.Collections.Concurrent;

using ArielEspinoza.Messenger.Abstractions;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;

namespace ArielEspinoza.Messenger.EntityFrameworkCore.Tests;

public sealed class EntityFrameworkCoreTransportTests : IAsyncDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"messenger-{Guid.NewGuid():N}.db");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly Probe _probe = new();
    private ServiceProvider? _provider;
    private IHostedService? _worker;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ServiceProvider Build(Action<MessengerBuilder> configure, bool withFailureQueue = true)
    {
        var services = new ServiceCollection();
        services.AddFakeLogging();
        services.AddSingleton<TimeProvider>(_time);
        services.AddSingleton(_probe);
        services.AddDbContext<AppDbContext>(o => o.UseSqlite($"Data Source={_databasePath}"));
        services.AddMessenger(m =>
        {
            m.AddEntityFrameworkCoreTransport<AppDbContext>(
                [Queues.Async, Queues.Failed],
                o => o.PollingInterval = TimeSpan.FromMilliseconds(50));
            if (withFailureQueue)
                m.FailureQueue(Queues.Failed);

            configure(m);
        });

        _provider = services.BuildServiceProvider();
        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
        return _provider;
    }

    private async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = _provider!.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private Task<List<MessengerMessage>> RowsAsync() =>
        InScopeAsync(sp => sp.GetRequiredService<AppDbContext>().Set<MessengerMessage>().AsNoTracking().OrderBy(m => m.Id).ToListAsync(Ct));

    // Receives up to count messages, moving the fake clock forward so polling and delays progress.
    private async Task<List<IReceivedMessage>> ReceiveAsync(QueueName queue, int count, TimeSpan? timeout = null)
    {
        await using var scope = _provider!.CreateAsyncScope();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(10));
        using var ticker = Tick(cts.Token);

        var received = new List<IReceivedMessage>();
        try
        {
            var receiver = scope.ServiceProvider.GetRequiredService<EntityFrameworkCoreTransport<AppDbContext>>();
            await foreach (var message in receiver.ReceiveAsync(queue, cts.Token))
            {
                received.Add(message);
                if (received.Count == count)
                    break;
            }
        }
        catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
        {
            // Timed out: return what arrived.
        }

        return received;
    }

    private Timer Tick(CancellationToken ct) =>
        new(_ => { if (!ct.IsCancellationRequested) _time.Advance(TimeSpan.FromMilliseconds(50)); }, null, 0, 10);

    private async Task SendAsync(object message, params IStamp[] stamps)
    {
        await InScopeAsync(async sp =>
        {
            var transport = sp.GetRequiredService<EntityFrameworkCoreTransport<AppDbContext>>();
            await transport.SendAsync(Queues.Async, new Envelope(message, stamps), Ct);
            await transport.CommitAsync(Ct);
            return 0;
        });
    }

    [Fact]
    public async Task Send_StagesTheMessageInTheApplicationsDbContext_UntilItSaves()
    {
        Build(m => m.Route<OrderPlaced>().To(Queues.Async));

        await InScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            db.Orders.Add(new Order { Number = "A-1" });
            var result = await sp.GetRequiredService<IMessageBus>().DispatchAsync(new OrderPlaced("A-1"), Ct);

            Assert.True(result.IsSuccess);
            Assert.Empty(await RowsAsync());

            await db.SaveChangesAsync(Ct);
            return 0;
        });

        var row = Assert.Single(await RowsAsync());
        Assert.Equal("async", row.QueueName);
        Assert.Equal(_time.GetUtcNow().UtcDateTime, row.AvailableAt);
        Assert.Null(row.LockedUntil);
    }

    [Fact]
    public async Task Send_WithoutSaving_SendsNothing()
    {
        Build(m => m.Route<OrderPlaced>().To(Queues.Async));

        await InScopeAsync(sp => sp.GetRequiredService<IMessageBus>().DispatchAsync(new OrderPlaced("A-1"), Ct));

        Assert.Empty(await RowsAsync());
    }

    [Fact]
    public async Task Send_WithADelay_SetsWhenTheMessageBecomesAvailable()
    {
        Build(_ => { });

        await SendAsync(new OrderPlaced("A-1"), new DelayStamp(TimeSpan.FromMinutes(10)));

        Assert.Equal(_time.GetUtcNow().UtcDateTime.AddMinutes(10), Assert.Single(await RowsAsync()).AvailableAt);
    }

    [Fact]
    public async Task Receive_ReturnsTheMessagesOfTheQueueInOrderAndReservesThem()
    {
        Build(_ => { });
        await SendAsync(new OrderPlaced("A-1"));
        await SendAsync(new OrderPlaced("A-2"));

        var received = await ReceiveAsync(Queues.Async, 2);

        Assert.Equal([new OrderPlaced("A-1"), new OrderPlaced("A-2")], received.Select(r => r.Envelope.Message));
        Assert.All(await RowsAsync(), row => Assert.NotNull(row.LockedUntil));
    }

    [Fact]
    public async Task Receive_SkipsMessagesThatAreNotAvailableYet()
    {
        Build(_ => { });
        await SendAsync(new OrderPlaced("later"), new DelayStamp(TimeSpan.FromHours(1)));
        await SendAsync(new OrderPlaced("now"));

        var received = await ReceiveAsync(Queues.Async, 2, TimeSpan.FromSeconds(1));

        Assert.Equal([new OrderPlaced("now")], received.Select(r => r.Envelope.Message));
    }

    [Fact]
    public async Task AReservedMessage_IsNotReceivedAgainUntilTheReservationExpires()
    {
        Build(_ => { });
        await SendAsync(new OrderPlaced("A-1"));
        Assert.Single(await ReceiveAsync(Queues.Async, 1));

        Assert.Empty(await ReceiveAsync(Queues.Async, 1, TimeSpan.FromMilliseconds(500)));

        _time.Advance(TimeSpan.FromMinutes(6));
        var again = Assert.Single(await ReceiveAsync(Queues.Async, 1));
        Assert.Equal(new OrderPlaced("A-1"), again.Envelope.Message);
    }

    [Fact]
    public async Task AckAndReject_DeleteTheMessage()
    {
        Build(_ => { });
        await SendAsync(new OrderPlaced("A-1"));
        await SendAsync(new OrderPlaced("A-2"));
        var received = await ReceiveAsync(Queues.Async, 2);

        await received[0].AckAsync(Ct);
        await received[1].RejectAsync(Ct);

        Assert.Empty(await RowsAsync());
    }

    [Fact]
    public async Task ReceiversCompetingForAQueue_GetEachMessageOnce()
    {
        const int receivers = 3;
        const int messagesPerRound = 30;
        Build(_ => { });

        for (var round = 0; round < 3; round++)
        {
            for (var i = 0; i < messagesPerRound; i++)
                await SendAsync(new OrderPlaced($"{round}-{i}"));

            var received = new ConcurrentQueue<string>();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            using var ticker = Tick(cts.Token);

            // Without acknowledging, so every message stays reserved and a second delivery would be counted.
            async Task ReceiveUntilCancelledAsync()
            {
                await using var scope = _provider!.CreateAsyncScope();
                var receiver = scope.ServiceProvider.GetRequiredService<EntityFrameworkCoreTransport<AppDbContext>>();
                try
                {
                    await foreach (var message in receiver.ReceiveAsync(Queues.Async, cts.Token))
                        received.Enqueue(((OrderPlaced)message.Envelope.Message).Number);
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested)
                {
                }
            }

            var receiving = Enumerable.Range(0, receivers).Select(_ => Task.Run(ReceiveUntilCancelledAsync, Ct)).ToList();
            while (received.Count < messagesPerRound && !cts.IsCancellationRequested)
                await Task.Delay(10, Ct);

            // Give a duplicate time to arrive, then stop the receivers.
            await Task.Delay(300, Ct);
            await cts.CancelAsync();
            await Task.WhenAll(receiving);

            var expected = Enumerable.Range(0, messagesPerRound).Select(i => $"{round}-{i}").Order();
            Assert.Equal(expected, received.Order());
        }
    }

    [Fact]
    public async Task AMessageDeliveredAgainAfterItsReservationExpired_CanBeAcknowledgedByBothReceivers()
    {
        Build(_ => { });
        await SendAsync(new OrderPlaced("A-1"));
        var first = Assert.Single(await ReceiveAsync(Queues.Async, 1));

        // The first handler is still running when its reservation expires, so the message is delivered again.
        _time.Advance(TimeSpan.FromMinutes(6));
        var second = Assert.Single(await ReceiveAsync(Queues.Async, 1));
        Assert.Equal(first.Envelope.Message, second.Envelope.Message);

        await second.AckAsync(Ct);
        await first.AckAsync(Ct);
        await first.RejectAsync(Ct);

        Assert.Empty(await RowsAsync());
    }

    [Fact]
    public async Task AcknowledgingAMessageTwice_LeavesTheOtherMessages()
    {
        Build(_ => { });
        await SendAsync(new OrderPlaced("A-1"));
        await SendAsync(new OrderPlaced("A-2"));
        var secondId = (await RowsAsync())[1].Id;
        var received = await ReceiveAsync(Queues.Async, 2);

        await received[0].AckAsync(Ct);
        await received[0].AckAsync(Ct);

        Assert.Equal(secondId, Assert.Single(await RowsAsync()).Id);
    }

    [Fact]
    public async Task AMessageThatCannotBeDeserialized_MovesToTheFailureQueueAsItIs()
    {
        var provider = Build(_ => { });
        await SendAsync(NotDeserializable.Create());
        await SendAsync(new OrderPlaced("A-2"));

        var received = Assert.Single(await ReceiveAsync(Queues.Async, 1));

        Assert.Equal(new OrderPlaced("A-2"), received.Envelope.Message);
        var setAside = (await RowsAsync())[0];
        Assert.Equal("failed", setAside.QueueName);
        Assert.Equal(MessengerErrorCodes.NotDeserializable, setAside.ErrorCode);
        Assert.Null(setAside.LockedUntil);
        Assert.Contains(
            provider.GetRequiredService<FakeLogCollector>().GetSnapshot(),
            r => r.Level == LogLevel.Error && r.Message.Contains("could not be deserialized", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AMessageThatCannotBeDeserialized_WithoutAFailureQueue_StaysButIsNeverDelivered()
    {
        Build(_ => { }, withFailureQueue: false);
        await SendAsync(NotDeserializable.Create());

        Assert.Empty(await ReceiveAsync(Queues.Async, 1, TimeSpan.FromMilliseconds(500)));
        _time.Advance(TimeSpan.FromDays(365));
        Assert.Empty(await ReceiveAsync(Queues.Async, 1, TimeSpan.FromMilliseconds(500)));

        var row = Assert.Single(await RowsAsync());
        Assert.Equal("async", row.QueueName);
    }

    [Fact]
    public async Task Worker_HandlesAMessageDispatchedAndSavedByTheApplication()
    {
        Build(m => m.AddHandler<OrderPlacedHandler>().Route<OrderPlaced>().To(Queues.Async).AddWorker(Queues.Async));
        await StartWorkerAsync();

        await InScopeAsync(async sp =>
        {
            await sp.GetRequiredService<IMessageBus>().DispatchAsync(new OrderPlaced("A-1"), Ct);
            return await sp.GetRequiredService<AppDbContext>().SaveChangesAsync(Ct);
        });
        await _probe.WaitForAsync(1);

        Assert.Equal(["OrderPlaced:A-1"], _probe.Entries);
        await WaitUntilAsync(async () => (await RowsAsync()).Count == 0);
    }

    [Fact]
    public async Task Worker_SavesTheRetryItSends()
    {
        Build(m => m.AddHandler<FlakyHandler>().Route<FlakyJob>().To(Queues.Async).AddWorker(Queues.Async, o => o.Jitter = 0));
        await StartWorkerAsync();

        await SendAsync(new FlakyJob());
        await _probe.WaitForAsync(2);

        Assert.Equal(["Flaky:failed", "Flaky:ok"], _probe.Entries);
        await WaitUntilAsync(async () => (await RowsAsync()).Count == 0);
    }

    [Fact]
    public void AddingTheTransportTwiceForTheSameContext_Throws()
    {
        var services = new ServiceCollection();

        var exception = Assert.Throws<InvalidOperationException>(() => services.AddMessenger(m => m
            .AddEntityFrameworkCoreTransport<AppDbContext>(Queues.Async)
            .AddEntityFrameworkCoreTransport<AppDbContext>(Queues.Other)));

        Assert.Contains("add all its queues in one call", exception.Message);
    }

    [Fact]
    public async Task TheTransport_ResolvesInAScope_WithoutHoldingTheApplicationsDbContextBeyondIt()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite($"Data Source={_databasePath}"));
        services.AddMessenger(m => m.AddEntityFrameworkCoreTransport<AppDbContext>(Queues.Async));
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        await using var scope = provider.CreateAsyncScope();

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<EntityFrameworkCoreTransport<AppDbContext>>());
    }

    [Fact]
    public void Options_RejectInvalidValues()
    {
        var options = new EntityFrameworkCoreTransportOptions();

        Assert.Throws<ArgumentOutOfRangeException>(() => options.PollingInterval = TimeSpan.Zero);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.LockDuration = TimeSpan.Zero);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.BatchSize = 0);
    }

    [Fact]
    public void AddMessengerMessages_MapsTheTableWithItsIndex()
    {
        Build(_ => { });
        using var scope = _provider!.CreateScope();

        var entity = scope.ServiceProvider.GetRequiredService<AppDbContext>().Model.FindEntityType(typeof(MessengerMessage))!;

        Assert.Equal("messenger_messages", entity.GetTableName());
        Assert.Contains(entity.GetIndexes(), i => i.Properties.Select(p => p.Name).SequenceEqual(["QueueName", "AvailableAt", "Id"]));
        Assert.Equal(80, entity.FindProperty(nameof(MessengerMessage.QueueName))!.GetMaxLength());
    }

    private async Task StartWorkerAsync()
    {
        _worker = Assert.Single(_provider!.GetServices<IHostedService>());
        await _worker.StartAsync(Ct);
        _ = Task.Run(async () =>
        {
            while (!Ct.IsCancellationRequested && _worker is not null)
            {
                _time.Advance(TimeSpan.FromMilliseconds(500));
                await Task.Delay(10, Ct);
            }
        }, Ct);
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        for (var i = 0; i < 500; i++)
        {
            if (await condition())
                return;

            await Task.Delay(20, Ct);
        }

        Assert.Fail("The condition was not met in time.");
    }

    public async ValueTask DisposeAsync()
    {
        var worker = _worker;
        _worker = null;
        if (worker is not null)
            await worker.StopAsync(CancellationToken.None);

        if (_provider is not null)
            await _provider.DisposeAsync();

        _probe.Dispose();
        SqliteConnection.ClearAllPools();
        File.Delete(_databasePath);
    }
}