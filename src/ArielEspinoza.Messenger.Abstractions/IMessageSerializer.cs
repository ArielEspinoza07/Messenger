namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>Converts envelopes to a form a transport can store, and back.</summary>
/// <remarks>Only stamps that implement <see cref="ISendableStamp"/> are serialized.</remarks>
public interface IMessageSerializer
{
    /// <summary>Serializes an envelope.</summary>
    /// <param name="envelope">The envelope to serialize.</param>
    /// <returns>The message body and the headers, including the message type and the sendable stamps.</returns>
    SerializedEnvelope Serialize(Envelope envelope);

    /// <summary>Rebuilds an envelope.</summary>
    /// <param name="serialized">The body and headers produced by <see cref="Serialize"/>.</param>
    /// <returns>The envelope with its message and sendable stamps.</returns>
    Envelope Deserialize(SerializedEnvelope serialized);
}

/// <summary>A serialized envelope: the message body and the headers that describe it.</summary>
/// <param name="Body">The serialized message.</param>
/// <param name="Headers">The message type, the sendable stamps and other metadata.</param>
public sealed record SerializedEnvelope(ReadOnlyMemory<byte> Body, IReadOnlyDictionary<string, string> Headers);