namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>Describes why a message failed, for messages sent to the failure queue.</summary>
public sealed record ErrorDetailsStamp : ISendableStamp
{
    /// <summary>Creates an error details stamp.</summary>
    /// <param name="code">The error code, or the full type name of the exception.</param>
    /// <param name="description">The error description, or the exception message.</param>
    /// <exception cref="ArgumentException"><paramref name="code"/> is empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="description"/> is <see langword="null"/>.</exception>
    public ErrorDetailsStamp(string code, string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentNullException.ThrowIfNull(description);

        Code = code;
        Description = description;
    }

    /// <summary>The error code, or the full type name of the exception.</summary>
    public string Code { get; }

    /// <summary>The error description, or the exception message.</summary>
    public string Description { get; }
}