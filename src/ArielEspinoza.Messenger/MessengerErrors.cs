namespace ArielEspinoza.Messenger;

// Error codes Messenger returns in failed results.
internal static class MessengerErrors
{
    public const string NoHandler = "Messenger.NoHandler";
    public const string UnhandledException = "Messenger.UnhandledException";
    public const string SendFailed = "Messenger.SendFailed";
}