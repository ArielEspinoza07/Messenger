using System.Collections.Immutable;

namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>
/// Wraps a message with its stamps while it moves through Messenger. Immutable: adding or removing stamps returns a
/// new envelope.
/// </summary>
/// <remarks>
/// Middleware, transports and serializers work with envelopes; message handlers receive the message alone.
/// </remarks>
public sealed class Envelope
{
    private readonly ImmutableArray<IStamp> _stamps;

    /// <summary>Creates an envelope.</summary>
    /// <param name="message">The message; any object except another envelope.</param>
    /// <param name="stamps">The initial stamps, in order.</param>
    /// <exception cref="ArgumentNullException"><paramref name="message"/> or a stamp is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="message"/> is an <see cref="Envelope"/>.</exception>
    public Envelope(object message, params IEnumerable<IStamp> stamps)
        : this(message, ToStamps(stamps))
    {
    }

    private Envelope(object message, ImmutableArray<IStamp> stamps)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message is Envelope)
            throw new ArgumentException("An envelope cannot wrap another envelope.", nameof(message));

        Message = message;
        _stamps = stamps;
    }

    /// <summary>The message.</summary>
    public object Message { get; }

    /// <summary>The stamps, in the order they were added.</summary>
    public IReadOnlyList<IStamp> Stamps => _stamps;

    /// <summary>Returns a new envelope with <paramref name="stamps"/> added after the existing ones.</summary>
    /// <param name="stamps">The stamps to add.</param>
    /// <returns>A new envelope.</returns>
    /// <exception cref="ArgumentNullException">A stamp is <see langword="null"/>.</exception>
    public Envelope With(params IEnumerable<IStamp> stamps) => new(Message, _stamps.AddRange(ToStamps(stamps)));

    /// <summary>Returns a new envelope without the stamps of type <typeparamref name="TStamp"/>.</summary>
    /// <typeparam name="TStamp">The stamp type to remove, including derived types.</typeparam>
    /// <returns>A new envelope.</returns>
    public Envelope Without<TStamp>()
        where TStamp : IStamp
        => new(Message, _stamps.RemoveAll(s => s is TStamp));

    /// <summary>The last stamp of type <typeparamref name="TStamp"/>, or <see langword="null"/> if there is none.</summary>
    /// <typeparam name="TStamp">The stamp type, including derived types.</typeparam>
    /// <returns>The last matching stamp, or <see langword="null"/>.</returns>
    public TStamp? Last<TStamp>()
        where TStamp : class, IStamp
        => _stamps.OfType<TStamp>().LastOrDefault();

    /// <summary>All the stamps of type <typeparamref name="TStamp"/>, in the order they were added.</summary>
    /// <typeparam name="TStamp">The stamp type, including derived types.</typeparam>
    /// <returns>The matching stamps.</returns>
    public IEnumerable<TStamp> All<TStamp>()
        where TStamp : IStamp
        => _stamps.OfType<TStamp>();

    private static ImmutableArray<IStamp> ToStamps(IEnumerable<IStamp> stamps)
    {
        ArgumentNullException.ThrowIfNull(stamps);

        var result = stamps.ToImmutableArray();
        foreach (var stamp in result)
            ArgumentNullException.ThrowIfNull(stamp, nameof(stamps));

        return result;
    }
}