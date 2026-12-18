using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Messenger.Handling;
using ArielEspinoza.Messenger.Routing;
using ArielEspinoza.Results;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ArielEspinoza.Messenger;

// Scoped: runs the dispatch middleware, then handles an unrouted message or sends a routed one to its queue.
internal sealed partial class MessageBus(
    IServiceProvider services,
    MessengerConfiguration configuration,
    MessageRouter router,
    MessageHandling handling,
    ILogger<MessageBus> logger) : IMessageBus
{
    public Task<Result> DispatchAsync(object message, CancellationToken ct = default) => DispatchAsync(message, [], ct);

    public Task<Result> DispatchAsync(object message, IEnumerable<IStamp> stamps, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(stamps);

        var envelope = new Envelope(message, stamps);
        var pipeline = MiddlewarePipeline.Build(services, configuration.DispatchMiddleware, RouteAsync);

        return pipeline(envelope, ct);
    }

    private async Task<Result> RouteAsync(Envelope envelope, CancellationToken ct)
    {
        var route = router.Resolve(envelope.Message.GetType());
        if (route.IsFailure)
            return route.Error;

        if (route.Value.Queue is not { } queue)
            return (await handling.HandleAsync(envelope, ct)).Result;

        return await SendAsync(queue, envelope, ct);
    }

    private async Task<Result> SendAsync(QueueName queue, Envelope envelope, CancellationToken ct)
    {
        var messageName = envelope.Message.GetType().Name;
        var sender = (IMessageSender)services.GetRequiredService(configuration.Transports[queue]);

        try
        {
            await sender.SendAsync(queue, envelope, ct);
            return Result.Success();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogSendFailed(ex, messageName, queue.Value);
            return Error.Failure(
                MessengerErrorCodes.SendFailed,
                $"Sending '{messageName}' to queue '{queue}' failed; see the logs for the cause.");
        }
    }

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "Sending '{Message}' to queue '{Queue}' failed.")]
    private partial void LogSendFailed(Exception exception, string message, string queue);
}