using System.Globalization;
using System.Reflection;
using System.Text.Json;

using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Messenger.Locking;
using ArielEspinoza.Messenger.Routing;
using ArielEspinoza.Messenger.Scheduling;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ArielEspinoza.Messenger;

/// <summary>Configures Messenger: handlers, transports and their queues, routes, aliases and middleware.</summary>
/// <remarks>The configuration is validated when <c>AddMessenger</c> finishes; an invalid one throws there.</remarks>
public sealed class MessengerBuilder
{
    private readonly Dictionary<Type, MessageRoute> _routes = [];
    private readonly Dictionary<QueueName, Type> _transports = [];
    private readonly Dictionary<Type, string> _aliases = [];
    private readonly List<Type> _dispatchMiddleware = [];
    private readonly List<Type> _handleMiddleware = [];
    private readonly Dictionary<QueueName, WorkerOptions> _workers = [];
    private QueueName? _failureQueue;
    private readonly List<ScheduleEntryBuilder> _scheduleEntries = [];
    private TimeZoneInfo? _scheduleTimeZone;
    private readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);
    private readonly Dictionary<Type, (Func<object, object?>? Key, OverlapOptions Options)> _overlapping = [];

    // Declared with attributes on the messages; what is configured in code for the same type wins.
    private readonly Dictionary<Type, string> _declaredAliases = [];
    private readonly Dictionary<Type, MessageRoute> _declaredRoutes = [];
    private readonly Dictionary<Type, (Func<object, object?>? Key, OverlapOptions Options)> _declaredOverlapping = [];

    internal MessengerBuilder(IServiceCollection services) => Services = services;

    /// <summary>The service collection, for packages that extend the builder, such as transports.</summary>
    public IServiceCollection Services { get; }

    /// <summary>Starts the route of <typeparamref name="TMessage"/>, a message type, base class or interface.</summary>
    /// <typeparam name="TMessage">The type to route; the most specific route of a message wins.</typeparam>
    /// <returns>A builder to choose the destination.</returns>
    /// <exception cref="ArgumentException"><typeparamref name="TMessage"/> is <see cref="object"/>.</exception>
    public RouteBuilder Route<TMessage>()
        where TMessage : class
    {
        if (typeof(TMessage) == typeof(object))
            throw new ArgumentException("Route a message type, base class or interface, not object.", nameof(TMessage));

        return new RouteBuilder(this, typeof(TMessage));
    }

    /// <summary>
    /// Registers the queues of a transport. The transport package registers <typeparamref name="TTransport"/> in the
    /// service collection with the lifetime it needs; this method only maps the queues to it.
    /// </summary>
    /// <typeparam name="TTransport">The transport; it also implements <see cref="IMessageReceiver"/> to be consumed.</typeparam>
    /// <param name="queues">The queues the transport holds.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="queues"/> or one of them is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="queues"/> is empty.</exception>
    /// <exception cref="InvalidOperationException">A queue is already registered on a transport.</exception>
    public MessengerBuilder AddTransport<TTransport>(params QueueName[] queues)
        where TTransport : class, IMessageSender
    {
        ArgumentNullException.ThrowIfNull(queues);
        if (queues.Length == 0)
            throw new ArgumentException("A transport needs at least one queue.", nameof(queues));

        foreach (var queue in queues)
        {
            ArgumentNullException.ThrowIfNull(queue, nameof(queues));

            if (_transports.TryGetValue(queue, out var existing))
                throw new InvalidOperationException(
                    $"Queue '{queue}' is already registered on transport '{existing.Name}'.");

            _transports.Add(queue, typeof(TTransport));
        }

        return this;
    }

    /// <summary>
    /// Sets <see cref="QueueName.Failed"/> as the queue that receives messages that failed for good. Without a failure
    /// queue, they are dropped and logged.
    /// </summary>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="InvalidOperationException">A failure queue is already set.</exception>
    public MessengerBuilder FailureQueue() => FailureQueue(QueueName.Failed);

    /// <summary>Sets the queue that receives messages that failed for good.</summary>
    /// <param name="queue">A queue registered on a transport.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="queue"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">A failure queue is already set.</exception>
    public MessengerBuilder FailureQueue(QueueName queue)
    {
        ArgumentNullException.ThrowIfNull(queue);
        if (_failureQueue is not null)
            throw new InvalidOperationException($"The failure queue is already set to '{_failureQueue}'.");

        _failureQueue = queue;
        return this;
    }

    /// <summary>
    /// Sets the name that identifies <typeparamref name="TMessage"/> in serialized messages, instead of its full type
    /// name, so messages waiting in a queue survive renaming or moving the class.
    /// </summary>
    /// <typeparam name="TMessage">The message type.</typeparam>
    /// <param name="alias">A stable name, such as <c>orders.placed</c>.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="ArgumentException"><paramref name="alias"/> is empty.</exception>
    /// <exception cref="InvalidOperationException">The type already has an alias, or another type uses it.</exception>
    public MessengerBuilder Message<TMessage>(string alias)
        where TMessage : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(alias);

        if (_aliases.TryGetValue(typeof(TMessage), out var existing))
            throw new InvalidOperationException($"'{typeof(TMessage).Name}' already has the alias '{existing}'.");

        var owner = _aliases.FirstOrDefault(a => a.Value == alias).Key;
        if (owner is not null)
            throw new InvalidOperationException($"Alias '{alias}' is already used by '{owner.Name}'.");

        _aliases.Add(typeof(TMessage), alias);
        return this;
    }

    /// <summary>
    /// Configures the System.Text.Json options of the default serializer, which start from the web defaults (camelCase
    /// names), for example to add converters for strongly typed ids or value objects in messages. Each call adds to the
    /// previous ones.
    /// </summary>
    /// <param name="configure">Changes the options.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="configure"/> is <see langword="null"/>.</exception>
    public MessengerBuilder ConfigureJson(Action<JsonSerializerOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        configure(_jsonOptions);
        return this;
    }

    /// <summary>Registers a handler with a scoped lifetime under every <see cref="IMessageHandler{TMessage}"/> it implements.</summary>
    /// <typeparam name="THandler">A concrete handler class.</typeparam>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="ArgumentException"><typeparamref name="THandler"/> is abstract or implements no message handler.</exception>
    public MessengerBuilder AddHandler<THandler>()
        where THandler : class
    {
        var handlerType = typeof(THandler);
        if (handlerType.IsAbstract || handlerType.IsGenericTypeDefinition)
            throw new ArgumentException($"Handler '{handlerType.Name}' must be a concrete, non-generic class.", nameof(THandler));

        if (!AddHandlerInterfaces(handlerType))
            throw new ArgumentException($"'{handlerType.Name}' does not implement IMessageHandler<TMessage>.", nameof(THandler));

        return this;
    }

    /// <summary>
    /// Scans <paramref name="assemblies"/> for concrete, non-generic message handlers and registers them with a scoped
    /// lifetime. A handler registered twice still runs once.
    /// </summary>
    /// <param name="assemblies">The assemblies to scan; duplicates are ignored.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="assemblies"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="assemblies"/> is empty.</exception>
    public MessengerBuilder AddHandlersFromAssemblies(params Assembly[] assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        if (assemblies.Length == 0)
            throw new ArgumentException("At least one assembly must be provided to scan for handlers.", nameof(assemblies));

        var handlerTypes = assemblies
            .Distinct()
            .SelectMany(a => a.GetTypes())
            .Where(t => t is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false });

        foreach (var handlerType in handlerTypes)
            AddHandlerInterfaces(handlerType);

        return this;
    }

    /// <summary>
    /// Reads what the types of <paramref name="assemblies"/> declare about themselves with
    /// <see cref="AsMessageAttribute"/> and <see cref="WithoutOverlappingAttribute"/>: their alias, their route and
    /// whether they overlap. What is configured in code for the same type wins, whatever the order of the calls.
    /// </summary>
    /// <param name="assemblies">The assemblies that hold the messages.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="assemblies"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="assemblies"/> is empty.</exception>
    /// <exception cref="InvalidOperationException">
    /// An attribute declares nothing, an empty alias, an alias on an interface or abstract class, an invalid queue, a key
    /// that is not a public property, or an invalid duration.
    /// </exception>
    public MessengerBuilder AddMessagesFromAssemblies(params Assembly[] assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        if (assemblies.Length == 0)
            throw new ArgumentException("At least one assembly must be provided to scan for messages.", nameof(assemblies));

        var messageTypes = assemblies
            .Distinct()
            .SelectMany(a => a.GetTypes())
            .Where(t => !t.IsGenericTypeDefinition && (t.IsClass || t.IsInterface));

        foreach (var messageType in messageTypes)
        {
            if (messageType.GetCustomAttribute<AsMessageAttribute>() is { } message)
                DeclareMessage(messageType, message);

            if (messageType.GetCustomAttribute<WithoutOverlappingAttribute>() is { } overlapping)
                DeclareOverlapping(messageType, overlapping);
        }

        return this;
    }

    /// <summary>Adds middleware that runs once when a message is dispatched, before it is sent or handled.</summary>
    /// <typeparam name="TMiddleware">The middleware, registered with a scoped lifetime.</typeparam>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="InvalidOperationException">The middleware is already added as dispatch middleware.</exception>
    public MessengerBuilder UseDispatchMiddleware<TMiddleware>()
        where TMiddleware : class, IMessageMiddleware
        => AddMiddleware<TMiddleware>(_dispatchMiddleware, "dispatch");

    /// <summary>
    /// Adds middleware that runs once around the handlers: in the dispatch for an unrouted message, or in the worker
    /// for a routed one.
    /// </summary>
    /// <typeparam name="TMiddleware">The middleware, registered with a scoped lifetime.</typeparam>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="InvalidOperationException">The middleware is already added as handle middleware.</exception>
    public MessengerBuilder UseHandleMiddleware<TMiddleware>()
        where TMiddleware : class, IMessageMiddleware
        => AddMiddleware<TMiddleware>(_handleMiddleware, "handle");

    /// <summary>
    /// Adds a worker that consumes <see cref="QueueName.Async"/> in the background, in this process. See
    /// <see cref="AddWorker(QueueName, Action{WorkerOptions}?)"/>.
    /// </summary>
    /// <param name="configure">Sets concurrency and retries; the defaults apply without it.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="ArgumentException">The options set a maximum delay shorter than the initial delay.</exception>
    /// <exception cref="InvalidOperationException">The queue already has a worker.</exception>
    public MessengerBuilder AddWorker(Action<WorkerOptions>? configure = null) => AddWorker(QueueName.Async, configure);

    /// <summary>
    /// Adds a worker that consumes <paramref name="queue"/> in the background, in this process: a web application or a
    /// separate worker service.
    /// </summary>
    /// <param name="queue">A queue registered on a transport that can receive.</param>
    /// <param name="configure">Sets concurrency and retries; the defaults apply without it.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="queue"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The options set a maximum delay shorter than the initial delay.</exception>
    /// <exception cref="InvalidOperationException">The queue already has a worker.</exception>
    public MessengerBuilder AddWorker(QueueName queue, Action<WorkerOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(queue);
        if (_workers.ContainsKey(queue))
            throw new InvalidOperationException($"Queue '{queue}' already has a worker.");

        var options = new WorkerOptions();
        configure?.Invoke(options);
        if (options.MaxDelay < options.InitialDelay)
            throw new ArgumentException(
                $"The maximum delay ({options.MaxDelay}) of the worker of '{queue}' is shorter than its initial delay ({options.InitialDelay}).",
                nameof(configure));

        _workers.Add(queue, options);
        return this;
    }

    /// <summary>
    /// Keeps messages of <typeparamref name="TMessage"/> from being handled at the same time: while one is handled, the
    /// worker delays or discards the others, and a synchronous dispatch fails with <c>Messenger.Overlapping</c>.
    /// </summary>
    /// <typeparam name="TMessage">The exact message type.</typeparam>
    /// <param name="configure">Sets how long the lock holds and what happens to a locked message.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="InvalidOperationException"><typeparamref name="TMessage"/> is already declared.</exception>
    public MessengerBuilder WithoutOverlapping<TMessage>(Action<OverlapOptions>? configure = null)
        where TMessage : class
        => AddOverlapping(typeof(TMessage), key: null, configure);

    /// <summary>
    /// Keeps messages of <typeparamref name="TMessage"/> with the same key from being handled at the same time; messages
    /// with different keys are handled in parallel. See <see cref="WithoutOverlapping{TMessage}(Action{OverlapOptions}?)"/>.
    /// </summary>
    /// <typeparam name="TMessage">The exact message type.</typeparam>
    /// <param name="key">The key of a message, such as <c>m => m.CustomerId</c>, formatted with the invariant culture; never empty.</param>
    /// <param name="configure">Sets how long the lock holds and what happens to a locked message.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><typeparamref name="TMessage"/> is already declared.</exception>
    public MessengerBuilder WithoutOverlapping<TMessage>(Func<TMessage, object?> key, Action<OverlapOptions>? configure = null)
        where TMessage : class
    {
        ArgumentNullException.ThrowIfNull(key);
        return AddOverlapping(typeof(TMessage), message => key((TMessage)message), configure);
    }

    /// <summary>
    /// Adds recurring messages. Each call adds to the previous ones, so every module can add its own entries. The
    /// schedule runs in every process that configures it; each occurrence is sent once, even with several processes,
    /// as long as they share a persistent schedule store.
    /// </summary>
    /// <param name="configure">Adds the entries.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="configure"/> is <see langword="null"/>.</exception>
    public MessengerBuilder Schedule(Action<ScheduleBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        configure(new ScheduleBuilder(this));
        return this;
    }

    internal void SetScheduleTimeZone(TimeZoneInfo timeZone)
    {
        if (_scheduleTimeZone is not null)
            throw new InvalidOperationException($"The schedule's time zone is already set to '{_scheduleTimeZone.Id}'.");

        _scheduleTimeZone = timeZone;
    }

    internal ScheduleEntryBuilder AddScheduleEntry(ScheduleEntryBuilder entry)
    {
        _scheduleEntries.Add(entry);
        return entry;
    }

    internal MessengerBuilder AddRoute(Type messageType, MessageRoute route)
    {
        if (!_routes.TryAdd(messageType, route))
            throw new InvalidOperationException($"'{messageType.Name}' already has a route.");

        return this;
    }

    internal MessengerConfiguration Build()
    {
        var registered = string.Join(", ", _transports.Keys.Select(q => $"'{q}'"));
        string Unregistered(string usage, QueueName queue) =>
            $"{usage} targets queue '{queue}', which is not registered on any transport. "
            + (_transports.Count == 0 ? "No queue is registered." : $"Registered: {registered}.");

        var aliases = CodeOverDeclared(_aliases, _declaredAliases);
        var routes = CodeOverDeclared(_routes, _declaredRoutes);
        var overlapping = CodeOverDeclared(_overlapping, _declaredOverlapping);

        var sharedAlias = aliases.GroupBy(a => a.Value).FirstOrDefault(g => g.Count() > 1);
        if (sharedAlias is not null)
            throw new InvalidOperationException(
                $"Alias '{sharedAlias.Key}' is used by {string.Join(" and ", sharedAlias.Select(a => $"'{a.Key.Name}'").Order(StringComparer.Ordinal))}.");

        foreach (var (messageType, route) in routes)
        {
            if (route.Queue is { } queue && !_transports.ContainsKey(queue))
                throw new InvalidOperationException(Unregistered($"The route of '{messageType.Name}'", queue));
        }

        if (_failureQueue is not null && !_transports.ContainsKey(_failureQueue))
            throw new InvalidOperationException(Unregistered("The failure queue", _failureQueue));

        foreach (var queue in _workers.Keys)
        {
            if (!_transports.TryGetValue(queue, out var transportType))
                throw new InvalidOperationException(Unregistered("The worker", queue));

            if (!typeof(IMessageReceiver).IsAssignableFrom(transportType))
                throw new InvalidOperationException(
                    $"The worker of queue '{queue}' needs a transport that receives, but '{transportType.Name}' only sends.");

            if (queue == _failureQueue)
                throw new InvalidOperationException(
                    $"Queue '{queue}' is the failure queue; a worker on it would send its failures back to it forever.");
        }

        foreach (var transportType in _transports.Values.Distinct())
        {
            if (!Services.Any(d => !d.IsKeyedService && d.ServiceType == transportType))
                throw new InvalidOperationException(
                    $"Transport '{transportType.Name}' has queues but is not registered in the service collection.");
        }

        var schedule = BuildSchedule(aliases);

        return new MessengerConfiguration(
            routes,
            new Dictionary<QueueName, Type>(_transports),
            _failureQueue,
            aliases,
            [.. _dispatchMiddleware],
            [.. _handleMiddleware],
            new Dictionary<QueueName, WorkerOptions>(_workers),
            ReadOnlyJsonOptions(),
            schedule,
            BuildOverlapping(aliases, overlapping));
    }

    // A copy of what is declared with attributes, overwritten by what is configured in code for the same type.
    private static Dictionary<Type, T> CodeOverDeclared<T>(Dictionary<Type, T> code, Dictionary<Type, T> declared)
    {
        var merged = new Dictionary<Type, T>(declared);
        foreach (var (type, value) in code)
            merged[type] = value;

        return merged;
    }

    private void DeclareMessage(Type messageType, AsMessageAttribute message)
    {
        var declared = $"[AsMessage] on '{messageType.Name}'";
        if (message.Alias is null && message.Queue is null)
            throw new InvalidOperationException($"{declared} declares nothing: give it an alias, a queue or both.");

        if (message.Alias is not null)
        {
            if (string.IsNullOrWhiteSpace(message.Alias))
                throw new InvalidOperationException($"{declared} has an empty alias.");

            if (messageType.IsAbstract)
                throw new InvalidOperationException(
                    $"{declared} gives an alias to an interface or abstract class; an alias names a concrete message type.");

            _declaredAliases[messageType] = message.Alias;
        }

        if (message.Queue is not null)
        {
            QueueName queue;
            try
            {
                queue = new QueueName(message.Queue);
            }
            catch (ArgumentException exception)
            {
                throw new InvalidOperationException($"{declared} has an invalid queue. {exception.Message}", exception);
            }

            _declaredRoutes[messageType] = new MessageRoute(queue);
        }
    }

    private void DeclareOverlapping(Type messageType, WithoutOverlappingAttribute overlapping)
    {
        var declared = $"[WithoutOverlapping] on '{messageType.Name}'";
        if (messageType.IsAbstract)
            throw new InvalidOperationException(
                $"{declared} has no effect: an abstract class is never handled; declare it on the concrete message types.");

        Func<object, object?>? key = null;
        if (overlapping.Key is not null)
        {
            var property = messageType.GetProperty(overlapping.Key, BindingFlags.Public | BindingFlags.Instance);
            if (property?.GetMethod is null)
                throw new InvalidOperationException(
                    $"{declared} has the key '{overlapping.Key}', which is not a public property of the message.");

            key = property.GetValue;
        }

        var options = new OverlapOptions();
        try
        {
            options.WhenLocked = overlapping.WhenLocked;
            if (overlapping.LockFor is not null)
                options.LockFor = Duration(overlapping.LockFor, nameof(overlapping.LockFor));
            if (overlapping.DelayWhenLocked is not null)
                options.DelayWhenLocked = Duration(overlapping.DelayWhenLocked, nameof(overlapping.DelayWhenLocked));
        }
        catch (ArgumentOutOfRangeException exception)
        {
            throw new InvalidOperationException($"{declared} has an invalid value. {exception.Message}", exception);
        }

        _declaredOverlapping[messageType] = (key, options);

        TimeSpan Duration(string value, string name) =>
            value.Contains(':', StringComparison.Ordinal) && TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var duration)
                ? duration
                : throw new InvalidOperationException(
                    $"{declared} has the {name} '{value}', which is not a duration; write it as a TimeSpan, such as \"00:30:00\".");
    }

    private MessengerBuilder AddOverlapping(Type messageType, Func<object, object?>? key, Action<OverlapOptions>? configure)
    {
        if (_overlapping.ContainsKey(messageType))
            throw new InvalidOperationException($"'{messageType.Name}' is already declared WithoutOverlapping.");

        var options = new OverlapOptions();
        configure?.Invoke(options);

        _overlapping.Add(messageType, (key, options));
        return this;
    }

    // After every alias is known: the lock key starts with the alias, or the full name without one.
    private static Dictionary<Type, OverlapRule> BuildOverlapping(
        Dictionary<Type, string> aliases,
        Dictionary<Type, (Func<object, object?>? Key, OverlapOptions Options)> overlapping) =>
        overlapping.ToDictionary(
            o => o.Key,
            o => new OverlapRule(
                o.Key,
                aliases.TryGetValue(o.Key, out var alias) ? alias : o.Key.FullName ?? o.Key.Name,
                o.Value.Key,
                o.Value.Options.LockFor,
                o.Value.Options.WhenLocked,
                o.Value.Options.DelayWhenLocked));

    private List<ScheduleEntry> BuildSchedule(Dictionary<Type, string> aliases)
    {
        var entries = _scheduleEntries
            .Select(e => e.Build(_scheduleTimeZone ?? TimeZoneInfo.Utc, aliases))
            .ToList();

        var duplicate = entries.GroupBy(e => e.Name).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            throw new InvalidOperationException(
                $"{duplicate.Count()} schedule entries are named '{duplicate.Key}'; give them different names with Named(...).");

        return entries;
    }

    // A copy, so the options cannot change after AddMessenger. Read-only options also cache their metadata.
    private JsonSerializerOptions ReadOnlyJsonOptions()
    {
        var options = new JsonSerializerOptions(_jsonOptions);
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    private bool AddHandlerInterfaces(Type handlerType)
    {
        var handlerInterfaces = handlerType.GetInterfaces()
            .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IMessageHandler<>))
            .ToList();

        foreach (var handlerInterface in handlerInterfaces)
            Services.TryAddEnumerable(ServiceDescriptor.Scoped(handlerInterface, handlerType));

        return handlerInterfaces.Count > 0;
    }

    private MessengerBuilder AddMiddleware<TMiddleware>(List<Type> pipeline, string kind)
        where TMiddleware : class, IMessageMiddleware
    {
        if (pipeline.Contains(typeof(TMiddleware)))
            throw new InvalidOperationException($"'{typeof(TMiddleware).Name}' is already added as {kind} middleware.");

        Services.TryAddScoped<TMiddleware>();
        pipeline.Add(typeof(TMiddleware));
        return this;
    }
}