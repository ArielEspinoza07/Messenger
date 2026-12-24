using System.Text.Json;

using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Messenger.Locking;
using ArielEspinoza.Messenger.Routing;
using ArielEspinoza.Messenger.Scheduling;

namespace ArielEspinoza.Messenger;

// The validated configuration built by MessengerBuilder.
internal sealed record MessengerConfiguration(
    IReadOnlyDictionary<Type, MessageRoute> Routes,
    IReadOnlyDictionary<QueueName, Type> Transports,
    QueueName? FailureQueue,
    IReadOnlyDictionary<Type, string> Aliases,
    IReadOnlyList<Type> DispatchMiddleware,
    IReadOnlyList<Type> HandleMiddleware,
    IReadOnlyDictionary<QueueName, WorkerOptions> Workers,
    JsonSerializerOptions JsonOptions,
    IReadOnlyList<ScheduleEntry> Schedule,
    IReadOnlyDictionary<Type, OverlapRule> Overlapping);