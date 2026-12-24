using ArielEspinoza.Messenger.Abstractions;

using Microsoft.EntityFrameworkCore;

namespace ArielEspinoza.Messenger.EntityFrameworkCore;

// Scoped. Adds the message to the application's DbContext, so it is saved with the application's changes (an outbox).
internal sealed class EntityFrameworkCoreSender<TContext>(TContext context, MessengerMessageSerializer serializer, TimeProvider time)
    : ITransactionalMessageSender
    where TContext : DbContext
{
    public Task SendAsync(QueueName queue, Envelope envelope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(envelope);

        context.Set<MessengerMessage>().Add(serializer.ToRow(queue, envelope, time.GetUtcNow().UtcDateTime));
        return Task.CompletedTask;
    }

    public Task CommitAsync(CancellationToken ct) => context.SaveChangesAsync(ct);
}