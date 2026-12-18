namespace ArielEspinoza.Messenger;

/// <summary>
/// The codes of the errors Messenger itself returns, in failed results and in the <c>ErrorDetailsStamp</c> of messages
/// in the failure queue.
/// </summary>
public static class MessengerErrorCodes
{
    /// <summary>The message has no handler. Never retried.</summary>
    public const string NoHandler = "Messenger.NoHandler";

    /// <summary>A handler threw an exception. Retried by the worker.</summary>
    public const string UnhandledException = "Messenger.UnhandledException";

    /// <summary>The transport failed to send the message to its queue.</summary>
    public const string SendFailed = "Messenger.SendFailed";

    /// <summary>The message matches routes with different queues through its interfaces.</summary>
    public const string AmbiguousRoute = "Messenger.AmbiguousRoute";
}