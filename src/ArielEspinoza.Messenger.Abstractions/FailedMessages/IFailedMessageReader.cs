using ArielEspinoza.Results;

namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>Reads the failure queue, for dashboards, health checks and alerts.</summary>
public interface IFailedMessageReader
{
    /// <summary>Counts the failed messages.</summary>
    /// <param name="filter">Selects the messages to count, or <see langword="null"/> for all.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>The count, or the failure that prevented reading the failure queue.</returns>
    Task<Result<int>> CountAsync(FailedMessageFilter? filter = null, CancellationToken ct = default);

    /// <summary>Lists failed messages, the most recent failures first.</summary>
    /// <param name="skip">How many messages to skip, 0 or more.</param>
    /// <param name="take">How many messages to return, 1 to 500.</param>
    /// <param name="filter">Selects the messages to list, or <see langword="null"/> for all.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>The messages; a validation error for an invalid page; or the failure that prevented reading.</returns>
    Task<Result<IReadOnlyList<FailedMessage>>> ListAsync(
        int skip,
        int take,
        FailedMessageFilter? filter = null,
        CancellationToken ct = default);

    /// <summary>Finds a failed message.</summary>
    /// <param name="id">The id of the message in the failure queue.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>The message; a not-found error; or the failure that prevented reading.</returns>
    Task<Result<FailedMessage>> FindAsync(string id, CancellationToken ct = default);
}