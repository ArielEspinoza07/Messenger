using ArielEspinoza.Messenger.Abstractions;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;

namespace ArielEspinoza.Messenger.EntityFrameworkCore.Tests;

public sealed class MessageLockStoreTests : IAsyncDisposable
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"messenger-locks-{Guid.NewGuid():N}.db");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 14, 0, 0, TimeSpan.Zero));
    private readonly ServiceProvider _provider;

    public MessageLockStoreTests()
    {
        var services = new ServiceCollection();
        services.AddFakeLogging();
        services.AddSingleton<TimeProvider>(_time);
        services.AddDbContext<AppDbContext>(o => o.UseSqlite($"Data Source={_databasePath}"));
        services.AddMessenger(m => m
            .AddEntityFrameworkCoreTransport<AppDbContext>(Queues.Async)
            .AddEntityFrameworkCoreLockStore<AppDbContext>()
            .WithoutOverlapping<OrderPlaced>(o => o.Number));

        _provider = services.BuildServiceProvider();
        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IMessageLockStore Store => _provider.GetRequiredService<IMessageLockStore>();

    private Task<IMessageLock?> AcquireAsync(string key = "orders:A-1") => Store.TryAcquireAsync(key, Minute, Ct);

    private async Task<List<MessengerLock>> RowsAsync()
    {
        await using var scope = _provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Set<MessengerLock>().AsNoTracking().ToListAsync(Ct);
    }

    [Fact]
    public void TheStore_IsTheEntityFrameworkCoreOne()
    {
        Assert.IsType<EntityFrameworkCoreMessageLockStore<AppDbContext>>(Store);
    }

    [Fact]
    public async Task AcquiringAFreeKey_SavesItsLockAtOnce()
    {
        var acquired = await AcquireAsync();

        Assert.NotNull(acquired);
        Assert.Equal(_time.GetUtcNow() + Minute, acquired.ExpiresAt);
        var row = Assert.Single(await RowsAsync());
        Assert.Equal("orders:A-1", row.Key);
        Assert.Equal((_time.GetUtcNow() + Minute).UtcDateTime, DateTime.SpecifyKind(row.ExpiresAt, DateTimeKind.Utc));
    }

    [Fact]
    public async Task AHeldKey_IsNotAcquired_ButOtherKeysAre()
    {
        await using var held = await AcquireAsync();

        Assert.Null(await AcquireAsync());
        Assert.NotNull(await AcquireAsync("orders:A-2"));
    }

    [Fact]
    public async Task Releasing_DeletesTheLock_SoTheKeyCanBeAcquiredAgain()
    {
        var acquired = await AcquireAsync();

        Assert.True(await acquired!.ReleaseAsync(Ct));
        Assert.Empty(await RowsAsync());
        Assert.NotNull(await AcquireAsync());
    }

    [Fact]
    public async Task AnExpiredLock_IsTakenOver_AndItsOldOwnerCannotReleaseTheNewOne()
    {
        var expired = await AcquireAsync();
        _time.Advance(Minute + TimeSpan.FromSeconds(1));

        var current = await AcquireAsync();
        Assert.NotNull(current);

        Assert.False(await expired!.ReleaseAsync(Ct));
        Assert.Single(await RowsAsync());
        Assert.Null(await AcquireAsync());
        Assert.True(await current.ReleaseAsync(Ct));
    }

    [Fact]
    public async Task ReleasingAfterTheLockExpired_ReportsIt_AndDeletesIt()
    {
        var expired = await AcquireAsync();
        _time.Advance(Minute + TimeSpan.FromSeconds(1));

        Assert.False(await expired!.ReleaseAsync(Ct));
        Assert.Empty(await RowsAsync());
    }

    [Fact]
    public async Task AcquiringAtTheSameTime_OnlyOneWins()
    {
        // SQLite waits for its write lock synchronously, so each attempt runs on a thread of its own.
        var attempts = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Task.Run(() => AcquireAsync(), Ct)));

        Assert.Single(attempts, a => a is not null);
        Assert.Single(await RowsAsync());
    }

    [Fact]
    public async Task AKeyLongerThanTheColumn_Throws()
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => AcquireAsync(new string('k', 201)));

        Assert.Contains("shorter alias", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AddingTheStoreTwice_Throws()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddMessenger(m => m
            .AddEntityFrameworkCoreLockStore<AppDbContext>()
            .AddEntityFrameworkCoreLockStore<AppDbContext>()));

        Assert.Contains("A lock store is already added", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AddMessengerLocks_MapsTheTableWithItsKey()
    {
        using var scope = _provider.CreateScope();
        var entity = scope.ServiceProvider.GetRequiredService<AppDbContext>().Model.FindEntityType(typeof(MessengerLock))!;

        Assert.Equal("messenger_locks", entity.GetTableName());
        Assert.Equal([nameof(MessengerLock.Key)], entity.FindPrimaryKey()!.Properties.Select(p => p.Name));
        Assert.Equal(200, entity.FindProperty(nameof(MessengerLock.Key))!.GetMaxLength());
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        SqliteConnection.ClearAllPools();
        File.Delete(_databasePath);
    }
}