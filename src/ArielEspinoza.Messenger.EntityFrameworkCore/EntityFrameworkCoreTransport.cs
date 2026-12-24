using System.Globalization;
using System.Runtime.CompilerServices;

using ArielEspinoza.Messenger.Abstractions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ArielEspinoza.Messenger.EntityFrameworkCore;

// The options of the transport of one DbContext type.
internal sealed record TransportSettings<TContext>(EntityFrameworkCoreTransportOptions Options)
    where TContext : DbContext;

// Scoped. Sending adds the message to the application's DbContext, so it is saved with the application's changes
// (an outbox). Receiving and browsing query with a DbContext of their own, and reserve each message with a conditional
// update, which works the same on every provider.
internal sealed partial class EntityFrameworkCoreTransport<TContext>(
    TContext context,
    IServiceScopeFactory scopeFactory,
    MessengerMessageSerializer serializer,
    MessengerQueues queues,
    TransportSettings<TContext> settings,
    TimeProvider time,
    ILogger<EntityFrameworkCoreTransport<TContext>> logger) : ITransactionalMessageSender, IMessageReceiver, IQueueBrowser
    where TContext : DbContext
{
    private EntityFrameworkCoreTransportOptions Options => settings.Options;

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    public Task SendAsync(QueueName queue, Envelope envelope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(envelope);

        context.Set<MessengerMessage>().Add(serializer.ToRow(queue, envelope, Now));

        return Task.CompletedTask;
    }

    public Task CommitAsync(CancellationToken ct) => context.SaveChangesAsync(ct);

    public async IAsyncEnumerable<IReceivedMessage> ReceiveAsync(QueueName queue, [EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(queue);

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var received = await ReceiveBatchAsync(queue, ct);
            foreach (var message in received)
                yield return message;

            if (received.Count == 0)
                await Task.Delay(Options.PollingInterval, time, ct);
        }
    }

    public async Task<int> CountAsync(QueueName queue, FailedMessageFilter? filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(queue);

        await using var scope = scopeFactory.CreateAsyncScope();
        return await InQueue(Messages(scope), queue, filter).CountAsync(ct);
    }

    public async Task<IReadOnlyList<StoredMessage>> ListAsync(QueueName queue, int skip, int take, FailedMessageFilter? filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(queue);

        await using var scope = scopeFactory.CreateAsyncScope();
        var rows = await InQueue(Messages(scope), queue, filter)
            .OrderByDescending(m => m.Id)
            .Skip(skip)
            .Take(take)
            .ToListAsync(ct);

        return [.. rows.Select(serializer.ToStoredMessage)];
    }

    public async Task<StoredMessage?> FindAsync(QueueName queue, string id, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(queue);
        if (ParseId(id) is not { } rowId)
            return null;

        await using var scope = scopeFactory.CreateAsyncScope();
        var row = await InQueue(Messages(scope), queue, filter: null).FirstOrDefaultAsync(m => m.Id == rowId, ct);
        return row is null ? null : serializer.ToStoredMessage(row);
    }

    public async Task<bool> ClaimAsync(QueueName queue, string id, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(queue);
        if (ParseId(id) is not { } rowId)
            return false;

        await using var scope = scopeFactory.CreateAsyncScope();
        return await TryReserveAsync(Messages(scope), queue, rowId, Now, ct);
    }

    public async Task<IReadOnlyList<StoredMessage>> ClaimBatchAsync(QueueName queue, int take, FailedMessageFilter? filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(queue);

        await using var scope = scopeFactory.CreateAsyncScope();
        var messages = Messages(scope);
        var now = Now;

        var candidates = await InQueue(messages, queue, filter)
            .Where(m => m.LockedUntil == null || m.LockedUntil < now)
            .OrderBy(m => m.Id)
            .Take(take)
            .ToListAsync(ct);

        var claimed = new List<StoredMessage>();
        foreach (var candidate in candidates)
        {
            if (await TryReserveAsync(messages, queue, candidate.Id, now, ct))
                claimed.Add(serializer.ToStoredMessage(candidate));
        }

        return claimed;
    }

    public async Task<bool> DeleteAsync(QueueName queue, string id, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(queue);
        if (ParseId(id) is not { } rowId)
            return false;

        await using var scope = scopeFactory.CreateAsyncScope();
        return await Messages(scope).Where(m => m.Id == rowId && m.QueueName == queue.Value).ExecuteDeleteAsync(ct) > 0;
    }

    private static DbSet<MessengerMessage> Messages(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<TContext>().Set<MessengerMessage>();

    private static IQueryable<MessengerMessage> InQueue(DbSet<MessengerMessage> messages, QueueName queue, FailedMessageFilter? filter)
    {
        var query = messages.AsNoTracking().Where(m => m.QueueName == queue.Value);
        if (filter?.MessageType is { } messageType)
            query = query.Where(m => m.MessageType == messageType);
        if (filter?.ErrorCode is { } errorCode)
            query = query.Where(m => m.ErrorCode == errorCode);

        return query;
    }

    // Reserved only if nobody reserved it first.
    private async Task<bool> TryReserveAsync(DbSet<MessengerMessage> messages, QueueName queue, long id, DateTime now, CancellationToken ct)
    {
        var lockedUntil = now + Options.LockDuration;
        return await messages
            .Where(m => m.Id == id && m.QueueName == queue.Value && (m.LockedUntil == null || m.LockedUntil < now))
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.LockedUntil, lockedUntil), ct) > 0;
    }

    private async Task<List<IReceivedMessage>> ReceiveBatchAsync(QueueName queue, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var messages = Messages(scope);
        var now = Now;

        var candidates = await InQueue(messages, queue, filter: null)
            .Where(m => m.AvailableAt <= now && (m.LockedUntil == null || m.LockedUntil < now))
            .OrderBy(m => m.Id)
            .Take(Options.BatchSize)
            .ToListAsync(ct);

        var received = new List<IReceivedMessage>();
        foreach (var candidate in candidates)
        {
            if (!await TryReserveAsync(messages, queue, candidate.Id, now, ct))
                continue;

            if (serializer.ToEnvelope(candidate, out var exception) is { } envelope)
            {
                received.Add(new ReceivedMessage(envelope, candidate.Id, scopeFactory));
            }
            else
            {
                LogDeserializationFailed(exception, candidate.Id, queue.Value);
                await SetAsideAsync(messages, candidate.Id, queue, ct);
            }
        }

        return received;
    }

    // A message that cannot be deserialized never will: it moves to the failure queue as it is, or, without one,
    // stays in its queue reserved forever, so it is kept for inspection but never delivered again.
    private async Task SetAsideAsync(DbSet<MessengerMessage> messages, long id, QueueName queue, CancellationToken ct)
    {
        var row = messages.Where(m => m.Id == id);

        if (queues.FailureQueue is { } failureQueue && failureQueue != queue)
        {
            var now = Now;
            await row.ExecuteUpdateAsync(
                s => s
                    .SetProperty(m => m.QueueName, failureQueue.Value)
                    .SetProperty(m => m.ErrorCode, MessengerErrorCodes.NotDeserializable)
                    .SetProperty(m => m.CreatedAt, now)
                    .SetProperty(m => m.LockedUntil, (DateTime?)null),
                ct);
            return;
        }

        await row.ExecuteUpdateAsync(s => s.SetProperty(m => m.LockedUntil, DateTime.MaxValue), ct);
    }

    private static long? ParseId(string id) =>
        long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;

    [LoggerMessage(EventId = 30, Level = LogLevel.Error, Message = "Message {Id} in queue '{Queue}' could not be deserialized; it was set aside and will not be delivered again.")]
    private partial void LogDeserializationFailed(Exception? exception, long id, string queue);

    // Acknowledging or rejecting deletes the row, with a DbContext of its own.
    private sealed class ReceivedMessage(Envelope envelope, long id, IServiceScopeFactory scopeFactory) : IReceivedMessage
    {
        public Envelope Envelope { get; } = envelope;

        public Task AckAsync(CancellationToken ct) => DeleteAsync(ct);

        public Task RejectAsync(CancellationToken ct) => DeleteAsync(ct);

        private async Task DeleteAsync(CancellationToken ct)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            await Messages(scope).Where(m => m.Id == id).ExecuteDeleteAsync(ct);
        }
    }
}