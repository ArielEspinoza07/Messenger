using System.Collections.Concurrent;

using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Results;

using Microsoft.EntityFrameworkCore;

namespace ArielEspinoza.Messenger.EntityFrameworkCore.IntegrationTests;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddMessengerMessages().AddMessengerSchedules();
}

public static class Queues
{
    public static readonly QueueName Async = new("async");
    public static readonly QueueName Failed = new("failed");
}

public sealed record OrderPlaced(string Number);

// Serializes, but has no constructor System.Text.Json can use to deserialize it.
public sealed class NotDeserializable
{
    private NotDeserializable(int value, string other) => Value = value + other.Length;

    public int Value { get; }

    public static NotDeserializable Create() => new(1, string.Empty);
}

public sealed class Probe : IDisposable
{
    private readonly ConcurrentQueue<string> _entries = new();
    private readonly SemaphoreSlim _added = new(0);

    public IReadOnlyList<string> Entries => [.. _entries];

    public void Add(string entry)
    {
        _entries.Enqueue(entry);
        _added.Release();
    }

    public async Task WaitForAsync(int count)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (_entries.Count < count)
            await _added.WaitAsync(cts.Token);
    }

    public void Dispose() => _added.Dispose();
}

public sealed class OrderPlacedHandler(Probe probe) : IMessageHandler<OrderPlaced>
{
    public Task<Result> HandleAsync(OrderPlaced message, CancellationToken ct)
    {
        probe.Add($"OrderPlaced:{message.Number}");
        return Task.FromResult(Result.Success());
    }
}