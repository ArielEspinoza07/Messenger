using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Results;

using Microsoft.Extensions.Logging;

namespace ArielEspinoza.Messenger.Handling;

// The result of handling a message, with the handlers that finished it in this run.
internal sealed record HandlingOutcome(Result Result, IReadOnlyList<string> HandledBy);

// Scoped: runs the handle middleware and the handlers of a message, for the bus (sync routes) and the worker.
internal sealed partial class MessageHandling(
    IServiceProvider services,
    MessengerConfiguration configuration,
    MessageContext context,
    ILogger<MessageHandling> logger)
{
    public async Task<HandlingOutcome> HandleAsync(Envelope envelope, CancellationToken ct)
    {
        var handledBy = new List<string>();
        var previous = context.Current;
        context.Current = envelope;

        try
        {
            var pipeline = MiddlewarePipeline.Build(
                services,
                configuration.HandleMiddleware,
                (current, token) => RunHandlersAsync(current, handledBy, token));

            var result = await pipeline(envelope, ct);
            return new HandlingOutcome(result, handledBy);
        }
        finally
        {
            context.Current = previous;
        }
    }

    // One handler at a time: handlers share scoped services, such as a DbContext, that do not support concurrent use.
    // A failing handler does not stop the others; handlers that already finished on a previous run are skipped.
    private async Task<Result> RunHandlersAsync(Envelope envelope, List<string> handledBy, CancellationToken ct)
    {
        var messageType = envelope.Message.GetType();
        var handlers = HandlerInvoker.For(messageType).GetHandlers(services, envelope.Message);

        if (handlers.Count == 0)
            return Error.Failure(
                MessengerErrorCodes.NoHandler,
                $"'{messageType.Name}' has no handler. Register one, or route the message to a queue.");

        var alreadyHandled = envelope.All<HandledStamp>().Select(s => s.HandlerName).ToHashSet();
        var results = new List<Result>();

        foreach (var handler in handlers.Where(h => !alreadyHandled.Contains(h.Name)))
        {
            var result = await RunHandlerAsync(handler, messageType, ct);
            if (result.IsSuccess)
                handledBy.Add(handler.Name);

            results.Add(result);
        }

        return ResultCombiner.Combine(results);
    }

    private async Task<Result> RunHandlerAsync(HandlerCall handler, Type messageType, CancellationToken ct)
    {
        try
        {
            return await handler.HandleAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogHandlerException(ex, handler.Name, messageType.Name);
            return Error.Failure(
                MessengerErrorCodes.UnhandledException,
                $"Handler '{handler.Name}' threw {ex.GetType().FullName} for '{messageType.Name}': {ex.Message}");
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Handler '{Handler}' threw an exception for '{Message}'.")]
    private partial void LogHandlerException(Exception exception, string handler, string message);
}