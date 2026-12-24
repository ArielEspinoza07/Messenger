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

    /// <summary>A failed message could not be read or changed because the failure queue failed.</summary>
    public const string FailureQueueUnavailable = "Messenger.FailureQueueUnavailable";

    /// <summary>The page asked for is invalid: a negative skip, or a take outside 1 to 500.</summary>
    public const string InvalidPage = "Messenger.InvalidPage";

    /// <summary>The failure queue does not hold the message.</summary>
    public const string FailedMessageNotFound = "Messenger.FailedMessageNotFound";

    /// <summary>The failed message cannot be retried: it cannot be deserialized, or its queue is not registered.</summary>
    public const string FailedMessageNotRetryable = "Messenger.FailedMessageNotRetryable";

    /// <summary>Someone else is retrying or discarding the failed message.</summary>
    public const string FailedMessageInUse = "Messenger.FailedMessageInUse";

    /// <summary>A transport moved the message to the failure queue because it cannot be deserialized.</summary>
    public const string NotDeserializable = "Messenger.NotDeserializable";

    /// <summary>The message is in the failure queue without error details, so the cause is unknown.</summary>
    public const string UnknownFailure = "Messenger.UnknownFailure";

    /// <summary>
    /// Another message with the same lock key is being handled, for a message declared with <c>WithoutOverlapping</c>.
    /// The worker delays or discards such a message instead of failing it.
    /// </summary>
    public const string Overlapping = "Messenger.Overlapping";
}