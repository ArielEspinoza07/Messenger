using ArielEspinoza.Messenger.Abstractions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ArielEspinoza.Messenger.EntityFrameworkCore;

// The queries on the messages table. A message is reserved with a conditional update, which works the same on every
// provider: only one reader wins it, until its reservation expires.
internal sealed class MessengerMessageTable(DbSet<MessengerMessage> messages)
{
    public static MessengerMessageTable Of<TContext>(IServiceProvider services)
        where TContext : DbContext
        => new(services.GetRequiredService<TContext>().Set<MessengerMessage>());

    public IQueryable<MessengerMessage> InQueue(QueueName queue, FailedMessageFilter? filter = null)
    {
        var query = messages.AsNoTracking().Where(m => m.QueueName == queue.Value);
        if (filter?.MessageType is { } messageType)
            query = query.Where(m => m.MessageType == messageType);
        if (filter?.ErrorCode is { } errorCode)
            query = query.Where(m => m.ErrorCode == errorCode);

        return query;
    }

    // The messages nobody holds, oldest first.
    public Task<List<MessengerMessage>> UnreservedAsync(QueueName queue, FailedMessageFilter? filter, DateTime now, int take, CancellationToken ct) =>
        InQueue(queue, filter)
            .Where(m => m.LockedUntil == null || m.LockedUntil < now)
            .OrderBy(m => m.Id)
            .Take(take)
            .ToListAsync(ct);

    // The messages ready to be delivered: available and unreserved, oldest first.
    public Task<List<MessengerMessage>> DeliverableAsync(QueueName queue, DateTime now, int take, CancellationToken ct) =>
        InQueue(queue)
            .Where(m => m.AvailableAt <= now && (m.LockedUntil == null || m.LockedUntil < now))
            .OrderBy(m => m.Id)
            .Take(take)
            .ToListAsync(ct);

    // Reserved only if nobody reserved it first.
    public async Task<bool> TryReserveAsync(QueueName queue, long id, DateTime now, DateTime lockedUntil, CancellationToken ct) =>
        await messages
            .Where(m => m.Id == id && m.QueueName == queue.Value && (m.LockedUntil == null || m.LockedUntil < now))
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.LockedUntil, lockedUntil), ct) > 0;

    // Moves the message to the failure queue as it is, or, without one, reserves it forever, so it is kept for
    // inspection but never delivered again.
    public async Task SetAsideAsync(QueueName queue, long id, QueueName? failureQueue, DateTime now, CancellationToken ct)
    {
        var row = messages.Where(m => m.Id == id && m.QueueName == queue.Value);

        if (failureQueue is not null && failureQueue != queue)
        {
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

    public async Task<bool> DeleteAsync(QueueName queue, long id, CancellationToken ct) =>
        await messages.Where(m => m.Id == id && m.QueueName == queue.Value).ExecuteDeleteAsync(ct) > 0;
}