using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Results;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ArielEspinoza.Messenger.FailedMessages;

// Reviews and reprocesses the failure queue on top of its transport's browsing capability, so the retry logic is
// written once for every transport.
internal sealed partial class FailedMessages(
    MessengerConfiguration configuration,
    IServiceProvider services,
    IServiceScopeFactory scopeFactory,
    ILogger<FailedMessages> logger) : IFailedMessageReader, IFailedMessageRetrier, IFailedMessageDiscarder
{
    internal const int MaxTake = 500;
    private const int BatchSize = 100;

    private readonly QueueName _failureQueue = configuration.FailureQueue
        ?? throw new InvalidOperationException("Failed messages need a failure queue; configure one with FailureQueue(...).");

    // Resolved here, so a transport that cannot browse fails when the service is resolved, with the reason.
    private IQueueBrowser Browser { get; } =
        services.GetRequiredService(configuration.Transports[configuration.FailureQueue!]) as IQueueBrowser
        ?? throw new InvalidOperationException(
            $"The transport of the failure queue '{configuration.FailureQueue}', '{configuration.Transports[configuration.FailureQueue!].Name}', cannot browse "
            + $"its messages: it does not implement {nameof(IQueueBrowser)}.");

    public Task<Result<int>> CountAsync(FailedMessageFilter? filter = null, CancellationToken ct = default) =>
        ReadAsync(() => Browser.CountAsync(_failureQueue, filter, ct));

    public async Task<Result<IReadOnlyList<FailedMessage>>> ListAsync(
        int skip,
        int take,
        FailedMessageFilter? filter = null,
        CancellationToken ct = default)
    {
        if (skip < 0 || take is < 1 or > MaxTake)
            return Error.Validation(
                MessengerErrorCodes.InvalidPage,
                $"Skip must be 0 or more, and take 1 to {MaxTake}; got skip {skip} and take {take}.");

        var stored = await ReadAsync(() => Browser.ListAsync(_failureQueue, skip, take, filter, ct));
        if (stored.IsFailure)
            return stored.Error;

        IReadOnlyList<FailedMessage> messages = [.. stored.Value.Select(ToFailedMessage)];
        return Result.Success(messages);
    }

    public async Task<Result<FailedMessage>> FindAsync(string id, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        var stored = await FindStoredAsync(id, ct);
        return stored.IsFailure ? stored.Error : ToFailedMessage(stored.Value);
    }

    public async Task<Result> RetryAsync(string id, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        var stored = await FindStoredAsync(id, ct);
        if (stored.IsFailure)
            return stored.Error;

        if (NotRetryable(stored.Value) is { } reason)
            return Error.Conflict(MessengerErrorCodes.FailedMessageNotRetryable, $"Failed message '{id}' cannot be retried: {reason}");

        var claimed = await ClaimAsync(id, ct);
        return claimed.IsFailure ? claimed : await SendBackAsync(stored.Value, ct);
    }

    public Task<Result<int>> RetryAllAsync(FailedMessageFilter? filter = null, CancellationToken ct = default) =>
        InBatchesAsync(filter, async message =>
        {
            if (NotRetryable(message) is { } reason)
            {
                LogRetrySkipped(message.Id, reason);
                return false;
            }

            return (await SendBackAsync(message, ct)).IsSuccess;
        }, ct);

    public async Task<Result> DiscardAsync(string id, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        var stored = await FindStoredAsync(id, ct);
        if (stored.IsFailure)
            return stored.Error;

        var claimed = await ClaimAsync(id, ct);
        if (claimed.IsFailure)
            return claimed;

        var deleted = await ReadAsync(() => Browser.DeleteAsync(_failureQueue, id, ct));
        if (deleted.IsFailure)
            return deleted.Error;

        LogDiscarded(id, stored.Value.MessageType);
        return Result.Success();
    }

    public Task<Result<int>> DiscardAllAsync(FailedMessageFilter? filter = null, CancellationToken ct = default) =>
        InBatchesAsync(filter, async message =>
        {
            var deleted = await Browser.DeleteAsync(_failureQueue, message.Id, ct);
            if (deleted)
                LogDiscarded(message.Id, message.MessageType);

            return deleted;
        }, ct);

    private string? NotRetryable(StoredMessage message) =>
        message.Envelope?.Last<ErrorDetailsStamp>()?.Queue is not { } queue
            ? message.Envelope is null
                ? "it cannot be deserialized. Fix its type, for example with an alias, or discard it."
                : "it has no error details, so the queue it failed in is unknown."
            : !configuration.Transports.ContainsKey(queue)
                ? $"queue '{queue}', where it failed, is no longer registered."
                : null;

    private static FailedMessage ToFailedMessage(StoredMessage stored)
    {
        var error = stored.Envelope?.Last<ErrorDetailsStamp>();
        var (code, description) = (error, stored.Envelope) switch
        {
            ({ } e, _) => (e.Code, e.Description),
            (null, null) => (MessengerErrorCodes.NotDeserializable, "The message cannot be deserialized."),
            _ => (MessengerErrorCodes.UnknownFailure, "The message has no error details."),
        };

        return new FailedMessage(
            stored.Id,
            stored.MessageType,
            stored.Envelope?.Message,
            code,
            description,
            error?.Queue,
            error?.FailedAt ?? stored.StoredAt,
            stored.Envelope?.Last<RedeliveryStamp>()?.RetryCount ?? 0);
    }

    private async Task<Result<StoredMessage>> FindStoredAsync(string id, CancellationToken ct)
    {
        var found = await ReadAsync(() => Browser.FindAsync(_failureQueue, id, ct));
        if (found.IsFailure)
            return found.Error;

        return found.Value is { } stored
            ? stored
            : Error.NotFound(MessengerErrorCodes.FailedMessageNotFound, $"The failure queue has no message '{id}'.");
    }

    private async Task<Result> ClaimAsync(string id, CancellationToken ct)
    {
        var claimed = await ReadAsync(() => Browser.ClaimAsync(_failureQueue, id, ct));
        if (claimed.IsFailure)
            return claimed.Error;

        return claimed.Value
            ? Result.Success()
            : Error.Conflict(MessengerErrorCodes.FailedMessageInUse, $"Failed message '{id}' is being retried or discarded by someone else.");
    }

    // Sends it to its queue with its retries starting over, then removes it from the failure queue. In a new scope:
    // a transactional sender commits its scope, which may hold changes of the caller.
    private async Task<Result> SendBackAsync(StoredMessage message, CancellationToken ct)
    {
        var envelope = message.Envelope!;
        var queue = envelope.Last<ErrorDetailsStamp>()!.Queue;

        try
        {
            await using (var scope = scopeFactory.CreateAsyncScope())
            {
                var sender = (IMessageSender)scope.ServiceProvider.GetRequiredService(configuration.Transports[queue]);
                await sender.SendAsync(queue, envelope.Without<ErrorDetailsStamp>().Without<RedeliveryStamp>(), ct);
                if (sender is ITransactionalMessageSender transactional)
                    await transactional.CommitAsync(ct);
            }

            await Browser.DeleteAsync(_failureQueue, message.Id, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogRetryFailed(ex, message.Id, queue.Value);
            return Error.Failure(
                MessengerErrorCodes.SendFailed,
                $"Retrying failed message '{message.Id}' in queue '{queue}' failed; see the logs for the cause.");
        }

        LogRetried(message.Id, message.MessageType, queue.Value);
        return Result.Success();
    }

    // Claims batches from the start of the queue until none is left: never with skip, which would miss messages while
    // others are removed. A message the action leaves keeps its reservation, so the loop does not see it again.
    private async Task<Result<int>> InBatchesAsync(FailedMessageFilter? filter, Func<StoredMessage, Task<bool>> action, CancellationToken ct)
    {
        var done = 0;
        try
        {
            while (true)
            {
                var batch = await Browser.ClaimBatchAsync(_failureQueue, BatchSize, filter, ct);
                if (batch.Count == 0)
                    return done;

                foreach (var message in batch)
                {
                    if (await action(message))
                        done++;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogBatchFailed(ex, _failureQueue.Value, done);
            return Unavailable();
        }
    }

    private async Task<Result<T>> ReadAsync<T>(Func<Task<T>> read)
    {
        try
        {
            return await read();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogUnavailable(ex, _failureQueue.Value);
            return Unavailable();
        }
    }

    private Error Unavailable() => Error.Failure(
        MessengerErrorCodes.FailureQueueUnavailable,
        $"The failure queue '{_failureQueue}' could not be read or changed; see the logs for the cause.");

    [LoggerMessage(EventId = 40, Level = LogLevel.Error, Message = "The failure queue '{Queue}' failed.")]
    private partial void LogUnavailable(Exception exception, string queue);

    [LoggerMessage(EventId = 41, Level = LogLevel.Information, Message = "Failed message {Id} ({MessageType}) was sent back to queue '{Queue}'.")]
    private partial void LogRetried(string id, string messageType, string queue);

    [LoggerMessage(EventId = 42, Level = LogLevel.Error, Message = "Retrying failed message {Id} in queue '{Queue}' failed; it stays in the failure queue.")]
    private partial void LogRetryFailed(Exception exception, string id, string queue);

    [LoggerMessage(EventId = 43, Level = LogLevel.Warning, Message = "Failed message {Id} was not retried: {Reason}")]
    private partial void LogRetrySkipped(string id, string reason);

    [LoggerMessage(EventId = 44, Level = LogLevel.Information, Message = "Failed message {Id} ({MessageType}) was discarded.")]
    private partial void LogDiscarded(string id, string messageType);

    [LoggerMessage(EventId = 45, Level = LogLevel.Error, Message = "Processing the failure queue '{Queue}' in batches stopped after {Done} messages.")]
    private partial void LogBatchFailed(Exception exception, string queue, int done);
}