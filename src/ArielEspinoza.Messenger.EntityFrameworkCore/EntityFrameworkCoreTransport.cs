using System.Runtime.CompilerServices;
using System.Text.Json;

using ArielEspinoza.Messenger.Abstractions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ArielEspinoza.Messenger.EntityFrameworkCore;

// The options of the transport of one DbContext type.
internal sealed record TransportSettings<TContext>(EntityFrameworkCoreTransportOptions Options)
    where TContext : DbContext;

// Scoped. Sending adds the message to the application's DbContext, so it is saved with the application's changes
// (an outbox). Receiving queries with a DbContext of its own and reserves each message with a conditional update, which
// works the same on every provider.
internal sealed partial class EntityFrameworkCoreTransport<TContext>(
    TContext context,
    IServiceScopeFactory scopeFactory,
    IMessageSerializer serializer,
    MessengerQueues queues,
    TransportSettings<TContext> settings,
    TimeProvider time,
    ILogger<EntityFrameworkCoreTransport<TContext>> logger) : ITransactionalMessageSender, IMessageReceiver
    where TContext : DbContext
{
    private EntityFrameworkCoreTransportOptions Options => settings.Options;

    public Task SendAsync(QueueName queue, Envelope envelope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(envelope);

        var serialized = serializer.Serialize(envelope);
        var now = time.GetUtcNow().UtcDateTime;

        context.Set<MessengerMessage>().Add(new MessengerMessage
        {
            QueueName = queue.Value,
            Body = serialized.Body.ToArray(),
            Headers = JsonSerializer.Serialize(serialized.Headers),
            CreatedAt = now,
            AvailableAt = now + (envelope.Last<DelayStamp>()?.Delay ?? TimeSpan.Zero),
        });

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

    private async Task<List<IReceivedMessage>> ReceiveBatchAsync(QueueName queue, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var messages = db.Set<MessengerMessage>();
        var now = time.GetUtcNow().UtcDateTime;

        var candidates = await messages
            .AsNoTracking()
            .Where(m => m.QueueName == queue.Value && m.AvailableAt <= now && (m.LockedUntil == null || m.LockedUntil < now))
            .OrderBy(m => m.Id)
            .Take(Options.BatchSize)
            .ToListAsync(ct);

        var received = new List<IReceivedMessage>();
        foreach (var candidate in candidates)
        {
            // Reserved only if no other worker reserved it first.
            var lockedUntil = now + Options.LockDuration;
            var reserved = await messages
                .Where(m => m.Id == candidate.Id && (m.LockedUntil == null || m.LockedUntil < now))
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.LockedUntil, lockedUntil), ct);

            if (reserved == 0)
                continue;

            if (TryDeserialize(candidate, queue) is { } envelope)
                received.Add(new ReceivedMessage(envelope, candidate.Id, scopeFactory));
            else
                await SetAsideAsync(messages, candidate.Id, queue, ct);
        }

        return received;
    }

    private Envelope? TryDeserialize(MessengerMessage message, QueueName queue)
    {
        try
        {
            var headers = JsonSerializer.Deserialize<Dictionary<string, string>>(message.Headers) ?? [];
            return serializer.Deserialize(new SerializedEnvelope(message.Body, headers));
        }
        catch (Exception ex)
        {
            LogDeserializationFailed(ex, message.Id, queue.Value);
            return null;
        }
    }

    // A message that cannot be deserialized never will: it moves to the failure queue as it is, or, without one,
    // stays in its queue reserved forever, so it is kept for inspection but never delivered again.
    private async Task SetAsideAsync(DbSet<MessengerMessage> messages, long id, QueueName queue, CancellationToken ct)
    {
        var row = messages.Where(m => m.Id == id);

        if (queues.FailureQueue is { } failureQueue && failureQueue != queue)
        {
            await row.ExecuteUpdateAsync(
                s => s.SetProperty(m => m.QueueName, failureQueue.Value).SetProperty(m => m.LockedUntil, (DateTime?)null),
                ct);
            return;
        }

        await row.ExecuteUpdateAsync(s => s.SetProperty(m => m.LockedUntil, DateTime.MaxValue), ct);
    }

    [LoggerMessage(EventId = 30, Level = LogLevel.Error, Message = "Message {Id} in queue '{Queue}' could not be deserialized; it was set aside and will not be delivered again.")]
    private partial void LogDeserializationFailed(Exception exception, long id, string queue);

    // Acknowledging or rejecting deletes the row, with a DbContext of its own.
    private sealed class ReceivedMessage(Envelope envelope, long id, IServiceScopeFactory scopeFactory) : IReceivedMessage
    {
        public Envelope Envelope { get; } = envelope;

        public Task AckAsync(CancellationToken ct) => DeleteAsync(ct);

        public Task RejectAsync(CancellationToken ct) => DeleteAsync(ct);

        private async Task DeleteAsync(CancellationToken ct)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<TContext>()
                .Set<MessengerMessage>()
                .Where(m => m.Id == id)
                .ExecuteDeleteAsync(ct);
        }
    }
}