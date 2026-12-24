using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Messenger.Tests.Support;
using ArielEspinoza.Messenger.Transports;
using ArielEspinoza.Results;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;

namespace ArielEspinoza.Messenger.Tests;

public sealed class OverlapWorkerTests : IAsyncDisposable
{
    public sealed record Export(int CustomerId, string Name, bool Wait = false);

    public sealed record FlakyExport(int CustomerId);

    // Counts the handlings running at once; an export that waits holds until the probe's gate opens.
    public sealed class Running
    {
        private int _now;

        public int Max { get; private set; }

        public void Enter()
        {
            var now = Interlocked.Increment(ref _now);
            lock (this)
                Max = Math.Max(Max, now);
        }

        public void Leave() => Interlocked.Decrement(ref _now);
    }

    public sealed class ExportHandler(Probe probe, Running running, IMessageContext context) : IMessageHandler<Export>
    {
        public async Task<Result> HandleAsync(Export message, CancellationToken ct)
        {
            running.Enter();
            try
            {
                probe.Add($"{message.Name}:retry {context.Current?.Last<RedeliveryStamp>()?.RetryCount ?? 0}");
                if (message.Wait)
                    await probe.Gate.Task.WaitAsync(ct);

                return Result.Success();
            }
            finally
            {
                running.Leave();
            }
        }
    }

    public sealed class FlakyExportHandler(Probe probe) : IMessageHandler<FlakyExport>
    {
        public Task<Result> HandleAsync(FlakyExport message, CancellationToken ct)
        {
            var first = !probe.Entries.Contains("Flaky:failed");
            probe.Add(first ? "Flaky:failed" : "Flaky:ok");
            return Task.FromResult(first ? Result.Failure(Error.Failure("Export.Down", "Down.")) : Result.Success());
        }
    }

    private readonly Probe _probe = new();
    private readonly Running _running = new();
    private readonly FakeTimeProvider _time = new();
    private ServiceProvider? _provider;
    private IHostedService? _worker;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task StartAsync(WhenLocked whenLocked = WhenLocked.Delay)
    {
        var services = new ServiceCollection();
        services.AddFakeLogging();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Debug));
        services.AddSingleton(_probe);
        services.AddSingleton(_running);
        services.AddSingleton<TimeProvider>(_time);
        services.AddMessenger(m => m
            .AddInMemoryTransport(Queues.Async, Queues.Failed)
            .FailureQueue(Queues.Failed)
            .AddHandler<ExportHandler>()
            .AddHandler<FlakyExportHandler>()
            .Route<Export>().To(Queues.Async)
            .Route<FlakyExport>().To(Queues.Async)
            .WithoutOverlapping<Export>(e => e.CustomerId, o => o.WhenLocked = whenLocked)
            .WithoutOverlapping<FlakyExport>(e => e.CustomerId)
            .AddWorker(Queues.Async, o =>
            {
                o.Concurrency = 2;
                o.InitialDelay = TimeSpan.FromSeconds(1);
                o.Jitter = 0;
            }));

        _provider = services.BuildServiceProvider();
        _worker = Assert.Single(_provider.GetServices<IHostedService>());
        await _worker.StartAsync(Ct);
    }

    private async Task DispatchAsync(object message, params IStamp[] stamps)
    {
        await using var scope = _provider!.CreateAsyncScope();
        Assert.True((await scope.ServiceProvider.GetRequiredService<IMessageBus>().DispatchAsync(message, stamps, Ct)).IsSuccess);
    }

    // Moves the fake clock forward until the condition holds, so delayed messages are delivered.
    private async Task AdvanceUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(10, Ct);
        }

        Assert.True(condition());
    }

    // Real time for the worker to take a message: the fake clock does not move.
    private static Task SettleAsync() => Task.Delay(200, Ct);

    private IReadOnlyList<FakeLogRecord> Logs => _provider!.GetRequiredService<FakeLogCollector>().GetSnapshot();

    [Fact]
    public async Task MessagesWithTheSameKey_AreNeverHandledAtTheSameTime_TheSecondIsDelayed()
    {
        await StartAsync();

        await DispatchAsync(new Export(42, "first", Wait: true));
        await _probe.WaitForAsync(1);
        await DispatchAsync(new Export(42, "second"));
        await SettleAsync();

        Assert.Equal(["first:retry 0"], _probe.Entries);
        Assert.Contains(Logs, r => r.Level == LogLevel.Debug && r.Message.Contains("waits for another message with the same lock key", StringComparison.Ordinal));

        _probe.Gate.SetResult();
        await AdvanceUntilAsync(() => _probe.Entries.Count == 2);

        Assert.Equal(["first:retry 0", "second:retry 0"], _probe.Entries);
        Assert.Equal(1, _running.Max);
    }

    [Fact]
    public async Task MessagesWithDifferentKeys_AreHandledAtTheSameTime()
    {
        await StartAsync();

        await DispatchAsync(new Export(42, "first", Wait: true));
        await DispatchAsync(new Export(7, "other", Wait: true));
        await _probe.WaitForAsync(2);

        Assert.Equal(2, _running.Max);
        _probe.Gate.SetResult();
    }

    [Fact]
    public async Task Discard_AcknowledgesTheLockedMessageWithoutHandlingIt()
    {
        await StartAsync(WhenLocked.Discard);

        await DispatchAsync(new Export(42, "first", Wait: true));
        await _probe.WaitForAsync(1);
        await DispatchAsync(new Export(42, "second"));
        await SettleAsync();
        _probe.Gate.SetResult();

        for (var i = 0; i < 30; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(10, Ct);
        }

        Assert.Equal(["first:retry 0"], _probe.Entries);
        Assert.Contains(Logs, r => r.Level == LogLevel.Information && r.Message.Contains("was discarded", StringComparison.Ordinal));
        Assert.DoesNotContain(Logs, r => r.Message.Contains("failure queue", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ADelayedMessage_KeepsItsRetryCount()
    {
        await StartAsync();
        await using (var held = await _provider!.GetRequiredService<IMessageLockStore>().TryAcquireAsync($"{typeof(Export).FullName}:42", TimeSpan.FromHours(1), Ct))
        {
            await DispatchAsync(new Export(42, "retried"), new RedeliveryStamp(2));
            await SettleAsync();
            Assert.Empty(_probe.Entries);
        }

        await AdvanceUntilAsync(() => _probe.Entries.Count == 1);

        Assert.Equal(["retried:retry 2"], _probe.Entries);
    }

    [Fact]
    public async Task AFailure_ReleasesTheLock_SoTheRetryIsHandled()
    {
        await StartAsync();

        await DispatchAsync(new FlakyExport(42));
        await _probe.WaitForAsync(1);
        await AdvanceUntilAsync(() => _probe.Entries.Contains("Flaky:ok"));

        Assert.Equal(["Flaky:failed", "Flaky:ok"], _probe.Entries);
        Assert.DoesNotContain(Logs, r => r.Message.Contains("same lock key", StringComparison.Ordinal));
    }

    public async ValueTask DisposeAsync()
    {
        _probe.Gate.TrySetResult();
        if (_worker is not null)
            await _worker.StopAsync(CancellationToken.None);
        if (_provider is not null)
            await _provider.DisposeAsync();
        _probe.Dispose();
    }
}