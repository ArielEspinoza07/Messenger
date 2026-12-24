namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>
/// Keeps the last occurrence each schedule entry ran, so missed runs can be caught up and each occurrence is sent once,
/// even with several schedulers running.
/// </summary>
public interface IScheduleStateStore
{
    /// <summary>Gets the last occurrence an entry ran.</summary>
    /// <param name="name">The name of the schedule entry.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>The last occurrence, or <see langword="null"/> when the entry has never run.</returns>
    Task<DateTimeOffset?> GetLastRunAsync(string name, CancellationToken ct = default);

    /// <summary>
    /// Claims an occurrence, if the entry's last run is still <paramref name="previous"/>. The claim holds until it is
    /// completed, after the message is sent; disposing it without completing it reverts it.
    /// </summary>
    /// <param name="name">The name of the schedule entry.</param>
    /// <param name="previous">The last run the caller read, or <see langword="null"/> when the entry had never run.</param>
    /// <param name="occurrence">The occurrence to claim.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>The claim, or <see langword="null"/> when another scheduler claimed the entry first.</returns>
    Task<IScheduleClaim?> TryClaimAsync(string name, DateTimeOffset? previous, DateTimeOffset occurrence, CancellationToken ct = default);
}