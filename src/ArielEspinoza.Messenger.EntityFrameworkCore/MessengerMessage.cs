namespace ArielEspinoza.Messenger.EntityFrameworkCore;

// A message waiting in a queue. Times are UTC DateTime, which every provider can compare and sort.
internal sealed class MessengerMessage
{
    public long Id { get; set; }

    public required string QueueName { get; set; }

    public required byte[] Body { get; set; }

    public required string Headers { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime AvailableAt { get; set; }

    public DateTime? LockedUntil { get; set; }
}