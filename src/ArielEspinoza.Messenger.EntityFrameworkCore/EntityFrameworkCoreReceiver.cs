using System.Runtime.CompilerServices;

using ArielEspinoza.Messenger.Abstractions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ArielEspinoza.Messenger.EntityFrameworkCore;

// Singleton. Polls the queue for available messages and reserves each one, with a DbContext of its own per batch.
internal sealed partial class EntityFrameworkCoreReceiver<TContext>(
    IServiceScopeFactory scopeFactory,
    MessengerMessageSerializer serializer,
    MessengerQueues queues,
    TransportSettings<TContext> settings,
    TimeProvider time,
    ILogger<EntityFrameworkCoreTransport<TContext>> logger) : IMessageReceiver
    where TContext : DbContext
{
    private EntityFrameworkCoreTransportOptions Options => settings.Options;

    private DateTime Now => time.GetUtcNow().UtcDateTime;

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
        var table = MessengerMessageTable.Of<TContext>(scope.ServiceProvider);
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
            await MessengerMessageTable.Of<TContext>(scope.ServiceProvider).DeleteAsync(queue, id, ct);
        }
    }
}