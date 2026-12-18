using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Results;

namespace ArielEspinoza.Messenger.Tests.Support;

public static class Queues
{
    public static readonly QueueName Async = new("async");
    public static readonly QueueName Failed = new("failed");
    public static readonly QueueName Other = new("other");
}

public interface IEvent;

public interface IDomainEvent : IEvent;

public interface IAuditable;

public sealed record PlainMessage;

public sealed record OrderPlaced : IDomainEvent;

public sealed record OrderPaid : IDomainEvent;

public sealed record AuditedEvent : IDomainEvent, IAuditable;

public abstract record BaseCommand;

public sealed record DerivedCommand : BaseCommand, IDomainEvent;

public sealed class OrderPlacedHandler : IMessageHandler<OrderPlaced>
{
    public Task<Result> HandleAsync(OrderPlaced message, CancellationToken ct) => Task.FromResult(Result.Success());
}

public sealed class OrderEventsHandler : IMessageHandler<OrderPlaced>, IMessageHandler<OrderPaid>
{
    public Task<Result> HandleAsync(OrderPlaced message, CancellationToken ct) => Task.FromResult(Result.Success());

    public Task<Result> HandleAsync(OrderPaid message, CancellationToken ct) => Task.FromResult(Result.Success());
}

public abstract class AbstractHandler : IMessageHandler<PlainMessage>
{
    public abstract Task<Result> HandleAsync(PlainMessage message, CancellationToken ct);
}

public sealed class SampleMiddleware : IMessageMiddleware
{
    public Task<Result> InvokeAsync(Envelope envelope, MessagePipelineNext nextStep, CancellationToken ct) => nextStep(envelope, ct);
}