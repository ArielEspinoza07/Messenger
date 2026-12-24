using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Messenger.Locking;

using Microsoft.Extensions.DependencyInjection;

namespace ArielEspinoza.Messenger.Tests;

public sealed class OverlapConfigurationTests
{
    public sealed record GenerateReport;

    public sealed record SyncCustomer(int CustomerId, string? Region = null);

    private static IReadOnlyDictionary<Type, OverlapRule> Overlapping(Action<MessengerBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddMessenger(configure);
        return services.BuildServiceProvider().GetRequiredService<MessengerConfiguration>().Overlapping;
    }

    [Fact]
    public void WithoutAKey_EveryMessageOfTheTypeSharesTheLockOfItsFullName()
    {
        var rule = Overlapping(m => m.WithoutOverlapping<GenerateReport>())[typeof(GenerateReport)];

        Assert.Equal(typeof(GenerateReport).FullName, rule.LockKey(new GenerateReport()));
    }

    [Fact]
    public void WithAKey_EachKeyHasALockOfItsOwn_FormattedWithTheInvariantCulture()
    {
        var rule = Overlapping(m => m
            .Message<SyncCustomer>("customers.sync")
            .WithoutOverlapping<SyncCustomer>(c => c.CustomerId))[typeof(SyncCustomer)];

        Assert.Equal("customers.sync:42", rule.LockKey(new SyncCustomer(42)));
        Assert.Equal("customers.sync:7", rule.LockKey(new SyncCustomer(7)));
    }

    [Fact]
    public void TheAlias_CanBeDeclaredAfterWithoutOverlapping()
    {
        var rule = Overlapping(m => m
            .WithoutOverlapping<GenerateReport>()
            .Message<GenerateReport>("reports.generate"))[typeof(GenerateReport)];

        Assert.Equal("reports.generate", rule.LockKey(new GenerateReport()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void AnEmptyKey_IsAnErrorWhenTheLockKeyIsTaken(string? region)
    {
        var rule = Overlapping(m => m.WithoutOverlapping<SyncCustomer>(c => c.Region))[typeof(SyncCustomer)];

        var exception = Assert.Throws<InvalidOperationException>(() => rule.LockKey(new SyncCustomer(42, region)));

        Assert.Contains("needs a key for every message", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheDefaults_HoldTheLockAnHourAndDelayLockedMessagesTenSeconds()
    {
        var rule = Overlapping(m => m.WithoutOverlapping<GenerateReport>())[typeof(GenerateReport)];

        Assert.Equal(TimeSpan.FromHours(1), rule.LockFor);
        Assert.Equal(WhenLocked.Delay, rule.WhenLocked);
        Assert.Equal(TimeSpan.FromSeconds(10), rule.DelayWhenLocked);
    }

    [Fact]
    public void TheOptions_AreKept()
    {
        var rule = Overlapping(m => m.WithoutOverlapping<SyncCustomer>(c => c.CustomerId, o =>
        {
            o.LockFor = TimeSpan.FromMinutes(30);
            o.WhenLocked = WhenLocked.Discard;
            o.DelayWhenLocked = TimeSpan.FromMinutes(1);
        }))[typeof(SyncCustomer)];

        Assert.Equal(TimeSpan.FromMinutes(30), rule.LockFor);
        Assert.Equal(WhenLocked.Discard, rule.WhenLocked);
        Assert.Equal(TimeSpan.FromMinutes(1), rule.DelayWhenLocked);
    }

    [Fact]
    public void ATypeDeclaredTwice_Throws()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Overlapping(m => m
            .WithoutOverlapping<SyncCustomer>(c => c.CustomerId)
            .WithoutOverlapping<SyncCustomer>()));

        Assert.Contains("already declared WithoutOverlapping", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidOptions_Throw()
    {
        var options = new OverlapOptions();

        Assert.Throws<ArgumentOutOfRangeException>(() => options.LockFor = TimeSpan.Zero);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.DelayWhenLocked = TimeSpan.FromSeconds(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => options.DelayWhenLocked = TimeSpan.Zero);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.WhenLocked = (WhenLocked)42);
    }

    [Fact]
    public void ANullKey_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => Overlapping(m => m.WithoutOverlapping<SyncCustomer>(key: null!)));
    }

    [Fact]
    public void OnlyTheDeclaredTypes_HaveARule()
    {
        Assert.Empty(Overlapping(_ => { }));
        Assert.Equal([typeof(GenerateReport)], Overlapping(m => m.WithoutOverlapping<GenerateReport>()).Keys);
    }
}