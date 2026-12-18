using System.Collections.Concurrent;

using ArielEspinoza.Results;

namespace ArielEspinoza.Messenger.Routing;

// Resolves the route of a message type; the most specific rule wins: exact type, base classes, then interfaces.
internal sealed class MessageRouter(MessengerConfiguration configuration)
{
    private readonly ConcurrentDictionary<Type, Result<MessageRoute>> _resolved = new();

    public Result<MessageRoute> Resolve(Type messageType) => _resolved.GetOrAdd(messageType, Find);

    private Result<MessageRoute> Find(Type messageType)
    {
        var routes = configuration.Routes;

        for (var type = messageType; type is not null && type != typeof(object); type = type.BaseType)
        {
            if (routes.TryGetValue(type, out var route))
                return route;
        }

        var routed = messageType.GetInterfaces().Where(routes.ContainsKey).ToList();

        // A derived interface is more specific than the interfaces it extends.
        var mostSpecific = routed.Where(i => !routed.Any(other => other != i && i.IsAssignableFrom(other))).ToList();
        var destinations = mostSpecific.Select(i => routes[i]).Distinct().ToList();

        return destinations.Count switch
        {
            0 => MessageRoute.Sync,
            1 => destinations[0],
            _ => Error.Failure(
                MessengerErrorCodes.AmbiguousRoute,
                $"'{messageType.Name}' matches routes with different destinations through "
                + $"{string.Join(", ", mostSpecific.Select(i => $"'{i.Name}'"))}. Route '{messageType.Name}' itself to choose one."),
        };
    }
}