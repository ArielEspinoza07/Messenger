using ArielEspinoza.Messenger.Abstractions;

namespace ArielEspinoza.Messenger.Routing;

// Where a message goes: a queue, or its handlers in the current dispatch when Queue is null.
internal sealed record MessageRoute(QueueName? Queue)
{
    public static readonly MessageRoute Sync = new((QueueName?)null);

    public bool IsSync => Queue is null;
}