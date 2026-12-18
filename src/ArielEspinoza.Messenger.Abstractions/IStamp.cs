namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>Metadata attached to a message in its <see cref="Envelope"/>.</summary>
/// <remarks>Stamps stay in the current process unless they implement <see cref="ISendableStamp"/>.</remarks>
public interface IStamp;

/// <summary>A stamp that travels with the message through a transport, so it must be serializable.</summary>
public interface ISendableStamp : IStamp;