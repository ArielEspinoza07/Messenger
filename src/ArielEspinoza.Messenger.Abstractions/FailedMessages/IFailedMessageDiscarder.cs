using ArielEspinoza.Results;

namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>Removes failed messages for good.</summary>
public interface IFailedMessageDiscarder
{
    /// <summary>Discards a failed message.</summary>
    /// <param name="id">The id of the message in the failure queue.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>
    /// Success once the message is removed; a not-found error; a conflict when someone else is retrying or discarding
    /// it; or the failure that prevented it.
    /// </returns>
    Task<Result> DiscardAsync(string id, CancellationToken ct = default);

    /// <summary>Discards every failed message selected by <paramref name="filter"/>, in batches.</summary>
    /// <param name="filter">Selects the messages to discard, or <see langword="null"/> for all.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>How many messages were discarded, or the failure that stopped the operation.</returns>
    Task<Result<int>> DiscardAllAsync(FailedMessageFilter? filter = null, CancellationToken ct = default);
}