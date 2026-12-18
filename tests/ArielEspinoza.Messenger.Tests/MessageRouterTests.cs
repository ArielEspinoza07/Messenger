using ArielEspinoza.Messenger.Routing;
using ArielEspinoza.Messenger.Tests.Support;

using Microsoft.Extensions.DependencyInjection;

namespace ArielEspinoza.Messenger.Tests;

public sealed class MessageRouterTests
{
    private static MessageRouter Router(Action<MessengerBuilder> routes)
    {
        var services = new ServiceCollection();
        services.AddSingleton<FakeTransport>();
        services.AddMessenger(m =>
        {
            m.AddTransport<FakeTransport>(Queues.Async, Queues.Failed, Queues.Other);
            routes(m);
        });

        return services.BuildServiceProvider().GetRequiredService<MessageRouter>();
    }

    [Fact]
    public void Resolve_WithoutARoute_IsSync()
    {
        var route = Router(_ => { }).Resolve(typeof(PlainMessage));

        Assert.True(route.Value.IsSync);
    }

    [Fact]
    public void Resolve_ByExactType()
    {
        var route = Router(m => m.Route<OrderPlaced>().To(Queues.Async)).Resolve(typeof(OrderPlaced));

        Assert.Equal(Queues.Async, route.Value.Queue);
    }

    [Fact]
    public void Resolve_ByInterface()
    {
        var route = Router(m => m.Route<IDomainEvent>().To(Queues.Async)).Resolve(typeof(OrderPlaced));

        Assert.Equal(Queues.Async, route.Value.Queue);
    }

    [Fact]
    public void Resolve_TheExactTypeWinsOverItsInterface()
    {
        var router = Router(m =>
        {
            m.Route<IDomainEvent>().To(Queues.Async);
            m.Route<OrderPaid>().Sync();
        });

        Assert.True(router.Resolve(typeof(OrderPaid)).Value.IsSync);
        Assert.Equal(Queues.Async, router.Resolve(typeof(OrderPlaced)).Value.Queue);
    }

    [Fact]
    public void Resolve_ABaseClassWinsOverAnInterface()
    {
        var route = Router(m =>
        {
            m.Route<IDomainEvent>().To(Queues.Async);
            m.Route<BaseCommand>().To(Queues.Other);
        }).Resolve(typeof(DerivedCommand));

        Assert.Equal(Queues.Other, route.Value.Queue);
    }

    [Fact]
    public void Resolve_ADerivedInterfaceWinsOverTheInterfaceItExtends()
    {
        var route = Router(m =>
        {
            m.Route<IEvent>().To(Queues.Other);
            m.Route<IDomainEvent>().To(Queues.Async);
        }).Resolve(typeof(OrderPlaced));

        Assert.Equal(Queues.Async, route.Value.Queue);
    }

    [Fact]
    public void Resolve_TwoInterfacesWithTheSameDestination_IsNotAmbiguous()
    {
        var route = Router(m =>
        {
            m.Route<IDomainEvent>().To(Queues.Async);
            m.Route<IAuditable>().To(Queues.Async);
        }).Resolve(typeof(AuditedEvent));

        Assert.Equal(Queues.Async, route.Value.Queue);
    }

    [Fact]
    public void Resolve_TwoInterfacesWithDifferentDestinations_Fails()
    {
        var route = Router(m =>
        {
            m.Route<IDomainEvent>().To(Queues.Async);
            m.Route<IAuditable>().To(Queues.Other);
        }).Resolve(typeof(AuditedEvent));

        Assert.True(route.IsFailure);
        Assert.Equal(MessengerErrorCodes.AmbiguousRoute, route.Error.Code);
        Assert.Equal(
            "'AuditedEvent' matches routes with different destinations through 'IDomainEvent', 'IAuditable'. "
            + "Route 'AuditedEvent' itself to choose one.",
            route.Error.Message);
    }
}