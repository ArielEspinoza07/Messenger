using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Results;

namespace ArielEspinoza.Messenger.Tests.Support;

// Records what handlers and middleware did, in order.
public sealed class CallLog
{
    public List<string> Entries { get; } = [];
}

public sealed record Ping(string Text);

public sealed record Routed;

public sealed record Unhandled;

public sealed record ValidationFailure;

public sealed record Throwing;

public sealed record Nested;

public sealed class FirstPingHandler(CallLog log) : IMessageHandler<Ping>
{
    public Task<Result> HandleAsync(Ping message, CancellationToken ct)
    {
        log.Entries.Add($"First:{message.Text}");
        return Task.FromResult(Result.Success());
    }
}

public sealed class FailingPingHandler(CallLog log) : IMessageHandler<Ping>
{
    public Task<Result> HandleAsync(Ping message, CancellationToken ct)
    {
        log.Entries.Add("Failing");
        return Task.FromResult<Result>(Error.Conflict("Ping.Conflict", "Conflict."));
    }
}

public sealed class LastPingHandler(CallLog log) : IMessageHandler<Ping>
{
    public Task<Result> HandleAsync(Ping message, CancellationToken ct)
    {
        log.Entries.Add("Last");
        return Task.FromResult(Result.Success());
    }
}

public sealed class RoutedHandler(CallLog log) : IMessageHandler<Routed>
{
    public Task<Result> HandleAsync(Routed message, CancellationToken ct)
    {
        log.Entries.Add("Routed");
        return Task.FromResult(Result.Success());
    }
}

public sealed class FirstValidationHandler : IMessageHandler<ValidationFailure>
{
    public Task<Result> HandleAsync(ValidationFailure message, CancellationToken ct) =>
        Task.FromResult<Result>(Error.Validation("First.Invalid", "First is invalid."));
}

public sealed class SecondValidationHandler : IMessageHandler<ValidationFailure>
{
    public Task<Result> HandleAsync(ValidationFailure message, CancellationToken ct) =>
        Task.FromResult<Result>(Error.Validation("Second.Invalid", "Second is invalid."));
}

public sealed class ThrowingHandler : IMessageHandler<Throwing>
{
    public Task<Result> HandleAsync(Throwing message, CancellationToken ct) =>
        throw new InvalidOperationException("Boom.");
}

public sealed class CancelingHandler : IMessageHandler<Throwing>
{
    public Task<Result> HandleAsync(Throwing message, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(Result.Success());
    }
}

// Records the current message of the context before and after dispatching a nested message.
public sealed class NestedHandler(CallLog log, IMessageContext context, IMessageBus bus) : IMessageHandler<Nested>
{
    public async Task<Result> HandleAsync(Nested message, CancellationToken ct)
    {
        log.Entries.Add($"Nested:{context.Current?.Message.GetType().Name}");
        var result = await bus.DispatchAsync(new Ping("inner"), ct);
        log.Entries.Add($"Nested:{context.Current?.Message.GetType().Name}");
        return result;
    }
}

public sealed class ContextPingHandler(CallLog log, IMessageContext context) : IMessageHandler<Ping>
{
    public Task<Result> HandleAsync(Ping message, CancellationToken ct)
    {
        log.Entries.Add($"Context:{context.Current?.Message.GetType().Name}");
        return Task.FromResult(Result.Success());
    }
}

public sealed class OuterMiddleware(CallLog log) : IMessageMiddleware
{
    public async Task<Result> InvokeAsync(Envelope envelope, MessagePipelineNext nextStep, CancellationToken ct)
    {
        log.Entries.Add("Outer:Before");
        var result = await nextStep(envelope, ct);
        log.Entries.Add("Outer:After");
        return result;
    }
}

public sealed class InnerMiddleware(CallLog log) : IMessageMiddleware
{
    public async Task<Result> InvokeAsync(Envelope envelope, MessagePipelineNext nextStep, CancellationToken ct)
    {
        log.Entries.Add("Inner:Before");
        var result = await nextStep(envelope, ct);
        log.Entries.Add("Inner:After");
        return result;
    }
}

public sealed class StoppingMiddleware(CallLog log) : IMessageMiddleware
{
    public Task<Result> InvokeAsync(Envelope envelope, MessagePipelineNext nextStep, CancellationToken ct)
    {
        log.Entries.Add("Stopping");
        return Task.FromResult<Result>(Error.Validation("Stopped", "Stopped by middleware."));
    }
}

public sealed record MarkerStamp(string Value) : IStamp;

public sealed class StampingMiddleware : IMessageMiddleware
{
    public Task<Result> InvokeAsync(Envelope envelope, MessagePipelineNext nextStep, CancellationToken ct) =>
        nextStep(envelope.With(new MarkerStamp("from-middleware")), ct);
}

internal sealed class ThrowingTransport : IMessageSender
{
    public Task SendAsync(QueueName queue, Envelope envelope, CancellationToken ct) =>
        throw new InvalidOperationException("Broker down.");
}