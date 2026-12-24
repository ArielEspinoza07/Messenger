using System.Globalization;

using ArielEspinoza.Messenger.Abstractions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ArielEspinoza.Messenger.EntityFrameworkCore;

// Singleton. Lists, reserves and deletes the stored messages of a queue, with a DbContext of its own per call.
internal sealed class EntityFrameworkCoreQueueBrowser<TContext>(
    IServiceScopeFactory scopeFactory,
    MessengerMessageSerializer serializer,
    TransportSettings<TContext> settings,
    TimeProvider time) : IQueueBrowser
    where TContext : DbContext
{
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
        var now = time.GetUtcNow().UtcDateTime;
        return await Table(scope).TryReserveAsync(queue, rowId, now, now + settings.Options.LockDuration, ct);
    }

    public async Task<IReadOnlyList<StoredMessage>> ClaimBatchAsync(QueueName queue, int take, FailedMessageFilter? filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(queue);

        await using var scope = scopeFactory.CreateAsyncScope();
        var table = Table(scope);
        var now = time.GetUtcNow().UtcDateTime;

        var claimed = new List<StoredMessage>();
        foreach (var candidate in await table.UnreservedAsync(queue, filter, now, take, ct))
        {
            if (await table.TryReserveAsync(queue, candidate.Id, now, now + settings.Options.LockDuration, ct))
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

    private static MessengerMessageTable Table(AsyncServiceScope scope) => MessengerMessageTable.Of<TContext>(scope.ServiceProvider);

    private static long? ParseId(string id) =>
        long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
}