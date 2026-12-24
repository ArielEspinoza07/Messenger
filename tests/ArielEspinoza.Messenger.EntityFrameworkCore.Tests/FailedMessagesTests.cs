using ArielEspinoza.Messenger.Abstractions;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;

namespace ArielEspinoza.Messenger.EntityFrameworkCore.Tests;

public sealed class FailedMessagesTests : IAsyncDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"messenger-failed-{Guid.NewGuid():N}.db");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly Probe _probe = new();
    private readonly Gateway _gateway = new();
    private readonly ServiceProvider _provider;
    private IHostedService? _worker;

    public FailedMessagesTests()
    {
        var services = new ServiceCollection();
        services.AddFakeLogging();
        services.AddSingleton<TimeProvider>(_time);
        services.AddSingleton(_probe);
        services.AddSingleton(_gateway);
        services.AddDbContext<AppDbContext>(o => o.UseSqlite($"Data Source={_databasePath}"));
        services.AddMessenger(m => m
            .AddEntityFrameworkCoreTransport<AppDbContext>(
                [Queues.Async, Queues.Failed],
                o => o.PollingInterval = TimeSpan.FromMilliseconds(50))
            .FailureQueue(Queues.Failed)
            .AddHandler<PaymentJobHandler>()
            .Route<PaymentJob>().To(Queues.Async)
            .AddWorker(Queues.Async));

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

    private Task<List<MessengerMessage>> RowsAsync() =>
        InScopeAsync(sp => sp.GetRequiredService<AppDbContext>().Set<MessengerMessage>().AsNoTracking().OrderBy(m => m.Id).ToListAsync(Ct));

    private async Task StartWorkerAsync()
    {
        _worker = Assert.Single(_provider.GetServices<IHostedService>());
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

    private Task<int> DispatchAsync(object message) => InScopeAsync(async sp =>
    {
        await sp.GetRequiredService<IMessageBus>().DispatchAsync(message, Ct);
        return await sp.GetRequiredService<AppDbContext>().SaveChangesAsync(Ct);
    });

    private async Task<List<MessengerMessage>> WaitForFailedAsync(int count)
    {
        for (var i = 0; i < 500; i++)
        {
            var failed = (await RowsAsync()).Where(r => r.QueueName == "failed").ToList();
            if (failed.Count == count)
                return failed;

            await Task.Delay(20, Ct);
        }

        throw new TimeoutException($"Expected {count} failed messages.");
    }

    private async Task StoreFailedAsync(object message, string errorCode)
    {
        await InScopeAsync(async sp =>
        {
            var transport = sp.GetRequiredService<EntityFrameworkCoreTransport<AppDbContext>>();
            var envelope = new Envelope(message, new ErrorDetailsStamp(errorCode, "It failed.", Queues.Async, _time.GetUtcNow()));
            await transport.SendAsync(Queues.Failed, envelope, Ct);
            await transport.CommitAsync(Ct);
            return 0;
        });
    }

    [Fact]
    public async Task AFailedMessage_CanBeReviewedAndRetried_UntilItIsHandled()
    {
        await StartWorkerAsync();
        await DispatchAsync(new PaymentJob("P-1"));

        var row = Assert.Single(await WaitForFailedAsync(1));
        Assert.Equal("Payments.Declined", row.ErrorCode);
        Assert.Contains(nameof(PaymentJob), row.MessageType, StringComparison.Ordinal);

        var failed = await InScopeAsync(sp => sp.GetRequiredService<IFailedMessageReader>().ListAsync(0, 10, ct: Ct));
        var message = Assert.Single(failed.Value);
        Assert.Equal(new PaymentJob("P-1"), message.Message);
        Assert.Equal(Queues.Async, message.Queue);

        _gateway.Down = false;
        var retried = await InScopeAsync(sp => sp.GetRequiredService<IFailedMessageRetrier>().RetryAsync(message.Id, Ct));

        Assert.True(retried.IsSuccess);
        await _probe.WaitForAsync(2);
        Assert.Equal(["Payment:P-1:failed", "Payment:P-1:ok"], _probe.Entries);
    }

    [Fact]
    public async Task Filters_UseTheMessageTypeAndErrorCodeColumns()
    {
        await StoreFailedAsync(new OrderPlaced("A-1"), "Orders.Invalid");
        await StoreFailedAsync(new OrderPlaced("A-2"), "Gateway.Timeout");
        await StoreFailedAsync(new PaymentJob("P-1"), "Gateway.Timeout");
        var orderType = (await RowsAsync())[0].MessageType;

        var counts = await InScopeAsync(async sp =>
        {
            var failed = sp.GetRequiredService<IFailedMessageReader>();
            return (
                All: (await failed.CountAsync(ct: Ct)).Value,
                Orders: (await failed.CountAsync(new FailedMessageFilter { MessageType = orderType }, Ct)).Value,
                Timeouts: (await failed.CountAsync(new FailedMessageFilter { ErrorCode = "Gateway.Timeout" }, Ct)).Value,
                Both: (await failed.CountAsync(new FailedMessageFilter { MessageType = orderType, ErrorCode = "Gateway.Timeout" }, Ct)).Value);
        });

        Assert.Equal((3, 2, 2, 1), counts);
    }

    [Fact]
    public async Task RetryAll_SendsTheSelectedMessagesBack_AndDiscardAll_RemovesTheRest()
    {
        await StoreFailedAsync(new PaymentJob("P-1"), "Gateway.Timeout");
        await StoreFailedAsync(new PaymentJob("P-2"), "Gateway.Timeout");
        await StoreFailedAsync(new OrderPlaced("A-1"), "Orders.Invalid");

        var retried = await InScopeAsync(sp =>
            sp.GetRequiredService<IFailedMessageRetrier>().RetryAllAsync(new FailedMessageFilter { ErrorCode = "Gateway.Timeout" }, Ct));
        var discarded = await InScopeAsync(sp => sp.GetRequiredService<IFailedMessageDiscarder>().DiscardAllAsync(ct: Ct));

        Assert.Equal(2, retried.Value);
        Assert.Equal(1, discarded.Value);
        var rows = await RowsAsync();
        Assert.All(rows, r => Assert.Equal(("async", (string?)null), (r.QueueName, r.ErrorCode)));
        Assert.Equal(2, rows.Count);
    }

    [Fact]
    public async Task AClaimedMessage_CannotBeClaimedAgain_UntilTheReservationExpires()
    {
        await StoreFailedAsync(new PaymentJob("P-1"), "Gateway.Timeout");
        var id = (await RowsAsync())[0].Id.ToString(System.Globalization.CultureInfo.InvariantCulture);

        var (first, second) = await InScopeAsync(async sp =>
        {
            var browser = sp.GetRequiredService<EntityFrameworkCoreTransport<AppDbContext>>();
            return (await browser.ClaimAsync(Queues.Failed, id, Ct), await browser.ClaimAsync(Queues.Failed, id, Ct));
        });
        var discarded = await InScopeAsync(sp => sp.GetRequiredService<IFailedMessageDiscarder>().DiscardAsync(id, Ct));

        Assert.True(first);
        Assert.False(second);
        Assert.Equal(MessengerErrorCodes.FailedMessageInUse, discarded.Error.Code);

        _time.Advance(TimeSpan.FromMinutes(6));
        Assert.True((await InScopeAsync(sp => sp.GetRequiredService<IFailedMessageDiscarder>().DiscardAsync(id, Ct))).IsSuccess);
    }

    [Fact]
    public async Task BatchesClaimedAtTheSameTime_DoNotShareMessages()
    {
        const int stored = 15;
        for (var i = 0; i < stored; i++)
            await StoreFailedAsync(new PaymentJob($"P-{i}"), "Gateway.Timeout");

        // SQLite waits for its write lock synchronously, so each claim runs on a thread of its own.
        var batches = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(() => InScopeAsync(
            sp => sp.GetRequiredService<EntityFrameworkCoreTransport<AppDbContext>>().ClaimBatchAsync(Queues.Failed, 10, null, Ct)), Ct)));
        var rest = await InScopeAsync(
            sp => sp.GetRequiredService<EntityFrameworkCoreTransport<AppDbContext>>().ClaimBatchAsync(Queues.Failed, stored, null, Ct));

        var claimed = batches.SelectMany(b => b).Concat(rest).Select(m => m.Id).ToList();
        Assert.Equal(stored, claimed.Count);
        Assert.Equal(stored, claimed.Distinct().Count());
    }

    [Fact]
    public async Task AnUnknownOrMalformedId_IsNotFound()
    {
        var results = await InScopeAsync(async sp =>
        {
            var failed = sp.GetRequiredService<IFailedMessageReader>();
            return new[] { await failed.FindAsync("999", Ct), await failed.FindAsync("not-a-number", Ct) };
        });

        Assert.All(results, r => Assert.Equal(MessengerErrorCodes.FailedMessageNotFound, r.Error.Code));
    }

    public async ValueTask DisposeAsync()
    {
        var worker = _worker;
        _worker = null;
        if (worker is not null)
            await worker.StopAsync(CancellationToken.None);

        await _provider.DisposeAsync();
        _probe.Dispose();
        SqliteConnection.ClearAllPools();
        File.Delete(_databasePath);
    }
}