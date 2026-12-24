using System.Collections.Concurrent;

using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Results;

using Microsoft.EntityFrameworkCore;

namespace ArielEspinoza.Messenger.EntityFrameworkCore.Tests;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddMessengerMessages().AddMessengerSchedules().AddMessengerLocks();
}

public sealed class Order
{
    public int Id { get; set; }

    public required string Number { get; set; }
}

public static class Queues
{
    public static readonly QueueName Async = new("async");
    public static readonly QueueName Failed = new("failed");
    public static readonly QueueName Other = new("other");
}

public sealed record OrderPlaced(string Number);

public sealed record FlakyJob;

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
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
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

// Fails the first time it runs, then succeeds.
public sealed class FlakyHandler(Probe probe) : IMessageHandler<FlakyJob>
{
    public Task<Result> HandleAsync(FlakyJob message, CancellationToken ct)
    {
        var first = !probe.Entries.Contains("Flaky:failed");
        probe.Add(first ? "Flaky:failed" : "Flaky:ok");
        return Task.FromResult(first ? Result.Failure(Error.Failure("Flaky.Down", "Down.")) : Result.Success());
    }
}
public sealed record PaymentJob(string Number);

// Fails with a non-retryable error while the gateway is down, then succeeds.
public sealed class Gateway
{
    public bool Down { get; set; } = true;
}

public sealed class PaymentJobHandler(Probe probe, Gateway gateway) : IMessageHandler<PaymentJob>
{
    public Task<Result> HandleAsync(PaymentJob message, CancellationToken ct)
    {
        probe.Add($"Payment:{message.Number}:{(gateway.Down ? "failed" : "ok")}");
        return Task.FromResult(gateway.Down ? Result.Failure(Error.Conflict("Payments.Declined", "Declined.")) : Result.Success());
    }
}