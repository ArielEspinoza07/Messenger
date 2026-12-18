using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Messenger.Tests.Support;

using Microsoft.Extensions.DependencyInjection;

namespace ArielEspinoza.Messenger.Tests;

public sealed class AddMessengerTests
{
    private static ServiceCollection WithFakeTransport()
    {
        var services = new ServiceCollection();
        services.AddSingleton<FakeTransport>();
        return services;
    }

    [Fact]
    public void AddMessenger_WithAValidConfiguration_RegistersItsServices()
    {
        var services = WithFakeTransport();

        services.AddMessenger(m =>
        {
            m.AddTransport<FakeTransport>(Queues.Async, Queues.Failed);
            m.Route<IDomainEvent>().To(Queues.Async);
            m.FailureQueue(Queues.Failed);
        });

        using var provider = services.BuildServiceProvider();
        Assert.NotNull(provider.GetService<MessengerConfiguration>());
    }

    [Fact]
    public void AddMessenger_CalledTwice_Throws()
    {
        var services = new ServiceCollection();
        services.AddMessenger(_ => { });

        Assert.Throws<InvalidOperationException>(() => services.AddMessenger(_ => { }));
    }

    [Fact]
    public void AddMessenger_WhenARouteTargetsAnUnregisteredQueue_ThrowsAndListsTheRegisteredOnes()
    {
        var services = WithFakeTransport();

        var exception = Assert.Throws<InvalidOperationException>(() => services.AddMessenger(m =>
        {
            m.AddTransport<FakeTransport>(Queues.Async, Queues.Failed);
            m.Route<OrderPlaced>().To(Queues.Other);
        }));

        Assert.Equal(
            "The route of 'OrderPlaced' targets queue 'other', which is not registered on any transport. "
            + "Registered: 'async', 'failed'.",
            exception.Message);
    }

    [Fact]
    public void AddMessenger_WhenTheFailureQueueIsNotRegistered_Throws()
    {
        var services = new ServiceCollection();

        var exception = Assert.Throws<InvalidOperationException>(() => services.AddMessenger(m => m.FailureQueue(Queues.Failed)));

        Assert.Equal(
            "The failure queue targets queue 'failed', which is not registered on any transport. No queue is registered.",
            exception.Message);
    }

    [Fact]
    public void AddMessenger_WhenATransportIsNotInTheServiceCollection_Throws()
    {
        var services = new ServiceCollection();

        var exception = Assert.Throws<InvalidOperationException>(
            () => services.AddMessenger(m => m.AddTransport<FakeTransport>(Queues.Async)));

        Assert.Contains("'FakeTransport' has queues but is not registered", exception.Message);
    }

    [Fact]
    public void AddTransport_WhenAQueueIsAlreadyOnATransport_Throws()
    {
        var services = WithFakeTransport();
        services.AddSingleton<OtherFakeTransport>();

        var exception = Assert.Throws<InvalidOperationException>(() => services.AddMessenger(m =>
        {
            m.AddTransport<FakeTransport>(Queues.Async);
            m.AddTransport<OtherFakeTransport>(Queues.Async);
        }));

        Assert.Equal("Queue 'async' is already registered on transport 'FakeTransport'.", exception.Message);
    }

    [Fact]
    public void AddTransport_WithoutQueues_Throws()
    {
        var services = WithFakeTransport();

        Assert.Throws<ArgumentException>(() => services.AddMessenger(m => m.AddTransport<FakeTransport>()));
    }

    [Fact]
    public void Route_TheSameTypeTwice_Throws()
    {
        var services = WithFakeTransport();

        var exception = Assert.Throws<InvalidOperationException>(() => services.AddMessenger(m =>
        {
            m.AddTransport<FakeTransport>(Queues.Async);
            m.Route<OrderPlaced>().To(Queues.Async);
            m.Route<OrderPlaced>().Sync();
        }));

        Assert.Equal("'OrderPlaced' already has a route.", exception.Message);
    }

    [Fact]
    public void Route_Object_Throws()
    {
        var services = new ServiceCollection();

        Assert.Throws<ArgumentException>(() => services.AddMessenger(m => m.Route<object>()));
    }

    [Fact]
    public void FailureQueue_SetTwice_Throws()
    {
        var services = WithFakeTransport();

        Assert.Throws<InvalidOperationException>(() => services.AddMessenger(m =>
        {
            m.AddTransport<FakeTransport>(Queues.Failed, Queues.Other);
            m.FailureQueue(Queues.Failed);
            m.FailureQueue(Queues.Other);
        }));
    }

    [Fact]
    public void Message_RegistersTheAlias()
    {
        var services = new ServiceCollection();

        services.AddMessenger(m => m.Message<OrderPlaced>("orders.placed"));

        using var provider = services.BuildServiceProvider();
        Assert.Equal("orders.placed", provider.GetRequiredService<MessengerConfiguration>().Aliases[typeof(OrderPlaced)]);
    }

    [Fact]
    public void Message_WhenTheTypeAlreadyHasAnAlias_Throws()
    {
        var services = new ServiceCollection();

        Assert.Throws<InvalidOperationException>(() => services.AddMessenger(m =>
        {
            m.Message<OrderPlaced>("orders.placed");
            m.Message<OrderPlaced>("orders.created");
        }));
    }

    [Fact]
    public void Message_WhenAnotherTypeUsesTheAlias_Throws()
    {
        var services = new ServiceCollection();

        var exception = Assert.Throws<InvalidOperationException>(() => services.AddMessenger(m =>
        {
            m.Message<OrderPlaced>("orders.placed");
            m.Message<OrderPaid>("orders.placed");
        }));

        Assert.Equal("Alias 'orders.placed' is already used by 'OrderPlaced'.", exception.Message);
    }

    [Fact]
    public void AddHandlersFromAssemblies_RegistersEachHandlerOnceUnderEveryInterface()
    {
        var services = new ServiceCollection();

        services.AddMessenger(m =>
        {
            m.AddHandlersFromAssemblies(typeof(AddMessengerTests).Assembly, typeof(AddMessengerTests).Assembly);
            m.AddHandler<OrderPlacedHandler>();
        });

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var orderPlacedHandlers = scope.ServiceProvider.GetServices<IMessageHandler<OrderPlaced>>().Select(h => h.GetType()).ToList();
        var orderPaidHandlers = scope.ServiceProvider.GetServices<IMessageHandler<OrderPaid>>().Select(h => h.GetType());

        Assert.Equal(2, orderPlacedHandlers.Count);
        Assert.Equal([typeof(OrderEventsHandler), typeof(OrderPlacedHandler)], orderPlacedHandlers.ToHashSet());
        Assert.Equal([typeof(OrderEventsHandler)], orderPaidHandlers);
        Assert.Empty(scope.ServiceProvider.GetServices<IMessageHandler<PlainMessage>>());
    }

    [Fact]
    public void AddHandler_WhenTheTypeIsNotAHandler_Throws()
    {
        var services = new ServiceCollection();

        Assert.Throws<ArgumentException>(() => services.AddMessenger(m => m.AddHandler<PlainMessage>()));
    }

    [Fact]
    public void AddHandler_WhenTheTypeIsAbstract_Throws()
    {
        var services = new ServiceCollection();

        Assert.Throws<ArgumentException>(() => services.AddMessenger(m => m.AddHandler<AbstractHandler>()));
    }

    [Fact]
    public void UseMiddleware_KeepsTheOrderOfEachPipeline()
    {
        var services = new ServiceCollection();

        services.AddMessenger(m =>
        {
            m.UseDispatchMiddleware<SampleMiddleware>();
            m.UseHandleMiddleware<SampleMiddleware>();
        });

        using var provider = services.BuildServiceProvider();
        var configuration = provider.GetRequiredService<MessengerConfiguration>();
        Assert.Equal([typeof(SampleMiddleware)], configuration.DispatchMiddleware);
        Assert.Equal([typeof(SampleMiddleware)], configuration.HandleMiddleware);
    }

    [Fact]
    public void UseMiddleware_TheSameTypeTwiceInOnePipeline_Throws()
    {
        var services = new ServiceCollection();

        Assert.Throws<InvalidOperationException>(() => services.AddMessenger(m =>
        {
            m.UseHandleMiddleware<SampleMiddleware>();
            m.UseHandleMiddleware<SampleMiddleware>();
        }));
    }
}