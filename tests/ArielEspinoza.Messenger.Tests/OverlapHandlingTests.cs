using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Results;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;

namespace ArielEspinoza.Messenger.Tests;

public sealed class OverlapHandlingTests : IDisposable
{
    public sealed record SyncCustomer(int CustomerId, string? Region = "eu");

    public sealed class Behavior
    {
        public List<string> Entries { get; } = [];

        public Func<SyncCustomer, Result> Outcome { get; set; } = _ => Result.Success();

        public bool HeldWhileHandled { get; set; }
    }

    public sealed class SyncCustomerHandler(Behavior behavior, IMessageLockStore locks) : IMessageHandler<SyncCustomer>
    {
        public async Task<Result> HandleAsync(SyncCustomer message, CancellationToken ct)
        {
            behavior.Entries.Add($"Sync:{message.CustomerId}");
            behavior.HeldWhileHandled = await locks.TryAcquireAsync($"customers:{message.CustomerId}", TimeSpan.FromMinutes(1), ct) is null;
            return behavior.Outcome(message);
        }
    }

    public sealed class RecordingMiddleware(Behavior behavior) : IMessageMiddleware
    {
        public Task<Result> InvokeAsync(Envelope envelope, MessagePipelineNext nextStep, CancellationToken ct)
        {
            behavior.Entries.Add("Middleware");
            return nextStep(envelope, ct);
        }
    }

    public sealed class ThrowingMiddleware : IMessageMiddleware
    {
        public Task<Result> InvokeAsync(Envelope envelope, MessagePipelineNext nextStep, CancellationToken ct) =>
            throw new InvalidOperationException("The middleware broke.");
    }

    private static readonly TimeSpan LockFor = TimeSpan.FromMinutes(5);

    private readonly Behavior _behavior = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private ServiceProvider? _provider;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ServiceProvider Build(Action<MessengerBuilder>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddFakeLogging();
        services.AddSingleton(_behavior);
        services.AddSingleton<TimeProvider>(_time);
        services.AddMessenger(m =>
        {
            m.Message<SyncCustomer>("customers")
                .AddHandler<SyncCustomerHandler>()
                .WithoutOverlapping<SyncCustomer>(c => c.CustomerId, o => o.LockFor = LockFor);
            configure?.Invoke(m);
        });

        return _provider = services.BuildServiceProvider();
    }

    private async Task<Result> DispatchAsync(SyncCustomer message)
    {
        await using var scope = _provider!.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMessageBus>().DispatchAsync(message, Ct);
    }

    private Task<IMessageLock?> AcquireAsync(string key) =>
        _provider!.GetRequiredService<IMessageLockStore>().TryAcquireAsync(key, LockFor, Ct);

    private IReadOnlyList<FakeLogRecord> Logs => _provider!.GetRequiredService<FakeLogCollector>().GetSnapshot();

    [Fact]
    public async Task AMessage_IsHandledUnderItsLock_AndReleasesIt()
    {
        Build();

        var result = await DispatchAsync(new SyncCustomer(42));

        Assert.True(result.IsSuccess);
        Assert.True(_behavior.HeldWhileHandled);
        Assert.NotNull(await AcquireAsync("customers:42"));
    }

    [Fact]
    public async Task WhileTheLockIsHeld_ASyncDispatchFailsWithOverlapping_AndRunsNoMiddlewareNorHandler()
    {
        Build(m => m.UseHandleMiddleware<RecordingMiddleware>());
        await using var held = await AcquireAsync("customers:42");

        var result = await DispatchAsync(new SyncCustomer(42));

        Assert.Equal(MessengerErrorCodes.Overlapping, result.Error.Code);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
        Assert.Contains("customers:42", result.Error.Message, StringComparison.Ordinal);
        Assert.Empty(_behavior.Entries);
    }

    [Fact]
    public async Task MessagesWithAnotherKey_AreNotBlocked()
    {
        Build();
        await using var held = await AcquireAsync("customers:7");

        Assert.True((await DispatchAsync(new SyncCustomer(42))).IsSuccess);
    }

    [Fact]
    public async Task AFailedHandling_ReleasesTheLock()
    {
        Build();
        _behavior.Outcome = _ => Result.Failure(Error.Failure("Customers.Down", "Down."));

        Assert.Equal("Customers.Down", (await DispatchAsync(new SyncCustomer(42))).Error.Code);
        Assert.NotNull(await AcquireAsync("customers:42"));
    }

    [Fact]
    public async Task AnException_ReleasesTheLock()
    {
        Build(m => m.UseHandleMiddleware<ThrowingMiddleware>());

        await Assert.ThrowsAsync<InvalidOperationException>(() => DispatchAsync(new SyncCustomer(42)));
        Assert.NotNull(await AcquireAsync("customers:42"));
    }

    [Fact]
    public async Task ALockThatExpiresWhileTheMessageIsHandled_IsReportedAsAWarning()
    {
        Build();
        _behavior.Outcome = _ =>
        {
            _time.Advance(LockFor + TimeSpan.FromSeconds(1));
            return Result.Success();
        };

        Assert.True((await DispatchAsync(new SyncCustomer(42))).IsSuccess);

        var warning = Assert.Single(Logs, r => r.Level == LogLevel.Warning);
        Assert.Contains("'customers:42' expired after 00:05:00", warning.Message, StringComparison.Ordinal);
        Assert.Contains("Raise LockFor", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEmptyKey_FailsTheMessage_WithoutRunningItsHandler()
    {
        var services = new ServiceCollection();
        services.AddFakeLogging();
        services.AddSingleton(_behavior);
        services.AddMessenger(m => m.AddHandler<SyncCustomerHandler>().WithoutOverlapping<SyncCustomer>(c => c.Region));
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        var result = await scope.ServiceProvider.GetRequiredService<IMessageBus>().DispatchAsync(new SyncCustomer(42, Region: null), Ct);

        Assert.Equal(MessengerErrorCodes.UnhandledException, result.Error.Code);
        Assert.Contains("needs a key for every message", result.Error.Message, StringComparison.Ordinal);
        Assert.Empty(_behavior.Entries);
    }

    [Fact]
    public async Task MessagesNotDeclared_TakeNoLock()
    {
        var services = new ServiceCollection();
        services.AddFakeLogging();
        services.AddSingleton(_behavior);
        services.AddSingleton<IMessageLockStore, Locking.InMemoryMessageLockStore>();
        services.AddMessenger(m => m.AddHandler<SyncCustomerHandler>());
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        Assert.True((await scope.ServiceProvider.GetRequiredService<IMessageBus>().DispatchAsync(new SyncCustomer(42), Ct)).IsSuccess);
        Assert.False(_behavior.HeldWhileHandled);
    }

    public void Dispose() => _provider?.Dispose();
}