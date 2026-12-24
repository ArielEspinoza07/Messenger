using ArielEspinoza.Messenger.Abstractions;

using Microsoft.EntityFrameworkCore;

namespace ArielEspinoza.Messenger.EntityFrameworkCore;

// The options of the transport of one DbContext type.
internal sealed record TransportSettings<TContext>(EntityFrameworkCoreTransportOptions Options)
    where TContext : DbContext;

// Scoped. The type the queues map to: sending goes to the sender, receiving to the receiver and browsing to the browser.
internal sealed class EntityFrameworkCoreTransport<TContext>(
    EntityFrameworkCoreSender<TContext> sender,
    EntityFrameworkCoreReceiver<TContext> receiver,
    EntityFrameworkCoreQueueBrowser<TContext> browser) : ITransactionalMessageSender, IMessageReceiver, IQueueBrowser
    where TContext : DbContext
{
    public Task SendAsync(QueueName queue, Envelope envelope, CancellationToken ct) => sender.SendAsync(queue, envelope, ct);

    public Task CommitAsync(CancellationToken ct) => sender.CommitAsync(ct);

    public IAsyncEnumerable<IReceivedMessage> ReceiveAsync(QueueName queue, CancellationToken ct) => receiver.ReceiveAsync(queue, ct);

    public Task<int> CountAsync(QueueName queue, FailedMessageFilter? filter, CancellationToken ct) => browser.CountAsync(queue, filter, ct);

    public Task<IReadOnlyList<StoredMessage>> ListAsync(QueueName queue, int skip, int take, FailedMessageFilter? filter, CancellationToken ct) =>
        browser.ListAsync(queue, skip, take, filter, ct);

    public Task<StoredMessage?> FindAsync(QueueName queue, string id, CancellationToken ct) => browser.FindAsync(queue, id, ct);

    public Task<bool> ClaimAsync(QueueName queue, string id, CancellationToken ct) => browser.ClaimAsync(queue, id, ct);

    public Task<IReadOnlyList<StoredMessage>> ClaimBatchAsync(QueueName queue, int take, FailedMessageFilter? filter, CancellationToken ct) =>
        browser.ClaimBatchAsync(queue, take, filter, ct);

    public Task<bool> DeleteAsync(QueueName queue, string id, CancellationToken ct) => browser.DeleteAsync(queue, id, ct);
}