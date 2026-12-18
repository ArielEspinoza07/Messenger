using System.Collections.Concurrent;

using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Results;

namespace ArielEspinoza.Messenger.Tests.Support;

// What the worker handlers did, with a way to wait for it.
public sealed class Probe : IDisposable
{
    private readonly ConcurrentQueue<string> _entries = new();
    private readonly SemaphoreSlim _added = new(0);

    public IReadOnlyList<string> Entries => [.. _entries];

    public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Add(string entry)
    {
        _entries.Enqueue(entry);
        _added.Release();
    }

    public async Task WaitForAsync(int count)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (_entries.Count < count)
            await _added.WaitAsync(cts.Token);
    }

    public void Dispose() => _added.Dispose();
}

public sealed record Job(int Id);

public sealed record FlakyJob;

public sealed record InvalidJob;

public sealed record AlwaysFailingJob;

public sealed record OrphanJob;

public sealed record SlowJob;

public sealed class JobHandler(Probe probe, IMessageContext context) : IMessageHandler<Job>
{
    public Task<Result> HandleAsync(Job message, CancellationToken ct)
    {
        probe.Add($"Job:{message.Id}:{context.Current?.Last<ReceivedStamp>()?.Queue}");
        return Task.FromResult(Result.Success());
    }
}

public sealed class SteadyHandler(Probe probe) : IMessageHandler<FlakyJob>
{
    public Task<Result> HandleAsync(FlakyJob message, CancellationToken ct)
    {
        probe.Add("Steady");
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

public sealed class InvalidJobHandler(Probe probe) : IMessageHandler<InvalidJob>
{
    public Task<Result> HandleAsync(InvalidJob message, CancellationToken ct)
    {
        probe.Add("Invalid");
        return Task.FromResult<Result>(Error.Validation("Job.Invalid", "The job is invalid."));
    }
}

public sealed class AlwaysFailingHandler(Probe probe) : IMessageHandler<AlwaysFailingJob>
{
    public Task<Result> HandleAsync(AlwaysFailingJob message, CancellationToken ct)
    {
        probe.Add("Failing");
        return Task.FromResult<Result>(Error.Failure("Job.Down", "Still down."));
    }
}

public sealed class SlowHandler(Probe probe) : IMessageHandler<SlowJob>
{
    public async Task<Result> HandleAsync(SlowJob message, CancellationToken ct)
    {
        probe.Add("Slow:started");
        await probe.Gate.Task;
        probe.Add("Slow:finished");
        return Result.Success();
    }
}
// One instance per scope, to tell scopes apart.
public sealed class ScopeMarker
{
    public Guid Id { get; } = Guid.NewGuid();
}

public sealed record ScopedFailingJob;

public sealed class ScopedFailingHandler(Probe probe, ScopeMarker marker) : IMessageHandler<ScopedFailingJob>
{
    public Task<Result> HandleAsync(ScopedFailingJob message, CancellationToken ct)
    {
        probe.Add($"Handler:{marker.Id}");
        return Task.FromResult<Result>(Error.Validation("Job.Invalid", "Invalid."));
    }
}

// Scoped, like an outbox: records what it staged and when it was committed, with the scope it lives in.
public sealed class TransactionalTransport(Probe probe, ScopeMarker marker) : ITransactionalMessageSender
{
    private readonly List<string> _staged = [];

    public Task SendAsync(QueueName queue, Envelope envelope, CancellationToken ct)
    {
        _staged.Add($"{queue}:{envelope.Message.GetType().Name}");
        return Task.CompletedTask;
    }

    public Task CommitAsync(CancellationToken ct)
    {
        foreach (var staged in _staged)
            probe.Add($"Committed:{staged}:{marker.Id}");

        return Task.CompletedTask;
    }
}