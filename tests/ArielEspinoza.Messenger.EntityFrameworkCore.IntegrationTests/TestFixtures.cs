using System.Collections.Concurrent;

using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Results;

using Microsoft.EntityFrameworkCore;

namespace ArielEspinoza.Messenger.EntityFrameworkCore.IntegrationTests;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddMessengerMessages().AddMessengerSchedules().AddMessengerLocks();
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
public sealed record Export(string CustomerId, int Number);

// Counts the exports running at once, across every server of a test.
public sealed class Running
{
    private int _now;
    private int _max;

    public int Max => Volatile.Read(ref _max);

    public void Enter()
    {
        var now = Interlocked.Increment(ref _now);
        int max;
        while (now > (max = Volatile.Read(ref _max)) && Interlocked.CompareExchange(ref _max, now, max) != max)
        {
        }
    }

    public void Leave() => Interlocked.Decrement(ref _now);
}

public sealed class ExportHandler(Probe probe, Running running) : IMessageHandler<Export>
{
    public async Task<Result> HandleAsync(Export message, CancellationToken ct)
    {
        running.Enter();
        try
        {
            await Task.Delay(50, ct);
            probe.Add($"Export:{message.CustomerId}:{message.Number}");
            return Result.Success();
        }
        finally
        {
            running.Leave();
        }
    }
}