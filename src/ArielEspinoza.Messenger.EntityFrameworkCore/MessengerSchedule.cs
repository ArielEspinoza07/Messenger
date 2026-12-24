namespace ArielEspinoza.Messenger.EntityFrameworkCore;

// The last occurrence a schedule entry ran, as a UTC DateTime.
internal sealed class MessengerSchedule
{
    public required string Name { get; set; }

    public DateTime LastRunAt { get; set; }
}