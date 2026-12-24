using ArielEspinoza.Messenger.Abstractions;

namespace ArielEspinoza.Messenger.Locking;

// The default store: excludes messages handled in one process, by several workers or a concurrency above one. Several
// processes need a store they share.
internal sealed class InMemoryMessageLockStore(TimeProvider time) : IMessageLockStore
{
    private readonly Dictionary<string, (Guid Owner, DateTimeOffset ExpiresAt)> _locks = [];
    private readonly Lock _lock = new();

    public Task<IMessageLock?> TryAcquireAsync(string key, TimeSpan duration, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);

        var now = time.GetUtcNow();
        var owner = Guid.NewGuid();
        var expiresAt = now + duration;

        lock (_lock)
        {
            if (_locks.TryGetValue(key, out var held) && held.ExpiresAt > now)
                return Task.FromResult<IMessageLock?>(null);

            _locks[key] = (owner, expiresAt);
        }

        return Task.FromResult<IMessageLock?>(new MessageLock(this, key, owner, expiresAt));
    }

    // False when the lock had expired, even if nobody acquired it since: the handling outlasted it.
    private bool Release(string key, Guid owner, DateTimeOffset expiresAt)
    {
        lock (_lock)
        {
            var ours = _locks.TryGetValue(key, out var held) && held.Owner == owner && _locks.Remove(key);
            return ours && time.GetUtcNow() <= expiresAt;
        }
    }

    private sealed class MessageLock(InMemoryMessageLockStore store, string key, Guid owner, DateTimeOffset expiresAt) : IMessageLock
    {
        private bool? _released;

        public string Key => key;

        public DateTimeOffset ExpiresAt => expiresAt;

        // Once: a second call reports the first outcome.
        public Task<bool> ReleaseAsync(CancellationToken ct = default)
        {
            _released ??= store.Release(key, owner, expiresAt);
            return Task.FromResult(_released.Value);
        }

        public async ValueTask DisposeAsync() => await ReleaseAsync(CancellationToken.None);
    }
}