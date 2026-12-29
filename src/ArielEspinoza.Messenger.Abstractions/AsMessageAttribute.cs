namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>
/// Declares, on the message itself, its alias and its route, as <c>Message&lt;T&gt;(alias)</c> and
/// <c>Route&lt;T&gt;().To(queue)</c> do. Read by <c>AddMessagesFromAssemblies</c>; what is configured in code for the
/// same type wins.
/// </summary>
/// <example>
/// <code>
/// [AsMessage("orders.placed", Queue = QueueName.AsyncValue)]
/// public sealed record OrderPlaced(Guid OrderId);
///
/// [AsMessage(Queue = "async")] // every domain event, through the interface
/// public interface IDomainEvent;
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Interface, Inherited = false)]
public sealed class AsMessageAttribute : Attribute
{
    /// <summary>Declares the route of a message type, base class or interface, without an alias.</summary>
    public AsMessageAttribute()
    {
    }

    /// <summary>Declares the alias of a concrete message type.</summary>
    /// <param name="alias">
    /// The name that identifies the type in serialized messages, instead of its full type name, so renaming or moving
    /// the class does not orphan the messages already queued.
    /// </param>
    public AsMessageAttribute(string alias) => Alias = alias;

    /// <summary>The alias of the type, or <see langword="null"/> to keep its full type name.</summary>
    public string? Alias { get; }

    /// <summary>
    /// The queue the messages are sent to, handled later by a worker, or <see langword="null"/> to leave them unrouted.
    /// A queue name, such as <see cref="QueueName.AsyncValue"/>; it must be registered on a transport.
    /// </summary>
    public string? Queue { get; init; }
}