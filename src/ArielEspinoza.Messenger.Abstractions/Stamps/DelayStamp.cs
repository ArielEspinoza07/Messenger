namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>Delays the delivery of a routed message. Transports must not deliver it before the delay passes.</summary>
/// <remarks>Read by the transport when sending, so it does not travel with the message.</remarks>
public sealed record DelayStamp : IStamp
{
    /// <summary>Creates a delay stamp.</summary>
    /// <param name="delay">How long to wait before delivering the message; zero or more.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="delay"/> is negative.</exception>
    public DelayStamp(TimeSpan delay)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        Delay = delay;
    }

    /// <summary>How long to wait before delivering the message.</summary>
    public TimeSpan Delay { get; }
}