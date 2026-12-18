namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>
/// Records that a handler finished the message successfully, so a retry runs only the handlers that failed.
/// </summary>
public sealed record HandledStamp : ISendableStamp
{
    /// <summary>Creates a handled stamp.</summary>
    /// <param name="handlerName">A stable name of the handler, such as its full type name.</param>
    /// <exception cref="ArgumentException"><paramref name="handlerName"/> is empty.</exception>
    public HandledStamp(string handlerName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(handlerName);
        HandlerName = handlerName;
    }

    /// <summary>A stable name of the handler.</summary>
    public string HandlerName { get; }
}