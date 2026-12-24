using System.Globalization;
using System.Text.Json;

using ArielEspinoza.Messenger.Abstractions;

namespace ArielEspinoza.Messenger.EntityFrameworkCore;

// Converts envelopes to rows of the messages table and back.
internal sealed class MessengerMessageSerializer(IMessageSerializer serializer)
{
    private const string TypeHeader = "type";

    public MessengerMessage ToRow(QueueName queue, Envelope envelope, DateTime now)
    {
        var serialized = serializer.Serialize(envelope);
        var messageType = serialized.Headers.TryGetValue(TypeHeader, out var type) ? type : envelope.Message.GetType().Name;
        if (messageType.Length > MessengerModelBuilderExtensions.MaxMessageTypeLength)
            throw new InvalidOperationException(
                $"The type name of '{envelope.Message.GetType().Name}' is longer than {MessengerModelBuilderExtensions.MaxMessageTypeLength} "
                + "characters; give the message a shorter alias with Message<T>(alias).");

        return new MessengerMessage
        {
            QueueName = queue.Value,
            Body = serialized.Body.ToArray(),
            MessageType = messageType,
            Headers = JsonSerializer.Serialize(serialized.Headers),
            ErrorCode = Truncate(envelope.Last<ErrorDetailsStamp>()?.Code, MessengerModelBuilderExtensions.MaxErrorCodeLength),
            CreatedAt = now,
            AvailableAt = now + (envelope.Last<DelayStamp>()?.Delay ?? TimeSpan.Zero),
        };
    }

    // Null, with the exception, when the row cannot be deserialized.
    public Envelope? ToEnvelope(MessengerMessage row, out Exception? exception)
    {
        try
        {
            var headers = JsonSerializer.Deserialize<Dictionary<string, string>>(row.Headers) ?? [];
            exception = null;
            return serializer.Deserialize(new SerializedEnvelope(row.Body, headers));
        }
        catch (Exception ex)
        {
            exception = ex;
            return null;
        }
    }

    public StoredMessage ToStoredMessage(MessengerMessage row) => new(
        row.Id.ToString(CultureInfo.InvariantCulture),
        row.MessageType,
        ToEnvelope(row, out _),
        new DateTimeOffset(DateTime.SpecifyKind(row.CreatedAt, DateTimeKind.Utc)));

    private static string? Truncate(string? value, int length) =>
        value is { Length: var l } && l > length ? value[..length] : value;
}