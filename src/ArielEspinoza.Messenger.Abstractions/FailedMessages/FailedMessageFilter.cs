namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>Selects failed messages. Unset properties select everything; set ones must all match.</summary>
public sealed record FailedMessageFilter
{
    /// <summary>The alias of the message, or its type name when it has none: "FullName, AssemblyName".</summary>
    public string? MessageType { get; init; }

    /// <summary>The code of the error that sent the message to the failure queue.</summary>
    public string? ErrorCode { get; init; }
}