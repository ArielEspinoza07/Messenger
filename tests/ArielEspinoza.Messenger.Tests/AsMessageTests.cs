using System.Reflection;
using System.Reflection.Emit;

using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Messenger.Routing;

using Microsoft.Extensions.DependencyInjection;

namespace ArielEspinoza.Messenger.Tests;

[AsMessage("tests.declared", Queue = QueueName.AsyncValue)]
public sealed record DeclaredMessage;

[AsMessage(Queue = "async")]
public interface IDeclaredEvent;

public sealed record DeclaredEvent : IDeclaredEvent;

public sealed class AsMessageTests
{
    private static readonly Assembly Messages = typeof(DeclaredMessage).Assembly;

    private static MessengerConfiguration Configuration(Action<MessengerBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddMessenger(m => configure(m.AddInMemoryTransport(QueueName.Async, QueueName.Failed, new QueueName("other"))));
        return services.BuildServiceProvider().GetRequiredService<MessengerConfiguration>();
    }

    // An assembly of its own, so a type declared wrongly does not break the other tests that scan this one.
    private static AssemblyBuilder AssemblyWith(string typeName, bool isInterface, string? alias, string? queue)
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName($"Messages{Guid.NewGuid():N}"), AssemblyBuilderAccess.Run);
        var type = assembly.DefineDynamicModule("Messages").DefineType(
            typeName,
            isInterface ? TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract : TypeAttributes.Public | TypeAttributes.Sealed);

        var attribute = typeof(AsMessageAttribute);
        var constructor = alias is null ? attribute.GetConstructor(Type.EmptyTypes)! : attribute.GetConstructor([typeof(string)])!;
        PropertyInfo[] properties = queue is null ? [] : [attribute.GetProperty(nameof(AsMessageAttribute.Queue))!];
        object?[] values = queue is null ? [] : [queue];
        type.SetCustomAttribute(new CustomAttributeBuilder(constructor, alias is null ? [] : [alias], properties, values));

        type.CreateType();
        return assembly;
    }

    [Fact]
    public void AMessage_DeclaresItsAliasAndItsQueue()
    {
        var configuration = Configuration(m => m.AddMessagesFromAssemblies(Messages));

        Assert.Equal("tests.declared", configuration.Aliases[typeof(DeclaredMessage)]);
        Assert.Equal(new MessageRoute(QueueName.Async), configuration.Routes[typeof(DeclaredMessage)]);
    }

    [Fact]
    public void AnInterface_DeclaresTheRouteOfItsMessages()
    {
        var configuration = Configuration(m => m.AddMessagesFromAssemblies(Messages));

        Assert.Equal(new MessageRoute(QueueName.Async), configuration.Routes[typeof(IDeclaredEvent)]);
        Assert.False(configuration.Aliases.ContainsKey(typeof(IDeclaredEvent)));
        Assert.False(configuration.Routes.ContainsKey(typeof(DeclaredEvent)));
    }

    [Fact]
    public void WithoutScanning_TheAttributesAreIgnored()
    {
        var configuration = Configuration(_ => { });

        Assert.False(configuration.Aliases.ContainsKey(typeof(DeclaredMessage)));
        Assert.False(configuration.Routes.ContainsKey(typeof(DeclaredMessage)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhatIsConfiguredInCode_WinsOverTheAttribute_InAnyOrder(bool codeFirst)
    {
        var other = new QueueName("other");
        void Code(MessengerBuilder m) => m.Message<DeclaredMessage>("tests.renamed").Route<DeclaredMessage>().To(other);

        var configuration = Configuration(m =>
        {
            if (codeFirst)
                Code(m);
            m.AddMessagesFromAssemblies(Messages);
            if (!codeFirst)
                Code(m);
        });

        Assert.Equal("tests.renamed", configuration.Aliases[typeof(DeclaredMessage)]);
        Assert.Equal(new MessageRoute(other), configuration.Routes[typeof(DeclaredMessage)]);
    }

    [Fact]
    public void ARouteInCode_MaySendTheMessageToItsHandlersInstead()
    {
        var configuration = Configuration(m => m.AddMessagesFromAssemblies(Messages).Route<DeclaredMessage>().Sync());

        Assert.True(configuration.Routes[typeof(DeclaredMessage)].IsSync);
    }

    [Fact]
    public void ScanningAnAssemblyTwice_DeclaresTheSameOnce()
    {
        var configuration = Configuration(m => m.AddMessagesFromAssemblies(Messages, Messages).AddMessagesFromAssemblies(Messages));

        Assert.Equal("tests.declared", configuration.Aliases[typeof(DeclaredMessage)]);
    }

    [Fact]
    public void AnAliasInCode_UsedByADeclaredMessage_Throws()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Configuration(m => m
            .AddMessagesFromAssemblies(Messages)
            .Message<DeclaredEvent>("tests.declared")));

        Assert.Equal("Alias 'tests.declared' is used by 'DeclaredEvent' and 'DeclaredMessage'.", exception.Message);
    }

    [Fact]
    public void ADeclaredQueue_NotRegisteredOnATransport_Throws()
    {
        var assembly = AssemblyWith("Unrouted", isInterface: false, alias: null, queue: "nowhere");

        var exception = Assert.Throws<InvalidOperationException>(() => Configuration(m => m.AddMessagesFromAssemblies(assembly)));

        Assert.StartsWith("The route of 'Unrouted' targets queue 'nowhere', which is not registered", exception.Message);
    }

    [Theory]
    [InlineData(false, null, null, "[AsMessage] on 'Wrong' declares nothing: give it an alias, a queue or both.")]
    [InlineData(false, " ", null, "[AsMessage] on 'Wrong' has an empty alias.")]
    [InlineData(true, "wrong", null, "[AsMessage] on 'Wrong' gives an alias to an interface or abstract class; an alias names a concrete message type.")]
    [InlineData(false, null, "no spaces", "[AsMessage] on 'Wrong' has an invalid queue. Queue name 'no spaces' is invalid")]
    public void AWrongDeclaration_Throws(bool isInterface, string? alias, string? queue, string message)
    {
        var assembly = AssemblyWith("Wrong", isInterface, alias, queue);

        var exception = Assert.Throws<InvalidOperationException>(() => Configuration(m => m.AddMessagesFromAssemblies(assembly)));

        Assert.StartsWith(message, exception.Message);
    }

    [Fact]
    public void ScanningNoAssembly_Throws()
    {
        Assert.Throws<ArgumentException>(() => Configuration(m => m.AddMessagesFromAssemblies()));
    }
}