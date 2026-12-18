using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

using ArielEspinoza.Messenger.Abstractions;

using Microsoft.Extensions.Logging;

namespace ArielEspinoza.Messenger.Transports;

// Singleton: queues in memory, for tests and local development. Messages are serialized like on a real transport,
// so serialization problems show up here first. Nothing is persisted: pending messages are lost when the app stops.
internal sealed partial class InMemoryTransport(
    IMessageSerializer serializer,
    TimeProvider time,
    ILogger<InMemoryTransport> logger) : IMessageSender, IMessageReceiver
{
    private readonly ConcurrentDictionary<QueueName, Channel<SerializedEnvelope>> _queues = new();

    public Task SendAsync(QueueName queue, Envelope envelope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(envelope);

        var serialized = serializer.Serialize(envelope);
        var delay = envelope.Last<DelayStamp>()?.Delay ?? TimeSpan.Zero;

        if (delay <= TimeSpan.Zero)
            return Queue(queue).Writer.WriteAsync(serialized, ct).AsTask();

        _ = DeliverLaterAsync(queue, serialized, delay);
        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<IReceivedMessage> ReceiveAsync(QueueName queue, [EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(queue);

        await foreach (var serialized in Queue(queue).Reader.ReadAllAsync(ct))
        {
            Envelope envelope;
            try
            {
                envelope = serializer.Deserialize(serialized);
            }
            catch (Exception ex)
            {
                // It will never deserialize: drop it instead of stopping the queue.
                LogDeserializationFailed(ex, queue.Value);
                continue;
            }

            yield return new ReceivedMessage(envelope);
        }
    }

    private Channel<SerializedEnvelope> Queue(QueueName queue) =>
        _queues.GetOrAdd(queue, _ => Channel.CreateUnbounded<SerializedEnvelope>());

    private async Task DeliverLaterAsync(QueueName queue, SerializedEnvelope serialized, TimeSpan delay)
    {
        await Task.Delay(delay, time).ConfigureAwait(false);
        Queue(queue).Writer.TryWrite(serialized);
    }

    [LoggerMessage(EventId = 10, Level = LogLevel.Error, Message = "A message in queue '{Queue}' could not be deserialized and was dropped.")]
    private partial void LogDeserializationFailed(Exception exception, string queue);

    // Taking the message from the channel already removed it, so there is nothing to confirm.
    private sealed class ReceivedMessage(Envelope envelope) : IReceivedMessage
    {
        public Envelope Envelope { get; } = envelope;

        public Task AckAsync(CancellationToken ct) => Task.CompletedTask;

        public Task RejectAsync(CancellationToken ct) => Task.CompletedTask;
    }
}