using ArielEspinoza.Messenger.Abstractions;

namespace ArielEspinoza.Messenger;

/// <summary>Settings of a message type declared with <c>WithoutOverlapping</c>.</summary>
public sealed class OverlapOptions
{
    /// <summary>
    /// How long the lock holds when it is not released, for a worker that stops without releasing it. Longer than the
    /// longest handling of the message: a handling that outlasts it may overlap with the next one. 1 hour by default.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Set to zero or less.</exception>
    public TimeSpan LockFor
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);
            field = value;
        }
    } = TimeSpan.FromHours(1);

    /// <summary>What the worker does with the message while another one with the same key is handled. <see cref="WhenLocked.Delay"/> by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Set to a value that is not defined.</exception>
    public WhenLocked WhenLocked
    {
        get;
        set
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, $"'{value}' is not a {nameof(Abstractions.WhenLocked)} value.");

            field = value;
        }
    } = WhenLocked.Delay;

    /// <summary>How long a delayed message waits before it is delivered again. 10 seconds by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Set to zero or less.</exception>
    public TimeSpan DelayWhenLocked
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);
            field = value;
        }
    } = TimeSpan.FromSeconds(10);
}