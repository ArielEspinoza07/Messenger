using System.Text.Json;

using ArielEspinoza.Messenger.Abstractions;

namespace ArielEspinoza.Messenger.Serialization;

// The default serializer: System.Text.Json for the message and its sendable stamps.
internal sealed class JsonMessageSerializer(MessengerConfiguration configuration) : IMessageSerializer
{
    public const string TypeHeader = "type";
    public const string StampsHeader = "stamps";
    public const string ContentTypeHeader = "content-type";
    public const string ContentType = "application/json";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    private readonly Dictionary<string, Type> _typesByAlias = configuration.Aliases.ToDictionary(a => a.Value, a => a.Key);

    public SerializedEnvelope Serialize(Envelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        var messageType = envelope.Message.GetType();
        var headers = new Dictionary<string, string>
        {
            [TypeHeader] = configuration.Aliases.TryGetValue(messageType, out var alias) ? alias : TypeName(messageType),
            [ContentTypeHeader] = ContentType,
        };

        var stamps = envelope.All<ISendableStamp>()
            .Select(s => new SerializedStamp(TypeName(s.GetType()), JsonSerializer.SerializeToElement(s, s.GetType(), Options)))
            .ToList();
        if (stamps.Count > 0)
            headers[StampsHeader] = JsonSerializer.Serialize(stamps, Options);

        return new SerializedEnvelope(JsonSerializer.SerializeToUtf8Bytes(envelope.Message, messageType, Options), headers);
    }

    public Envelope Deserialize(SerializedEnvelope serialized)
    {
        ArgumentNullException.ThrowIfNull(serialized);

        if (!serialized.Headers.TryGetValue(TypeHeader, out var typeName))
            throw new InvalidOperationException($"The serialized message has no '{TypeHeader}' header.");

        var messageType = _typesByAlias.TryGetValue(typeName, out var aliased) ? aliased : ResolveType(typeName);
        if (!messageType.IsClass || messageType.IsAbstract)
            throw new InvalidOperationException($"Message type '{typeName}' is not a concrete class.");

        var message = JsonSerializer.Deserialize(serialized.Body.Span, messageType, Options)
            ?? throw new InvalidOperationException($"The body of '{typeName}' is null.");

        var stamps = serialized.Headers.TryGetValue(StampsHeader, out var stampsJson)
            ? DeserializeStamps(stampsJson)
            : [];

        return new Envelope(message, stamps);
    }

    // Assembly-qualified without version, so Type.GetType can load the assembly and a new version still matches.
    private static string TypeName(Type type) => $"{type.FullName}, {type.Assembly.GetName().Name}";

    private static Type ResolveType(string typeName) =>
        Type.GetType(typeName, throwOnError: false)
        ?? throw new InvalidOperationException(
            $"Type '{typeName}' was not found. If the class was renamed or moved, register an alias with Message<T>(alias).");

    // Only sendable stamps are rebuilt, so the header cannot make the worker create arbitrary types.
    private static List<IStamp> DeserializeStamps(string json)
    {
        var serializedStamps = JsonSerializer.Deserialize<List<SerializedStamp>>(json, Options) ?? [];

        return serializedStamps.Select(s =>
        {
            var stampType = ResolveType(s.Type);
            if (!typeof(ISendableStamp).IsAssignableFrom(stampType))
                throw new InvalidOperationException($"Type '{s.Type}' is not a sendable stamp.");

            return (IStamp)(s.Data.Deserialize(stampType, Options)
                ?? throw new InvalidOperationException($"Stamp '{s.Type}' is null."));
        }).ToList();
    }

    private sealed record SerializedStamp(string Type, JsonElement Data);
}