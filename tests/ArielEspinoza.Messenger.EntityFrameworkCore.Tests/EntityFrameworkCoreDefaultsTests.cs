using ArielEspinoza.Messenger.Abstractions;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ArielEspinoza.Messenger.EntityFrameworkCore.Tests;

public sealed class EntityFrameworkCoreDefaultsTests : IAsyncDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"messenger-{Guid.NewGuid():N}.db");
    private readonly Probe _probe = new();
    private ServiceProvider? _provider;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ServiceProvider Build(Action<MessengerBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(_probe);
        services.AddDbContext<AppDbContext>(o => o.UseSqlite($"Data Source={_databasePath}"));
        services.AddMessenger(configure);
        _provider = services.BuildServiceProvider();
        return _provider;
    }

    private sealed class SchemaDbContext(DbContextOptions<SchemaDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddMessenger("messaging");
    }

    [Fact]
    public void AddEntityFrameworkCore_KeepsTheQueuesTheScheduleStateAndTheLocksInTheContext()
    {
        var provider = Build(m => m.AddEntityFrameworkCore<AppDbContext>().FailureQueue().AddWorker());

        using var scope = provider.CreateScope();
        Assert.IsType<EntityFrameworkCoreScheduleStateStore<AppDbContext>>(scope.ServiceProvider.GetRequiredService<IScheduleStateStore>());
        Assert.IsType<EntityFrameworkCoreMessageLockStore<AppDbContext>>(provider.GetRequiredService<IMessageLockStore>());
    }

    [Fact]
    public void AddEntityFrameworkCore_OnOtherQueues_RegistersThoseQueues()
    {
        var emails = new QueueName("emails");

        var exception = Assert.Throws<InvalidOperationException>(() => Build(m => m
            .AddEntityFrameworkCore<AppDbContext>([emails, QueueName.Failed])
            .FailureQueue()
            .AddWorker(emails)
            .AddWorker()));

        Assert.StartsWith("The worker targets queue 'async', which is not registered", exception.Message);
    }

    [Fact]
    public void AddEntityFrameworkCore_AfterAStoreWasAdded_Throws()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Build(m => m
            .AddEntityFrameworkCoreLockStore<AppDbContext>()
            .AddEntityFrameworkCore<AppDbContext>()));

        Assert.Equal("A lock store is already added; messages are locked in one store.", exception.Message);
    }

    [Fact]
    public void ATransportWithoutQueues_HoldsTheAsyncAndFailedQueues()
    {
        // AddMessenger validates that the failure queue and the worker are on registered queues.
        var provider = Build(m => m
            .AddEntityFrameworkCoreTransport<AppDbContext>(o => o.BatchSize = 5)
            .FailureQueue()
            .AddWorker());

        Assert.NotNull(provider);
    }

    [Fact]
    public void AddMessenger_MapsEveryTableInTheSchema()
    {
        using var context = new SchemaDbContext(new DbContextOptionsBuilder<SchemaDbContext>().UseSqlite("Data Source=:memory:").Options);

        Assert.Equal(
            ["messaging.messenger_locks", "messaging.messenger_messages", "messaging.messenger_schedules"],
            context.Model.GetEntityTypes().Select(e => $"{e.GetSchema()}.{e.GetTableName()}").Order());
    }

    [Fact]
    public async Task TheDefaults_HandleAMessageSavedByTheApplication()
    {
        var provider = Build(m => m
            .AddEntityFrameworkCore<AppDbContext>(o => o.PollingInterval = TimeSpan.FromMilliseconds(50))
            .AddHandler<OrderPlacedHandler>()
            .Route<OrderPlaced>().Async()
            .FailureQueue()
            .AddWorker());
        await using (var scope = provider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync(Ct);
        var worker = Assert.Single(provider.GetServices<IHostedService>());
        await worker.StartAsync(Ct);

        try
        {
            await using (var scope = provider.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<IMessageBus>().DispatchAsync(new OrderPlaced("A-1"), Ct);
                await scope.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync(Ct);
            }

            await _probe.WaitForAsync(1);
            Assert.Equal(["OrderPlaced:A-1"], _probe.Entries);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_provider is not null)
            await _provider.DisposeAsync();
        _probe.Dispose();
        SqliteConnection.ClearAllPools();
        File.Delete(_databasePath);
    }
}