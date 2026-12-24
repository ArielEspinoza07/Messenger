using System.Globalization;

using ArielEspinoza.Messenger.Abstractions;

namespace ArielEspinoza.Messenger.Locking;

// A message type declared with WithoutOverlapping. Name is the type's alias or full name; with a key, each key has a
// lock of its own.
internal sealed record OverlapRule(
    Type MessageType,
    string Name,
    Func<object, object?>? Key,
    TimeSpan LockFor,
    WhenLocked WhenLocked,
    TimeSpan DelayWhenLocked)
{
    public string LockKey(object message)
    {
        if (Key is null)
            return Name;

        var key = Convert.ToString(Key(message), CultureInfo.InvariantCulture);
        if (string.IsNullOrEmpty(key))
            throw new InvalidOperationException(
                $"The lock key of a '{MessageType.Name}' is empty; WithoutOverlapping needs a key for every message.");

        return $"{Name}:{key}";
    }
}