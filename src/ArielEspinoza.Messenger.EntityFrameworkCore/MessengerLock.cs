namespace ArielEspinoza.Messenger.EntityFrameworkCore;

// A lock held on a key until ExpiresAt, a UTC DateTime, unless its owner deletes it first.
internal sealed class MessengerLock
{
    public required string Key { get; set; }

    public Guid Owner { get; set; }

    public DateTime ExpiresAt { get; set; }
}