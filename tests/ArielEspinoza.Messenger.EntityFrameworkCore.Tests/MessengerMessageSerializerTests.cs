using System.Text.Json;

using ArielEspinoza.Messenger.Abstractions;

using Microsoft.Extensions.DependencyInjection;

namespace ArielEspinoza.Messenger.EntityFrameworkCore.Tests;

public sealed class MessengerMessageSerializerTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly ServiceProvider _provider;
    private readonly MessengerMessageSerializer _serializer;

    public MessengerMessageSerializerTests()
    {
        var services = new ServiceCollection();
        services.AddMessenger(m => m.Message<OrderPlaced>("order-placed"));
        _provider = services.BuildServiceProvider();
        _serializer = new MessengerMessageSerializer(_provider.GetRequiredService<IMessageSerializer>());
    }

    [Fact]
    public void ToRow_MapsTheEnvelopeToARowOfTheQueue()
    {
        var row = _serializer.ToRow(Queues.Async, new Envelope(new OrderPlaced("A-1"), []), Now);

        Assert.Equal("async", row.QueueName);
        Assert.Equal("order-placed", row.MessageType);
        Assert.Equal("order-placed", JsonSerializer.Deserialize<Dictionary<string, string>>(row.Headers)!["type"]);
        Assert.Null(row.ErrorCode);
        Assert.Equal(Now, row.CreatedAt);
        Assert.Equal(Now, row.AvailableAt);
        Assert.Null(row.LockedUntil);
    }

    [Fact]
    public void ToRow_WithADelay_MakesTheRowAvailableLater()
    {
        var row = _serializer.ToRow(Queues.Async, new Envelope(new OrderPlaced("A-1"), [new DelayStamp(TimeSpan.FromMinutes(5))]), Now);

        Assert.Equal(Now, row.CreatedAt);
        Assert.Equal(Now.AddMinutes(5), row.AvailableAt);
    }

    [Fact]
    public void ToRow_KeepsTheLastErrorCode_CutToTheColumnLength()
    {
        var code = new string('x', MessengerModelBuilderExtensions.MaxErrorCodeLength + 10);
        var envelope = new Envelope(
            new OrderPlaced("A-1"),
            [
                new ErrorDetailsStamp("First", "First.", Queues.Async, Now),
                new ErrorDetailsStamp(code, "Last.", Queues.Async, Now),
            ]);

        var row = _serializer.ToRow(Queues.Failed, envelope, Now);

        Assert.Equal(code[..MessengerModelBuilderExtensions.MaxErrorCodeLength], row.ErrorCode);
    }

    [Fact]
    public void ToRow_WithATypeNameLongerThanTheColumn_Throws()
    {
        using var provider = new ServiceCollection()
            .AddMessenger(m => m.Message<OrderPlaced>(new string('a', MessengerModelBuilderExtensions.MaxMessageTypeLength + 1)))
            .BuildServiceProvider();
        var serializer = new MessengerMessageSerializer(provider.GetRequiredService<IMessageSerializer>());

        var exception = Assert.Throws<InvalidOperationException>(
            () => serializer.ToRow(Queues.Async, new Envelope(new OrderPlaced("A-1"), []), Now));

        Assert.Contains("shorter alias", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ToEnvelope_ReadsBackTheMessageAndItsSendableStamps()
    {
        var failed = new ErrorDetailsStamp("Orders.Down", "Down.", Queues.Async, new DateTimeOffset(Now));
        var row = _serializer.ToRow(Queues.Failed, new Envelope(new OrderPlaced("A-1"), [failed]), Now);

        var envelope = _serializer.ToEnvelope(row, out var exception);

        Assert.Null(exception);
        Assert.NotNull(envelope);
        Assert.Equal(new OrderPlaced("A-1"), envelope.Message);
        Assert.Equal(failed, envelope.Last<ErrorDetailsStamp>());
    }

    [Fact]
    public void ToEnvelope_OfARowThatCannotBeRead_ReturnsNullWithTheException()
    {
        var row = _serializer.ToRow(Queues.Async, new Envelope(new OrderPlaced("A-1"), []), Now);
        row.Headers = "not json";

        var envelope = _serializer.ToEnvelope(row, out var exception);

        Assert.Null(envelope);
        Assert.IsType<JsonException>(exception, exactMatch: false);
    }

    [Fact]
    public void ToStoredMessage_UsesTheRowIdAndUtcCreationTime()
    {
        var row = _serializer.ToRow(Queues.Failed, new Envelope(new OrderPlaced("A-1"), []), Now);
        row.Id = 42;
        row.CreatedAt = DateTime.SpecifyKind(Now, DateTimeKind.Unspecified);

        var stored = _serializer.ToStoredMessage(row);

        Assert.Equal("42", stored.Id);
        Assert.Equal("order-placed", stored.MessageType);
        Assert.Equal(new OrderPlaced("A-1"), stored.Envelope?.Message);
        Assert.Equal(new DateTimeOffset(Now), stored.StoredAt);
        Assert.Equal(TimeSpan.Zero, stored.StoredAt.Offset);
    }

    [Fact]
    public void ToStoredMessage_OfARowThatCannotBeRead_HasNoEnvelope()
    {
        var row = _serializer.ToRow(Queues.Failed, new Envelope(new OrderPlaced("A-1"), []), Now);
        row.Headers = "not json";

        Assert.Null(_serializer.ToStoredMessage(row).Envelope);
    }

    public void Dispose() => _provider.Dispose();
}