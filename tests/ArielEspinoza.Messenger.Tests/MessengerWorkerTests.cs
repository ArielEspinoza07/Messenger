using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Messenger.Tests.Support;
using ArielEspinoza.Messenger.Transports;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;

namespace ArielEspinoza.Messenger.Tests;

public sealed class MessengerWorkerTests : IAsyncDisposable
{
    private readonly Probe _probe = new();
    private readonly FakeTimeProvider _time = new();
    private ServiceProvider? _provider;
    private IHostedService? _worker;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<ServiceProvider> StartAsync(Action<MessengerBuilder> configure, bool withFailureQueue = true)
    {
        var services = new ServiceCollection();
        services.AddFakeLogging();
        services.AddSingleton(_probe);
        services.AddSingleton<TimeProvider>(_time);
        services.AddMessenger(m =>
        {
            m.AddInMemoryTransport(Queues.Async, Queues.Failed);
            m.AddHandler<JobHandler>()
                .AddHandler<SteadyHandler>()
                .AddHandler<FlakyHandler>()
                .AddHandler<InvalidJobHandler>()
                .AddHandler<AlwaysFailingHandler>()
                .AddHandler<SlowHandler>();
            if (withFailureQueue)
                m.FailureQueue(Queues.Failed);

            configure(m);
        });

        _provider = services.BuildServiceProvider();
        _worker = Assert.Single(_provider.GetServices<IHostedService>());
        await _worker.StartAsync(Ct);
        return _provider;
    }

    private async Task DispatchAsync(object message)
    {
        using var scope = _provider!.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<IMessageBus>().DispatchAsync(message, Ct);
        Assert.True(result.IsSuccess);
    }

    // Moves the fake clock forward until the condition holds, so delayed retries are delivered.
    private async Task AdvanceUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(10, Ct);
        }

        Assert.True(condition());
    }

    private async Task<Envelope> ReceiveFailedAsync()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(TimeSpan.FromSeconds(10));
        await foreach (var message in _provider!.GetRequiredService<InMemoryTransport>().ReceiveAsync(Queues.Failed, cts.Token))
            return message.Envelope;

        throw new InvalidOperationException("Unreachable.");
    }

    private static void Fast(WorkerOptions options)
    {
        options.InitialDelay = TimeSpan.FromSeconds(1);
        options.Jitter = 0;
    }

    [Fact]
    public async Task Worker_HandlesRoutedMessagesWithAReceivedStamp()
    {
        await StartAsync(m => m.Route<Job>().To(Queues.Async).AddWorker(Queues.Async));

        await DispatchAsync(new Job(1));
        await DispatchAsync(new Job(2));
        await _probe.WaitForAsync(2);

        Assert.Equal(["Job:1:async", "Job:2:async"], _probe.Entries);
    }

    [Fact]
    public async Task Worker_RetriesATransientFailureAfterTheBackoff_WithoutRunningHandlersThatFinished()
    {
        await StartAsync(m => m.Route<FlakyJob>().To(Queues.Async).AddWorker(Queues.Async, Fast));

        await DispatchAsync(new FlakyJob());
        await _probe.WaitForAsync(2);
        await AdvanceUntilAsync(() => _probe.Entries.Contains("Flaky:ok"));

        Assert.Equal(["Steady", "Flaky:failed", "Flaky:ok"], _probe.Entries);
    }

    [Fact]
    public async Task Worker_SendsANonRetryableFailureToTheFailureQueueAtOnce()
    {
        await StartAsync(m => m.Route<InvalidJob>().To(Queues.Async).AddWorker(Queues.Async, Fast));

        await DispatchAsync(new InvalidJob());
        var failed = await ReceiveFailedAsync();

        Assert.Equal(["Invalid"], _probe.Entries);
        Assert.IsType<InvalidJob>(failed.Message);
        Assert.Equal(new ErrorDetailsStamp("Job.Invalid", "The job is invalid.", Queues.Async, _time.GetUtcNow()), failed.Last<ErrorDetailsStamp>());
        Assert.Null(failed.Last<RedeliveryStamp>());
    }

    [Fact]
    public async Task Worker_AfterTheLastRetry_SendsTheMessageToTheFailureQueue()
    {
        await StartAsync(m => m.Route<AlwaysFailingJob>().To(Queues.Async).AddWorker(Queues.Async, o =>
        {
            Fast(o);
            o.MaxRetries = 2;
        }));

        await DispatchAsync(new AlwaysFailingJob());
        await _probe.WaitForAsync(1);
        await AdvanceUntilAsync(() => _probe.Entries.Count == 3);
        var failed = await ReceiveFailedAsync();

        Assert.Equal(["Failing", "Failing", "Failing"], _probe.Entries);
        Assert.Equal(new RedeliveryStamp(2), failed.Last<RedeliveryStamp>());
        var error = failed.Last<ErrorDetailsStamp>();
        Assert.Equal(("Job.Down", "Still down.", Queues.Async), (error?.Code, error?.Description, error?.Queue));
    }

    [Fact]
    public async Task Worker_WithoutAFailureQueue_DropsTheMessageAndLogsAnError()
    {
        var provider = await StartAsync(m => m.Route<InvalidJob>().To(Queues.Async).AddWorker(Queues.Async), withFailureQueue: false);
        var logs = provider.GetRequiredService<FakeLogCollector>();

        await DispatchAsync(new InvalidJob());
        await _probe.WaitForAsync(1);
        await AdvanceUntilAsync(() => logs.GetSnapshot().Any(r => r.Level == LogLevel.Error));

        Assert.Contains(logs.GetSnapshot(), r => r.Message.Contains("was dropped", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Worker_AMessageWithoutAHandler_GoesToTheFailureQueueWithoutRetries()
    {
        await StartAsync(m => m.Route<OrphanJob>().To(Queues.Async).AddWorker(Queues.Async, Fast));

        await DispatchAsync(new OrphanJob());
        var failed = await ReceiveFailedAsync();

        Assert.Equal(MessengerErrorCodes.NoHandler, failed.Last<ErrorDetailsStamp>()?.Code);
        Assert.Null(failed.Last<RedeliveryStamp>());
    }

    [Fact]
    public async Task Worker_OnStop_LetsTheMessageBeingHandledFinish()
    {
        await StartAsync(m => m.Route<SlowJob>().To(Queues.Async).AddWorker(Queues.Async));
        await DispatchAsync(new SlowJob());
        await _probe.WaitForAsync(1);

        var stopping = _worker!.StopAsync(Ct);
        await Task.Delay(50, Ct);
        Assert.False(stopping.IsCompleted);

        _probe.Gate.SetResult();
        await stopping;

        Assert.Equal(["Slow:started", "Slow:finished"], _probe.Entries);
    }

    [Fact]
    public async Task Worker_CommitsATransactionalSenderInANewScope()
    {
        var services = new ServiceCollection();
        services.AddFakeLogging();
        services.AddSingleton(_probe);
        services.AddScoped<ScopeMarker>();
        services.AddScoped<TransactionalTransport>();
        services.AddMessenger(m => m
            .AddInMemoryTransport(Queues.Async)
            .AddTransport<TransactionalTransport>(Queues.Failed)
            .FailureQueue(Queues.Failed)
            .AddHandler<ScopedFailingHandler>()
            .Route<ScopedFailingJob>().To(Queues.Async)
            .AddWorker(Queues.Async));
        _provider = services.BuildServiceProvider();
        _worker = Assert.Single(_provider.GetServices<IHostedService>());
        await _worker.StartAsync(Ct);

        await DispatchAsync(new ScopedFailingJob());
        await _probe.WaitForAsync(2);

        var handlerScope = _probe.Entries[0]["Handler:".Length..];
        Assert.StartsWith("Committed:failed:ScopedFailingJob:", _probe.Entries[1], StringComparison.Ordinal);
        Assert.DoesNotContain(handlerScope, _probe.Entries[1], StringComparison.Ordinal);
    }

    [Fact]
    public void AddMessenger_RegistersTheConfiguredQueues()
    {
        var services = new ServiceCollection();
        services.AddMessenger(m => m.AddInMemoryTransport(Queues.Failed).FailureQueue(Queues.Failed));

        using var provider = services.BuildServiceProvider();

        Assert.Equal(new MessengerQueues { FailureQueue = Queues.Failed }, provider.GetRequiredService<MessengerQueues>());
    }

    public async ValueTask DisposeAsync()
    {
        if (_worker is not null)
            await _worker.StopAsync(CancellationToken.None);

        if (_provider is not null)
            await _provider.DisposeAsync();
    }
}