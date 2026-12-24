namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>
/// What the worker does with a message declared with <c>WithoutOverlapping</c> when another message with the same key is
/// being handled. Dispatched synchronously, such a message fails with <c>Messenger.Overlapping</c> in both cases.
/// </summary>
public enum WhenLocked
{
    /// <summary>Sends it back to its queue, to be delivered after a delay. It does not count as a retry.</summary>
    Delay,

    /// <summary>Acknowledges it without handling it, for runs that another run in progress makes unnecessary.</summary>
    Discard,
}