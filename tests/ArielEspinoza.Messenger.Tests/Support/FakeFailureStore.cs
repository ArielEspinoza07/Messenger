using ArielEspinoza.Messenger.Abstractions;

namespace ArielEspinoza.Messenger.Tests.Support;

// A failure queue in a list, with the browsing capability.
internal sealed class FakeFailureStore : IMessageSender, IQueueBrowser
{
    private int _nextId;

    public List<Entry> Entries { get; } = [];

    public bool Broken { get; set; }

    public sealed class Entry(string id, string messageType, Envelope? envelope, DateTimeOffset storedAt)
    {
        public string Id { get; } = id;

        public string MessageType { get; } = messageType;

        public Envelope? Envelope { get; } = envelope;

        public DateTimeOffset StoredAt { get; } = storedAt;

        public bool Claimed { get; set; }

        public StoredMessage ToStored() => new(Id, MessageType, Envelope, StoredAt);
    }

    public string Add(Envelope? envelope, string? messageType = null, DateTimeOffset storedAt = default)
    {
        var id = (++_nextId).ToString(System.Globalization.CultureInfo.InvariantCulture);
        Entries.Add(new Entry(id, messageType ?? envelope!.Message.GetType().Name, envelope, storedAt));
        return id;
    }

    public Task SendAsync(QueueName queue, Envelope envelope, CancellationToken ct)
    {
        Add(envelope);
        return Task.CompletedTask;
    }

    public Task<int> CountAsync(QueueName queue, FailedMessageFilter? filter, CancellationToken ct) =>
        Run(() => Matching(filter).Count());

    public Task<IReadOnlyList<StoredMessage>> ListAsync(QueueName queue, int skip, int take, FailedMessageFilter? filter, CancellationToken ct) =>
        Run<IReadOnlyList<StoredMessage>>(() => [.. Matching(filter).Reverse().Skip(skip).Take(take).Select(e => e.ToStored())]);

    public Task<StoredMessage?> FindAsync(QueueName queue, string id, CancellationToken ct) =>
        Run(() => Entries.SingleOrDefault(e => e.Id == id)?.ToStored());

    public Task<bool> ClaimAsync(QueueName queue, string id, CancellationToken ct) => Run(() =>
    {
        var entry = Entries.SingleOrDefault(e => e.Id == id);
        if (entry is null || entry.Claimed)
            return false;

        entry.Claimed = true;
        return true;
    });

    public Task<IReadOnlyList<StoredMessage>> ClaimBatchAsync(QueueName queue, int take, FailedMessageFilter? filter, CancellationToken ct) =>
        Run<IReadOnlyList<StoredMessage>>(() =>
        {
            var batch = Matching(filter).Where(e => !e.Claimed).Take(take).ToList();
            batch.ForEach(e => e.Claimed = true);
            return [.. batch.Select(e => e.ToStored())];
        });

    public Task<bool> DeleteAsync(QueueName queue, string id, CancellationToken ct) =>
        Run(() => Entries.RemoveAll(e => e.Id == id) > 0);

    private IEnumerable<Entry> Matching(FailedMessageFilter? filter) =>
        Entries.Where(e =>
            (filter?.MessageType is null || e.MessageType == filter.MessageType)
            && (filter?.ErrorCode is null || e.Envelope?.Last<ErrorDetailsStamp>()?.Code == filter.ErrorCode));

    private Task<T> Run<T>(Func<T> action) =>
        Broken ? throw new InvalidOperationException("Database down.") : Task.FromResult(action());
}