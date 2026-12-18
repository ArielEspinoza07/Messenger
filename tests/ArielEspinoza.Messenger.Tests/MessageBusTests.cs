using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Messenger.Handling;
using ArielEspinoza.Messenger.Tests.Support;
using ArielEspinoza.Results;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace ArielEspinoza.Messenger.Tests;

public sealed class MessageBusTests : IDisposable
{
    private readonly CallLog _log = new();
    private readonly FakeTransport _transport = new();
    private ServiceProvider? _provider;
    private IServiceScope? _scope;

    private IServiceProvider Build(Action<MessengerBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddFakeLogging();
        services.AddSingleton(_log);
        services.AddSingleton(_transport);
        services.AddSingleton<ThrowingTransport>();
        services.AddMessenger(m =>
        {
            m.AddTransport<FakeTransport>(Queues.Async);
            configure(m);
        });

        _provider = services.BuildServiceProvider();
        _scope = _provider.CreateScope();
        return _scope.ServiceProvider;
    }

    private IMessageBus Bus(Action<MessengerBuilder> configure) => Build(configure).GetRequiredService<IMessageBus>();

    [Fact]
    public async Task Dispatch_Unrouted_RunsEveryHandlerInRegistrationOrder()
    {
        var bus = Bus(m => m.AddHandler<FirstPingHandler>().AddHandler<LastPingHandler>());

        var result = await bus.DispatchAsync(new Ping("hi"), TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess);
        Assert.Equal(["First:hi", "Last"], _log.Entries);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task Dispatch_Unrouted_WhenAHandlerFails_RunsTheOthersAndReturnsTheFailure()
    {
        var bus = Bus(m => m.AddHandler<FirstPingHandler>().AddHandler<FailingPingHandler>().AddHandler<LastPingHandler>());

        var result = await bus.DispatchAsync(new Ping("hi"), TestContext.Current.CancellationToken);

        Assert.Equal(["First:hi", "Failing", "Last"], _log.Entries);
        Assert.Equal("Ping.Conflict", result.Error.Code);
    }

    [Fact]
    public async Task Dispatch_Unrouted_AggregatesValidationErrors()
    {
        var bus = Bus(m => m.AddHandler<FirstValidationHandler>().AddHandler<SecondValidationHandler>());

        var result = await bus.DispatchAsync(new ValidationFailure(), TestContext.Current.CancellationToken);

        Assert.Equal(["First.Invalid", "Second.Invalid"], result.Errors.Select(e => e.Code));
    }

    [Fact]
    public async Task Dispatch_Unrouted_WithoutAHandler_Fails()
    {
        var bus = Bus(_ => { });

        var result = await bus.DispatchAsync(new Unhandled(), TestContext.Current.CancellationToken);

        Assert.Equal(MessengerErrorCodes.NoHandler, result.Error.Code);
        Assert.Equal("'Unhandled' has no handler. Register one, or route the message to a queue.", result.Error.Message);
    }

    [Fact]
    public async Task Dispatch_Unrouted_WhenAHandlerThrows_ReturnsAFailureAndLogsTheException()
    {
        var services = Build(m => m.AddHandler<ThrowingHandler>());
        var bus = services.GetRequiredService<IMessageBus>();

        var result = await bus.DispatchAsync(new Throwing(), TestContext.Current.CancellationToken);

        Assert.Equal(MessengerErrorCodes.UnhandledException, result.Error.Code);
        Assert.Contains("System.InvalidOperationException", result.Error.Message);
        Assert.Contains("Boom.", result.Error.Message);
        var record = services.GetRequiredService<FakeLogCollector>().LatestRecord;
        Assert.Equal(LogLevel.Error, record.Level);
        Assert.IsType<InvalidOperationException>(record.Exception);
    }

    [Fact]
    public async Task Dispatch_WhenCanceled_Throws()
    {
        var bus = Bus(m => m.AddHandler<CancelingHandler>());
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => bus.DispatchAsync(new Throwing(), cts.Token));
    }

    [Fact]
    public async Task Dispatch_Routed_SendsToTheQueueWithoutRunningHandlers()
    {
        var bus = Bus(m => m.AddHandler<RoutedHandler>().Route<Routed>().To(Queues.Async));

        var result = await bus.DispatchAsync(new Routed(), [new MarkerStamp("caller")], TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess);
        Assert.Empty(_log.Entries);
        var (queue, envelope) = Assert.Single(_transport.Sent);
        Assert.Equal(Queues.Async, queue);
        Assert.IsType<Routed>(envelope.Message);
        Assert.Equal(new MarkerStamp("caller"), envelope.Last<MarkerStamp>());
    }

    [Fact]
    public async Task Dispatch_Routed_WhenTheTransportThrows_ReturnsAFailureWithoutTheCause()
    {
        var services = new ServiceCollection();
        services.AddFakeLogging();
        services.AddSingleton<ThrowingTransport>();
        services.AddMessenger(m => m.AddTransport<ThrowingTransport>(Queues.Async).Route<Routed>().To(Queues.Async));
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var result = await scope.ServiceProvider.GetRequiredService<IMessageBus>()
            .DispatchAsync(new Routed(), TestContext.Current.CancellationToken);

        Assert.Equal(MessengerErrorCodes.SendFailed, result.Error.Code);
        Assert.Equal("Sending 'Routed' to queue 'async' failed; see the logs for the cause.", result.Error.Message);
        Assert.IsType<InvalidOperationException>(provider.GetRequiredService<FakeLogCollector>().LatestRecord.Exception);
    }

    [Fact]
    public async Task Dispatch_WithAnAmbiguousRoute_Fails()
    {
        var services = new ServiceCollection();
        services.AddFakeLogging();
        services.AddSingleton<FakeTransport>();
        services.AddMessenger(m =>
        {
            m.AddTransport<FakeTransport>(Queues.Async, Queues.Other);
            m.Route<IDomainEvent>().To(Queues.Async);
            m.Route<IAuditable>().To(Queues.Other);
        });
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var result = await scope.ServiceProvider.GetRequiredService<IMessageBus>()
            .DispatchAsync(new AuditedEvent(), TestContext.Current.CancellationToken);

        Assert.Equal(MessengerErrorCodes.AmbiguousRoute, result.Error.Code);
    }

    [Fact]
    public async Task Dispatch_AnEnvelope_Throws()
    {
        var bus = Bus(_ => { });

        await Assert.ThrowsAsync<ArgumentException>(
            () => bus.DispatchAsync(new Envelope(new Ping("hi")), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DispatchMiddleware_RunsInRegistrationOrderAroundTheHandlers()
    {
        var bus = Bus(m => m
            .AddHandler<FirstPingHandler>()
            .UseDispatchMiddleware<OuterMiddleware>()
            .UseDispatchMiddleware<InnerMiddleware>());

        await bus.DispatchAsync(new Ping("hi"), TestContext.Current.CancellationToken);

        Assert.Equal(["Outer:Before", "Inner:Before", "First:hi", "Inner:After", "Outer:After"], _log.Entries);
    }

    [Fact]
    public async Task DispatchMiddleware_RunsForRoutedMessagesAndCanAddStamps()
    {
        var bus = Bus(m => m
            .Route<Routed>().To(Queues.Async)
            .UseDispatchMiddleware<OuterMiddleware>()
            .UseDispatchMiddleware<StampingMiddleware>());

        await bus.DispatchAsync(new Routed(), TestContext.Current.CancellationToken);

        Assert.Equal(["Outer:Before", "Outer:After"], _log.Entries);
        Assert.Equal(new MarkerStamp("from-middleware"), Assert.Single(_transport.Sent).Envelope.Last<MarkerStamp>());
    }

    [Fact]
    public async Task DispatchMiddleware_CanStopTheMessage()
    {
        var bus = Bus(m => m.AddHandler<FirstPingHandler>().UseDispatchMiddleware<StoppingMiddleware>());

        var result = await bus.DispatchAsync(new Ping("hi"), TestContext.Current.CancellationToken);

        Assert.Equal("Stopped", result.Error.Code);
        Assert.Equal(["Stopping"], _log.Entries);
    }

    [Fact]
    public async Task HandleMiddleware_WrapsTheHandlersOfUnroutedMessagesOnly()
    {
        var bus = Bus(m => m
            .AddHandler<FirstPingHandler>()
            .Route<Routed>().To(Queues.Async)
            .UseHandleMiddleware<OuterMiddleware>());

        await bus.DispatchAsync(new Ping("hi"), TestContext.Current.CancellationToken);
        await bus.DispatchAsync(new Routed(), TestContext.Current.CancellationToken);

        Assert.Equal(["Outer:Before", "First:hi", "Outer:After"], _log.Entries);
    }

    [Fact]
    public async Task Context_HoldsTheMessageBeingHandledAndRestoresItAfterANestedDispatch()
    {
        var services = Build(m => m.AddHandler<NestedHandler>().AddHandler<ContextPingHandler>());
        var context = services.GetRequiredService<IMessageContext>();

        await services.GetRequiredService<IMessageBus>().DispatchAsync(new Nested(), TestContext.Current.CancellationToken);

        Assert.Equal(["Nested:Nested", "Context:Ping", "Nested:Nested"], _log.Entries);
        Assert.Null(context.Current);
    }

    [Fact]
    public async Task Handling_SkipsHandlersThatAlreadyFinishedAndReportsTheOnesThatFinishedNow()
    {
        var services = Build(m => m.AddHandler<FirstPingHandler>().AddHandler<FailingPingHandler>().AddHandler<LastPingHandler>());
        var handling = services.GetRequiredService<MessageHandling>();
        var envelope = new Envelope(new Ping("retry"), new HandledStamp(typeof(FirstPingHandler).FullName!));

        var outcome = await handling.HandleAsync(envelope, TestContext.Current.CancellationToken);

        Assert.Equal(["Failing", "Last"], _log.Entries);
        Assert.Equal([typeof(LastPingHandler).FullName!], outcome.HandledBy);
        Assert.True(outcome.Result.IsFailure);
    }

    [Fact]
    public async Task Handling_WhenEveryHandlerAlreadyFinished_Succeeds()
    {
        var services = Build(m => m.AddHandler<FirstPingHandler>());
        var handling = services.GetRequiredService<MessageHandling>();
        var envelope = new Envelope(new Ping("retry"), new HandledStamp(typeof(FirstPingHandler).FullName!));

        var outcome = await handling.HandleAsync(envelope, TestContext.Current.CancellationToken);

        Assert.True(outcome.Result.IsSuccess);
        Assert.Empty(_log.Entries);
        Assert.Empty(outcome.HandledBy);
    }

    public void Dispose()
    {
        _scope?.Dispose();
        _provider?.Dispose();
    }
}