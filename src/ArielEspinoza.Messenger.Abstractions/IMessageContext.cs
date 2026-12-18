namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>The message being handled in the current scope.</summary>
/// <remarks>
/// Lets middleware and bridge packages relate new messages to the one being handled, for example to set a causation
/// id.
/// </remarks>
public interface IMessageContext
{
    /// <summary>The envelope of the message being handled, or <see langword="null"/> outside a handler.</summary>
    Envelope? Current { get; }
}