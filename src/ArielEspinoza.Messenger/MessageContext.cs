using ArielEspinoza.Messenger.Abstractions;

namespace ArielEspinoza.Messenger;

// Scoped: the message being handled in the current scope, set by MessageHandling.
internal sealed class MessageContext : IMessageContext
{
    public Envelope? Current { get; set; }
}