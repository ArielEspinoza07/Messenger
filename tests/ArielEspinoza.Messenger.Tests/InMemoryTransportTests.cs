using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Messenger.Tests.Support;
using ArielEspinoza.Messenger.Transports;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;

namespace ArielEspinoza.Messenger.Tests;

public sealed class InMemoryTransportTests : IDisposable
{
    public sealed record OrderCreated(int Number);

    // Serializes, but has no constructor System.Text.Json can use to deserialize it.
    public sealed class NotDeserializable
    {
        private NotDeserializable(int value, string other) => Value = value + other.Length;

        public int Value { get; }

        public static NotDeserializable Create() => new(1, string.Empty);
    }

    private readonly FakeTimeProvider _time = new();
    private readonly ServiceProvider _provider;
    private readonly InMemoryTransport _transport;

    public InMemoryTransportTests()
    {
        var services = new ServiceCollection();
        services.AddFakeLogging();
        services.AddSingleton<TimeProvider>(_time);
        services.AddMessenger(m => m.AddInMemoryTransport(Queues.Async, Queues.Other));

        _provider = services.BuildServiceProvider();
        _transport = _provider.GetRequiredService<InMemoryTransport>();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<List<Envelope>> ReceiveAsync(QueueName queue, int count)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(TimeSpan.FromSeconds(5));

        var received = new List<Envelope>();
        await foreach (var message in _transport.ReceiveAsync(queue, cts.Token))
        {
            received.Add(message.Envelope);
            await message.AckAsync(cts.Token);
            if (received.Count == count)
                break;
        }

        return received;
    }

    [Fact]
    public void AddInMemoryTransport_RegistersTheQueues()
    {
        var configuration = _provider.GetRequiredService<MessengerConfiguration>();

        Assert.Equal(typeof(InMemoryTransport), configuration.Transports[Queues.Async]);
        Assert.Equal(typeof(InMemoryTransport), configuration.Transports[Queues.Other]);
    }

    [Fact]
    public async Task Receive_ReturnsTheMessagesOfTheQueueInOrder()
    {
        await _transport.SendAsync(Queues.Async, new Envelope(new OrderCreated(1)), Ct);
        await _transport.SendAsync(Queues.Other, new Envelope(new OrderCreated(99)), Ct);
        await _transport.SendAsync(Queues.Async, new Envelope(new OrderCreated(2)), Ct);

        var received = await ReceiveAsync(Queues.Async, 2);

        Assert.Equal([new OrderCreated(1), new OrderCreated(2)], received.Select(e => e.Message));
    }

    [Fact]
    public async Task Send_SerializesTheMessage_SoOnlySendableStampsArrive()
    {
        await _transport.SendAsync(
            Queues.Async,
            new Envelope(new OrderCreated(1), new RedeliveryStamp(1), new MarkerStamp("local")),
            Ct);

        var envelope = Assert.Single(await ReceiveAsync(Queues.Async, 1));

        Assert.Equal<IStamp>([new RedeliveryStamp(1)], envelope.Stamps);
    }

    [Fact]
    public async Task Send_WithADelay_DeliversOnlyAfterTheDelay()
    {
        await _transport.SendAsync(Queues.Async, new Envelope(new OrderCreated(1), new DelayStamp(TimeSpan.FromMinutes(5))), Ct);
        var receiving = ReceiveAsync(Queues.Async, 1);

        _time.Advance(TimeSpan.FromMinutes(4));
        await Task.Delay(50, Ct);
        Assert.False(receiving.IsCompleted);

        _time.Advance(TimeSpan.FromMinutes(1));
        var envelope = Assert.Single(await receiving);

        Assert.Equal(new OrderCreated(1), envelope.Message);
    }

    [Fact]
    public async Task Receive_SkipsAndLogsAMessageThatCannotBeDeserialized()
    {
        await _transport.SendAsync(Queues.Async, new Envelope(NotDeserializable.Create()), Ct);
        await _transport.SendAsync(Queues.Async, new Envelope(new OrderCreated(2)), Ct);

        var envelope = Assert.Single(await ReceiveAsync(Queues.Async, 1));

        Assert.Equal(new OrderCreated(2), envelope.Message);
        var record = _provider.GetRequiredService<FakeLogCollector>().LatestRecord;
        Assert.Equal(LogLevel.Error, record.Level);
        Assert.Contains("'async'", record.Message);
    }

    [Fact]
    public async Task Dispatch_ARoutedMessage_ArrivesInItsInMemoryQueue()
    {
        var services = new ServiceCollection();
        services.AddFakeLogging();
        services.AddMessenger(m => m.AddInMemoryTransport(Queues.Async).Route<OrderCreated>().To(Queues.Async));
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var result = await scope.ServiceProvider.GetRequiredService<IMessageBus>().DispatchAsync(new OrderCreated(7), Ct);

        Assert.True(result.IsSuccess);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(TimeSpan.FromSeconds(5));
        await foreach (var message in provider.GetRequiredService<InMemoryTransport>().ReceiveAsync(Queues.Async, cts.Token))
        {
            Assert.Equal(new OrderCreated(7), message.Envelope.Message);
            break;
        }
    }

    public void Dispose() => _provider.Dispose();
}