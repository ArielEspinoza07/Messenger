using ArielEspinoza.Messenger.Tests.Support;

using Microsoft.Extensions.DependencyInjection;

namespace ArielEspinoza.Messenger.Tests;

public sealed class AddWorkerTests
{
    private static void AddMessenger(Action<MessengerBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddSingleton<OtherFakeTransport>();
        services.AddMessenger(m =>
        {
            m.AddInMemoryTransport(Queues.Async, Queues.Failed);
            configure(m);
        });
    }

    [Fact]
    public void AddWorker_OnAnUnregisteredQueue_Throws()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => AddMessenger(m => m.AddWorker(Queues.Other)));

        Assert.StartsWith("The worker targets queue 'other', which is not registered", exception.Message);
    }

    [Fact]
    public void AddWorker_OnASendOnlyTransport_Throws()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => AddMessenger(m =>
            m.AddTransport<OtherFakeTransport>(Queues.Other).AddWorker(Queues.Other)));

        Assert.Equal(
            "The worker of queue 'other' needs a transport that receives, but 'OtherFakeTransport' only sends.",
            exception.Message);
    }

    [Fact]
    public void AddWorker_OnTheFailureQueue_Throws()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => AddMessenger(m =>
            m.FailureQueue(Queues.Failed).AddWorker(Queues.Failed)));

        Assert.Contains("is the failure queue", exception.Message);
    }

    [Fact]
    public void AddWorker_TwiceOnTheSameQueue_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => AddMessenger(m => m.AddWorker(Queues.Async).AddWorker(Queues.Async)));
    }

    [Fact]
    public void AddWorker_WithAMaximumDelayShorterThanTheInitialDelay_Throws()
    {
        Assert.Throws<ArgumentException>(() => AddMessenger(m => m.AddWorker(Queues.Async, o =>
        {
            o.InitialDelay = TimeSpan.FromMinutes(10);
            o.MaxDelay = TimeSpan.FromMinutes(1);
        })));
    }

    [Fact]
    public void WorkerOptions_RejectInvalidValues()
    {
        var options = new WorkerOptions();

        Assert.Throws<ArgumentOutOfRangeException>(() => options.Concurrency = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxRetries = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.InitialDelay = TimeSpan.Zero);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxDelay = TimeSpan.Zero);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.Jitter = 1.5);
    }

    [Fact]
    public void WorkerOptions_HaveTheDocumentedDefaults()
    {
        var options = new WorkerOptions();

        Assert.Equal(1, options.Concurrency);
        Assert.Equal(3, options.MaxRetries);
        Assert.Equal(TimeSpan.FromSeconds(1), options.InitialDelay);
        Assert.Equal(TimeSpan.FromHours(1), options.MaxDelay);
        Assert.Equal(0.1, options.Jitter);
    }
}