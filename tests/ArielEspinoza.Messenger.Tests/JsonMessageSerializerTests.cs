using System.Text;
using System.Text.Json;

using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Messenger.Serialization;
using ArielEspinoza.Messenger.Tests.Support;

using Microsoft.Extensions.DependencyInjection;

namespace ArielEspinoza.Messenger.Tests;

public sealed class JsonMessageSerializerTests
{
    public sealed record OrderCreated(Guid OrderId, decimal Total);

    public sealed record SendableMarker(string Value) : ISendableStamp;

    public enum Priority { Low, High }

    public sealed record PrioritizedJob(Priority Priority);

    public sealed record OrderNumber(string Value);

    public sealed record NumberedOrder(OrderNumber Number);

    // Writes an OrderNumber as a plain string.
    public sealed class OrderNumberConverter : System.Text.Json.Serialization.JsonConverter<OrderNumber>
    {
        public override OrderNumber Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            new(reader.GetString()!);

        public override void Write(Utf8JsonWriter writer, OrderNumber value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.Value);
    }

    private static IMessageSerializer Serializer(Action<MessengerBuilder>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddMessenger(m => configure?.Invoke(m));
        return services.BuildServiceProvider().GetRequiredService<IMessageSerializer>();
    }

    [Fact]
    public void ConfigureJson_AppliesConvertersBothWays()
    {
        var serializer = Serializer(m => m
            .ConfigureJson(json => json.Converters.Add(new OrderNumberConverter()))
            .ConfigureJson(json => json.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter())));
        var message = new NumberedOrder(new OrderNumber("A-1"));

        var serialized = serializer.Serialize(new Envelope(message));

        Assert.Equal("""{"number":"A-1"}""", Encoding.UTF8.GetString(serialized.Body.Span));
        Assert.Equal(message, serializer.Deserialize(serialized).Message);
        Assert.Equal(
            """{"priority":"High"}""",
            Encoding.UTF8.GetString(serializer.Serialize(new Envelope(new PrioritizedJob(Priority.High))).Body.Span));
    }

    [Fact]
    public void ConfigureJson_CannotChangeTheOptionsAfterAddMessenger()
    {
        JsonSerializerOptions? captured = null;
        var serializer = Serializer(m => m.ConfigureJson(json => captured = json));

        captured!.Converters.Add(new OrderNumberConverter());

        Assert.Equal(
            """{"number":{"value":"A-1"}}""",
            Encoding.UTF8.GetString(serializer.Serialize(new Envelope(new NumberedOrder(new OrderNumber("A-1")))).Body.Span));
    }

    [Fact]
    public void RoundTrip_RebuildsTheMessage()
    {
        var serializer = Serializer();
        var message = new OrderCreated(Guid.NewGuid(), 12.5m);

        var envelope = serializer.Deserialize(serializer.Serialize(new Envelope(message)));

        Assert.Equal(message, envelope.Message);
    }

    [Fact]
    public void Serialize_WritesCamelCaseJsonAndTheHeaders()
    {
        var serializer = Serializer();

        var serialized = serializer.Serialize(new Envelope(new OrderCreated(Guid.Empty, 3m)));

        Assert.Equal("""{"orderId":"00000000-0000-0000-0000-000000000000","total":3}""", Encoding.UTF8.GetString(serialized.Body.Span));
        Assert.Equal(
            $"{typeof(OrderCreated).FullName}, {typeof(OrderCreated).Assembly.GetName().Name}",
            serialized.Headers["type"]);
        Assert.Equal("application/json", serialized.Headers["content-type"]);
        Assert.False(serialized.Headers.ContainsKey("stamps"));
    }

    [Fact]
    public void Serialize_WithAnAlias_UsesTheAliasAsTheType()
    {
        var serializer = Serializer(m => m.Message<OrderCreated>("orders.created"));
        var message = new OrderCreated(Guid.NewGuid(), 1m);

        var serialized = serializer.Serialize(new Envelope(message));

        Assert.Equal("orders.created", serialized.Headers["type"]);
        Assert.Equal(message, serializer.Deserialize(serialized).Message);
    }

    [Fact]
    public void Deserialize_AFullTypeName_WorksEvenWhenTheTypeHasAnAlias()
    {
        var withoutAlias = Serializer();
        var withAlias = Serializer(m => m.Message<OrderCreated>("orders.created"));
        var message = new OrderCreated(Guid.NewGuid(), 1m);

        var envelope = withAlias.Deserialize(withoutAlias.Serialize(new Envelope(message)));

        Assert.Equal(message, envelope.Message);
    }

    [Fact]
    public void RoundTrip_KeepsOnlySendableStampsInOrder()
    {
        var serializer = Serializer();
        var envelope = new Envelope(
            new OrderCreated(Guid.NewGuid(), 1m),
            new HandledStamp("First"),
            new DelayStamp(TimeSpan.FromSeconds(5)),
            new RedeliveryStamp(2),
            new SendableMarker("custom"),
            new HandledStamp("Second"),
            new ErrorDetailsStamp("Code", "Description", new QueueName("async"), new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.FromHours(-6))),
            new ScheduledStamp("purge-old", new DateTimeOffset(2026, 1, 1, 3, 0, 0, TimeSpan.FromHours(-6))));

        var rebuilt = serializer.Deserialize(serializer.Serialize(envelope));

        Assert.Equal<IStamp>(
            [
                new HandledStamp("First"),
                new RedeliveryStamp(2),
                new SendableMarker("custom"),
                new HandledStamp("Second"),
                new ErrorDetailsStamp("Code", "Description", new QueueName("async"), new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.FromHours(-6))),
                new ScheduledStamp("purge-old", new DateTimeOffset(2026, 1, 1, 3, 0, 0, TimeSpan.FromHours(-6))),
            ],
            rebuilt.Stamps);
    }

    [Fact]
    public void Deserialize_WithoutATypeHeader_Throws()
    {
        var serializer = Serializer();

        var exception = Assert.Throws<InvalidOperationException>(
            () => serializer.Deserialize(new SerializedEnvelope("{}"u8.ToArray(), new Dictionary<string, string>())));

        Assert.Equal("The serialized message has no 'type' header.", exception.Message);
    }

    [Fact]
    public void Deserialize_AnUnknownType_ThrowsAndSuggestsAnAlias()
    {
        var serializer = Serializer();
        var headers = new Dictionary<string, string> { ["type"] = "MyApp.Removed.OrderCreated, MyApp" };

        var exception = Assert.Throws<InvalidOperationException>(
            () => serializer.Deserialize(new SerializedEnvelope("{}"u8.ToArray(), headers)));

        Assert.Contains("register an alias with Message<T>(alias)", exception.Message);
    }

    [Fact]
    public void Deserialize_AStampHeaderWithATypeThatIsNotAStamp_Throws()
    {
        var serializer = Serializer();
        var serialized = serializer.Serialize(new Envelope(new OrderCreated(Guid.NewGuid(), 1m)));
        var notAStamp = $"{typeof(OrderCreated).FullName}, {typeof(OrderCreated).Assembly.GetName().Name}";
        var headers = new Dictionary<string, string>(serialized.Headers)
        {
            ["stamps"] = JsonSerializer.Serialize(new[] { new { type = notAStamp, data = new { } } }),
        };

        var exception = Assert.Throws<InvalidOperationException>(() => serializer.Deserialize(serialized with { Headers = headers }));

        Assert.Contains("is not a sendable stamp", exception.Message);
    }

    [Fact]
    public void Deserialize_AnAbstractType_Throws()
    {
        var serializer = Serializer();
        var headers = new Dictionary<string, string>
        {
            ["type"] = $"{typeof(BaseCommand).FullName}, {typeof(BaseCommand).Assembly.GetName().Name}",
        };

        Assert.Throws<InvalidOperationException>(() => serializer.Deserialize(new SerializedEnvelope("{}"u8.ToArray(), headers)));
    }

    [Fact]
    public void ACustomSerializerRegisteredFirst_IsKept()
    {
        var services = new ServiceCollection();
        var custom = new CustomSerializer();
        services.AddSingleton<IMessageSerializer>(custom);

        services.AddMessenger(_ => { });

        Assert.Same(custom, services.BuildServiceProvider().GetRequiredService<IMessageSerializer>());
    }

    private sealed class CustomSerializer : IMessageSerializer
    {
        public SerializedEnvelope Serialize(Envelope envelope) => throw new NotSupportedException();

        public Envelope Deserialize(SerializedEnvelope serialized) => throw new NotSupportedException();
    }
}