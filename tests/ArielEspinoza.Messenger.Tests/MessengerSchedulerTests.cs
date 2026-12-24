using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Messenger.Scheduling;
using ArielEspinoza.Messenger.Tests.Support;
using ArielEspinoza.Results;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace ArielEspinoza.Messenger.Tests;

public sealed class MessengerSchedulerTests : IAsyncDisposable
{
    public sealed record Tick(DateTimeOffset? Since = null, DateTimeOffset? Until = null);

    public sealed record FailingTick;

    public sealed class TickHandler(Probe probe, IMessageContext context) : IMessageHandler<Tick>
    {
        public Task<Result> HandleAsync(Tick message, CancellationToken ct)
        {
            var stamp = context.Current!.Last<ScheduledStamp>()!;
            probe.Add(message.Since is null
                ? $"Tick:{stamp.ScheduledAt:HH:mm}"
                : $"Tick:{message.Since:HH:mm}-{message.Until:HH:mm}");
            return Task.FromResult(Result.Success());
        }
    }

    public sealed class FailingTickHandler(Probe probe) : IMessageHandler<FailingTick>
    {
        public Task<Result> HandleAsync(FailingTick message, CancellationToken ct)
        {
            probe.Add("FailingTick");
            return Task.FromResult<Result>(Error.Failure("Tick.Down", "Down."));
        }
    }

    // Records what each claim did, around the in-memory store.
    public sealed class RecordingStore(Probe probe) : IScheduleStateStore
    {
        private readonly InMemoryScheduleStateStore _inner = new();

        public Task<DateTimeOffset?> GetLastRunAsync(string name, CancellationToken ct = default) => _inner.GetLastRunAsync(name, ct);

        public async Task<IScheduleClaim?> TryClaimAsync(string name, DateTimeOffset? previous, DateTimeOffset occurrence, CancellationToken ct = default)
        {
            var claim = await _inner.TryClaimAsync(name, previous, occurrence, ct);
            if (claim is null)
                return null;

            probe.Add($"Claimed:{occurrence:HH:mm}");
            return new RecordingClaim(probe, claim, occurrence);
        }

        public async Task SetLastRunAsync(string name, DateTimeOffset lastRun)
        {
            await using var claim = await _inner.TryClaimAsync(name, null, lastRun);
            await claim!.CompleteAsync();
        }

        private sealed class RecordingClaim(Probe probe, IScheduleClaim inner, DateTimeOffset occurrence) : IScheduleClaim
        {
            private bool _completed;

            public async Task CompleteAsync(CancellationToken ct = default)
            {
                await inner.CompleteAsync(ct);
                _completed = true;
                probe.Add($"Completed:{occurrence:HH:mm}");
            }

            public async ValueTask DisposeAsync()
            {
                await inner.DisposeAsync();
                if (!_completed)
                    probe.Add($"Reverted:{occurrence:HH:mm}");
            }
        }
    }

    // A transport whose first send fails.
    public sealed class FailsOnceTransport(Probe probe) : IMessageSender
    {
        private int _sends;

        public Task SendAsync(QueueName queue, Envelope envelope, CancellationToken ct)
        {
            if (Interlocked.Increment(ref _sends) == 1)
                throw new InvalidOperationException("The broker is down.");

            probe.Add($"Sent:{envelope.Last<ScheduledStamp>()!.ScheduledAt:HH:mm}");
            return Task.CompletedTask;
        }
    }

    private static readonly DateTimeOffset Start = new(2026, 1, 1, 14, 27, 0, TimeSpan.Zero);

    private readonly Probe _probe = new();
    private readonly FakeTimeProvider _time = new(Start);
    private readonly List<ServiceProvider> _providers = [];
    private readonly List<IHostedService> _schedulers = [];
    private RecordingStore Store { get; }

    public MessengerSchedulerTests() => Store = new RecordingStore(_probe);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task StartAsync(Action<MessengerBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddFakeLogging();
        services.AddSingleton(_probe);
        services.AddSingleton<TimeProvider>(_time);
        services.AddSingleton<IScheduleStateStore>(Store);
        services.AddSingleton<FailsOnceTransport>();
        services.AddScoped<ScopeMarker>();
        services.AddScoped<TransactionalTransport>();
        services.AddMessenger(m =>
        {
            m.AddHandler<TickHandler>().AddHandler<FailingTickHandler>();
            configure(m);
        });

        var provider = services.BuildServiceProvider();
        _providers.Add(provider);

        var scheduler = Assert.Single(provider.GetServices<IHostedService>());
        await scheduler.StartAsync(Ct);
        _schedulers.Add(scheduler);

        // Lets the scheduler read the clock and its state before the test moves the clock.
        await Task.Delay(50, Ct);
    }

    private static Action<MessengerBuilder> Hourly(Action<ScheduleEntryBuilder>? configure = null) =>
        m => m.Schedule(s =>
        {
            var entry = s.Send(new Tick()).Hourly().Named("tick");
            configure?.Invoke(entry);
        });

    // Moves the fake clock forward in steps, letting the scheduler react to each one.
    private async Task AdvanceAsync(TimeSpan total, TimeSpan step)
    {
        for (var elapsed = TimeSpan.Zero; elapsed < total; elapsed += step)
        {
            _time.Advance(step);
            await Task.Delay(5, Ct);
        }
    }

    private Task AdvanceToAsync(int hour, int minute) =>
        AdvanceAsync(new DateTimeOffset(2026, 1, 1, hour, minute, 0, TimeSpan.Zero) - _time.GetUtcNow(), TimeSpan.FromMinutes(1));

    private IEnumerable<string> Ticks => _probe.Entries.Where(e => e.StartsWith("Tick:", StringComparison.Ordinal));

    [Fact]
    public async Task AnEntry_IsSentOnItsOccurrences_WithAScheduledStamp()
    {
        await StartAsync(Hourly());

        await AdvanceToAsync(16, 0);
        await _probe.WaitForAsync(6);

        Assert.Equal(["Tick:15:00", "Tick:16:00"], Ticks);
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 16, 0, 0, TimeSpan.Zero), await Store.GetLastRunAsync("tick", Ct));
    }

    [Fact]
    public async Task ANewEntry_CatchesUpNothing()
    {
        await StartAsync(Hourly());

        await AdvanceToAsync(14, 59);
        await Task.Delay(50, Ct);

        Assert.Empty(_probe.Entries);
    }

    [Fact]
    public async Task MissedRuns_ByDefault_RunTheLastOneOnce()
    {
        await Store.SetLastRunAsync("tick", new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero));

        await StartAsync(Hourly());
        await _probe.WaitForAsync(3);

        Assert.Equal(["Claimed:14:00", "Tick:14:00", "Completed:14:00"], _probe.Entries);
    }

    [Fact]
    public async Task MissedRuns_RunAll_RunsEveryOneInOrder()
    {
        await Store.SetLastRunAsync("tick", new DateTimeOffset(2026, 1, 1, 11, 0, 0, TimeSpan.Zero));

        await StartAsync(Hourly(e => e.OnMissedRuns(MissedRuns.RunAll)));
        await _probe.WaitForAsync(9);

        Assert.Equal(["Tick:12:00", "Tick:13:00", "Tick:14:00"], Ticks);
    }

    [Fact]
    public async Task MissedRuns_Skip_RunsNone()
    {
        await Store.SetLastRunAsync("tick", new DateTimeOffset(2026, 1, 1, 11, 0, 0, TimeSpan.Zero));

        await StartAsync(Hourly(e => e.OnMissedRuns(MissedRuns.Skip)));
        await AdvanceToAsync(14, 59);
        await Task.Delay(50, Ct);

        Assert.Empty(_probe.Entries);
    }

    [Fact]
    public async Task AFactory_BuildsTheMessageFromTheOccurrenceAndThePreviousOne()
    {
        await Store.SetLastRunAsync("sync", new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));

        await StartAsync(m => m.Schedule(s => s
            .Send(run => new Tick(run.PreviousAt, run.ScheduledAt))
            .Hourly()
            .Named("sync")
            .OnMissedRuns(MissedRuns.RunAll)));
        await _probe.WaitForAsync(6);

        Assert.Equal(["Tick:12:00-13:00", "Tick:13:00-14:00"], Ticks);
    }

    [Fact]
    public async Task SeveralSchedulers_SendEachOccurrenceOnce()
    {
        await StartAsync(m => m.Schedule(s => s.Send(new Tick()).EveryMinutes(1).Named("tick")));
        await StartAsync(m => m.Schedule(s => s.Send(new Tick()).EveryMinutes(1).Named("tick")));

        await AdvanceAsync(TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(30));
        await _probe.WaitForAsync(9);
        await Task.Delay(50, Ct);

        Assert.Equal(["Tick:14:28", "Tick:14:29", "Tick:14:30"], Ticks);
    }

    [Fact]
    public async Task ASendThatFails_RevertsTheClaim_AndIsTriedAgain()
    {
        await StartAsync(Hourly(_ => { }) + (m => m.AddTransport<FailsOnceTransport>(Queues.Other).Route<Tick>().To(Queues.Other)));

        await AdvanceToAsync(15, 0);
        await _probe.WaitForAsync(2);
        Assert.Null(await Store.GetLastRunAsync("tick", Ct));

        await AdvanceAsync(MessengerScheduler.FailureDelay, TimeSpan.FromSeconds(1));
        await _probe.WaitForAsync(5);

        Assert.Equal(["Claimed:15:00", "Reverted:15:00", "Claimed:15:00", "Sent:15:00", "Completed:15:00"], _probe.Entries);
    }

    [Fact]
    public async Task ATransactionalSender_IsCommittedBeforeTheClaimCompletes()
    {
        await StartAsync(Hourly() + (m => m.AddTransport<TransactionalTransport>(Queues.Other).Route<Tick>().To(Queues.Other)));

        await AdvanceToAsync(15, 0);
        await _probe.WaitForAsync(3);

        Assert.Equal("Claimed:15:00", _probe.Entries[0]);
        Assert.StartsWith("Committed:other:Tick:", _probe.Entries[1], StringComparison.Ordinal);
        Assert.Equal("Completed:15:00", _probe.Entries[2]);
    }

    [Fact]
    public async Task AnUnroutedHandlerThatFails_IsNotTriedAgain()
    {
        await StartAsync(m => m.Schedule(s => s.Send(new FailingTick()).Hourly().Named("failing")));

        await AdvanceToAsync(15, 0);
        await _probe.WaitForAsync(3);
        await AdvanceAsync(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(1));

        Assert.Equal(["Claimed:15:00", "FailingTick", "Completed:15:00"], _probe.Entries);
    }

    [Fact]
    public void WithoutASchedule_NoSchedulerOrStoreIsRegistered()
    {
        var services = new ServiceCollection();
        services.AddMessenger(_ => { });
        using var provider = services.BuildServiceProvider();

        Assert.Empty(provider.GetServices<IHostedService>());
        Assert.Null(provider.GetService<IScheduleStateStore>());
    }

    [Fact]
    public void WithASchedule_TheInMemoryStoreIsTheDefault()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMessenger(m => m.Schedule(s => s.Send(new Tick()).Hourly()));
        using var provider = services.BuildServiceProvider();

        Assert.IsType<InMemoryScheduleStateStore>(provider.GetService<IScheduleStateStore>());
        Assert.IsType<MessengerScheduler>(Assert.Single(provider.GetServices<IHostedService>()));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var scheduler in _schedulers)
            await scheduler.StopAsync(CancellationToken.None);

        foreach (var provider in _providers)
            await provider.DisposeAsync();

        _probe.Dispose();
    }
}