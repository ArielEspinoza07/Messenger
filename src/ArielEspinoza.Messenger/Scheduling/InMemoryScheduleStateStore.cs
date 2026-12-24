using ArielEspinoza.Messenger.Abstractions;

namespace ArielEspinoza.Messenger.Scheduling;

// The default store: deduplicates within one process, and forgets everything on restart.
internal sealed class InMemoryScheduleStateStore : IScheduleStateStore
{
    private readonly Dictionary<string, DateTimeOffset> _lastRuns = [];
    private readonly Lock _lock = new();

    public Task<DateTimeOffset?> GetLastRunAsync(string name, CancellationToken ct = default)
    {
        lock (_lock)
            return Task.FromResult(LastRun(name));
    }

    public Task<IScheduleClaim?> TryClaimAsync(string name, DateTimeOffset? previous, DateTimeOffset occurrence, CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (LastRun(name) != previous)
                return Task.FromResult<IScheduleClaim?>(null);

            _lastRuns[name] = occurrence;
        }

        return Task.FromResult<IScheduleClaim?>(new Claim(this, name, previous, occurrence));
    }

    private DateTimeOffset? LastRun(string name) => _lastRuns.TryGetValue(name, out var lastRun) ? lastRun : null;

    private void Revert(string name, DateTimeOffset? previous, DateTimeOffset occurrence)
    {
        lock (_lock)
        {
            if (LastRun(name) != occurrence)
                return;

            if (previous is { } value)
                _lastRuns[name] = value;
            else
                _lastRuns.Remove(name);
        }
    }

    private sealed class Claim(InMemoryScheduleStateStore store, string name, DateTimeOffset? previous, DateTimeOffset occurrence)
        : IScheduleClaim
    {
        private bool _completed;

        public Task CompleteAsync(CancellationToken ct = default)
        {
            _completed = true;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            if (!_completed)
                store.Revert(name, previous, occurrence);

            return ValueTask.CompletedTask;
        }
    }
}