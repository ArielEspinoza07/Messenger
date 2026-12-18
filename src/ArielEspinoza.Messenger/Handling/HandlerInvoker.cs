using System.Collections.Concurrent;

using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Results;

using Microsoft.Extensions.DependencyInjection;

namespace ArielEspinoza.Messenger.Handling;

// One handler of a message, ready to run without knowing the message type at compile time.
internal sealed record HandlerCall(string Name, Func<CancellationToken, Task<Result>> HandleAsync);

// Bridges the runtime type of a message to IMessageHandler<TMessage>; one instance per message type.
internal abstract class HandlerInvoker
{
    private static readonly ConcurrentDictionary<Type, HandlerInvoker> Invokers = new();

    public static HandlerInvoker For(Type messageType) =>
        Invokers.GetOrAdd(messageType, static type =>
            (HandlerInvoker)Activator.CreateInstance(typeof(HandlerInvoker<>).MakeGenericType(type))!);

    public abstract IReadOnlyList<HandlerCall> GetHandlers(IServiceProvider services, object message);
}

internal sealed class HandlerInvoker<TMessage> : HandlerInvoker
    where TMessage : class
{
    public override IReadOnlyList<HandlerCall> GetHandlers(IServiceProvider services, object message)
    {
        var typedMessage = (TMessage)message;

        return services.GetServices<IMessageHandler<TMessage>>()
            .Select(handler => new HandlerCall(
                handler.GetType().FullName ?? handler.GetType().Name,
                ct => handler.HandleAsync(typedMessage, ct)))
            .ToList();
    }
}