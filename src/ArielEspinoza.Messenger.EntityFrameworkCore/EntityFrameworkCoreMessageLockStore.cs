using ArielEspinoza.Messenger.Abstractions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ArielEspinoza.Messenger.EntityFrameworkCore;

// Singleton. Each operation uses a DbContext of its own, outside the handler's transaction, so a lock is committed, and
// visible to every process, at once. An expired lock is taken over with a conditional update; a free key is inserted,
// and the primary key rejects a second insert, which works the same on every provider.
internal sealed class EntityFrameworkCoreMessageLockStore<TContext>(IServiceScopeFactory scopeFactory, TimeProvider time) : IMessageLockStore
    where TContext : DbContext
{
    public async Task<IMessageLock?> TryAcquireAsync(string key, TimeSpan duration, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        if (key.Length > MessengerModelBuilderExtensions.MaxLockKeyLength)
            throw new InvalidOperationException(
                $"The lock key '{key}' is longer than {MessengerModelBuilderExtensions.MaxLockKeyLength} characters; give the "
                + "message a shorter alias with Message<T>(alias), or a shorter key.");

        var now = time.GetUtcNow();
        var expiresAt = now + duration;
        var owner = Guid.NewGuid();

        await using var scope = scopeFactory.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<TContext>();
        var locks = context.Set<MessengerLock>();

        var nowUtc = now.UtcDateTime;
        var expiresAtUtc = expiresAt.UtcDateTime;
        var takenOver = await locks
            .Where(l => l.Key == key && l.ExpiresAt < nowUtc)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.Owner, owner).SetProperty(l => l.ExpiresAt, expiresAtUtc), ct);

        if (takenOver == 0)
        {
            locks.Add(new MessengerLock { Key = key, Owner = owner, ExpiresAt = expiresAtUtc });
            try
            {
                await context.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Another owner holds the key.
                return null;
            }
        }

        return new MessageLock(this, key, owner, expiresAt);
    }

    // False when the lock had expired, even if nobody took it over since: the handling outlasted it.
    private async Task<bool> ReleaseAsync(string key, Guid owner, DateTimeOffset expiresAt, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var deleted = await scope.ServiceProvider.GetRequiredService<TContext>().Set<MessengerLock>()
            .Where(l => l.Key == key && l.Owner == owner)
            .ExecuteDeleteAsync(ct);

        return deleted == 1 && time.GetUtcNow() <= expiresAt;
    }

    private sealed class MessageLock(EntityFrameworkCoreMessageLockStore<TContext> store, string key, Guid owner, DateTimeOffset expiresAt)
        : IMessageLock
    {
        private bool? _released;

        public string Key => key;

        public DateTimeOffset ExpiresAt => expiresAt;

        // Once: a second call reports the first outcome.
        public async Task<bool> ReleaseAsync(CancellationToken ct = default)
        {
            _released ??= await store.ReleaseAsync(key, owner, expiresAt, ct);
            return _released.Value;
        }

        public async ValueTask DisposeAsync() => await ReleaseAsync(CancellationToken.None);
    }
}