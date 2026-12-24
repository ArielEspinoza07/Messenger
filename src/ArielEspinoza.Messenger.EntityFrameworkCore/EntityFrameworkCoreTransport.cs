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
// (an outbox). Receiving and browsing query the table with a DbContext of their own.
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
        return await Table(scope).InQueue(queue, filter).CountAsync(ct);
    }

    public async Task<IReadOnlyList<StoredMessage>> ListAsync(QueueName queue, int skip, int take, FailedMessageFilter? filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(queue);

        await using var scope = scopeFactory.CreateAsyncScope();
        var rows = await Table(scope).InQueue(queue, filter)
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
        var row = await Table(scope).InQueue(queue).FirstOrDefaultAsync(m => m.Id == rowId, ct);
        return row is null ? null : serializer.ToStoredMessage(row);
    }

    public async Task<bool> ClaimAsync(QueueName queue, string id, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(queue);
        if (ParseId(id) is not { } rowId)
            return false;

        await using var scope = scopeFactory.CreateAsyncScope();
        var now = Now;
        return await Table(scope).TryReserveAsync(queue, rowId, now, now + Options.LockDuration, ct);
    }

    public async Task<IReadOnlyList<StoredMessage>> ClaimBatchAsync(QueueName queue, int take, FailedMessageFilter? filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(queue);

        await using var scope = scopeFactory.CreateAsyncScope();
        var table = Table(scope);
        var now = Now;

        var claimed = new List<StoredMessage>();
        foreach (var candidate in await table.UnreservedAsync(queue, filter, now, take, ct))
        {
            if (await table.TryReserveAsync(queue, candidate.Id, now, now + Options.LockDuration, ct))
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
        return await Table(scope).DeleteAsync(queue, rowId, ct);
    }

    private static MessengerMessageTable Table(AsyncServiceScope scope) =>
        new(scope.ServiceProvider.GetRequiredService<TContext>().Set<MessengerMessage>());

    private async Task<List<IReceivedMessage>> ReceiveBatchAsync(QueueName queue, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var table = Table(scope);
        var now = Now;

        var received = new List<IReceivedMessage>();
        foreach (var candidate in await table.DeliverableAsync(queue, now, Options.BatchSize, ct))
        {
            if (!await table.TryReserveAsync(queue, candidate.Id, now, now + Options.LockDuration, ct))
                continue;

            if (serializer.ToEnvelope(candidate, out var exception) is { } envelope)
            {
                received.Add(new ReceivedMessage(envelope, queue, candidate.Id, scopeFactory));
            }
            else
            {
                // A message that cannot be deserialized never will.
                LogDeserializationFailed(exception, candidate.Id, queue.Value);
                await table.SetAsideAsync(queue, candidate.Id, queues.FailureQueue, Now, ct);
            }
        }

        return received;
    }

    private static long? ParseId(string id) =>
        long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;

    [LoggerMessage(EventId = 30, Level = LogLevel.Error, Message = "Message {Id} in queue '{Queue}' could not be deserialized; it was set aside and will not be delivered again.")]
    private partial void LogDeserializationFailed(Exception? exception, long id, string queue);

    // Acknowledging or rejecting deletes the row, with a DbContext of its own.
    private sealed class ReceivedMessage(Envelope envelope, QueueName queue, long id, IServiceScopeFactory scopeFactory) : IReceivedMessage
    {
        public Envelope Envelope { get; } = envelope;

        public Task AckAsync(CancellationToken ct) => DeleteAsync(ct);

        public Task RejectAsync(CancellationToken ct) => DeleteAsync(ct);

        private async Task DeleteAsync(CancellationToken ct)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            await Table(scope).DeleteAsync(queue, id, ct);
        }
    }
}