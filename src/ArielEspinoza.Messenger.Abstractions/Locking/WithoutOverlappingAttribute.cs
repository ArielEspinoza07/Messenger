namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>
/// Declares, on the message itself, that two of its messages are not handled at the same time, as
/// <c>WithoutOverlapping&lt;T&gt;()</c> does. Read by <c>AddMessagesFromAssemblies</c>; a declaration in code for the
/// same type replaces it.
/// </summary>
/// <remarks>
/// Attributes take constants only: the key is the name of a property, and durations are written as a
/// <see cref="TimeSpan"/> (<c>"00:30:00"</c>, <c>"1.00:00:00"</c>). Declare it in code for a key computed from several
/// properties.
/// </remarks>
/// <example>
/// <code>
/// [WithoutOverlapping(Key = nameof(CustomerId), LockFor = "00:30:00")]
/// public sealed record SyncCustomer(string CustomerId);
///
/// [WithoutOverlapping(WhenLocked = WhenLocked.Discard)]
/// public sealed record GenerateDailyReport;
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class WithoutOverlappingAttribute : Attribute
{
    /// <summary>
    /// The public property whose value is the key: only messages with the same key exclude each other. Without it,
    /// every message of the type does.
    /// </summary>
    public string? Key { get; init; }

    /// <summary>How long the lock lasts at most, as a <see cref="TimeSpan"/>; 1 hour without it.</summary>
    public string? LockFor { get; init; }

    /// <summary>What the worker does with a message whose key is locked; <see cref="WhenLocked.Delay"/> by default.</summary>
    public WhenLocked WhenLocked { get; init; } = WhenLocked.Delay;

    /// <summary>
    /// How long a delayed message waits before it is delivered again, as a <see cref="TimeSpan"/>; 10 seconds without it.
    /// </summary>
    public string? DelayWhenLocked { get; init; }
}