using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Messenger.Locking;
using ArielEspinoza.Results;

using Microsoft.Extensions.DependencyInjection;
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
    // A message declared WithoutOverlapping is handled under its lock, taken before any middleware runs.
    public async Task<HandlingOutcome> HandleAsync(Envelope envelope, CancellationToken ct)
    {
        if (!configuration.Overlapping.TryGetValue(envelope.Message.GetType(), out var rule))
            return await RunPipelineAsync(envelope, ct);

        string key;
        IMessageLock? acquired;
        try
        {
            key = rule.LockKey(envelope.Message);
            acquired = await services.GetRequiredService<IMessageLockStore>().TryAcquireAsync(key, rule.LockFor, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogLockFailed(ex, rule.MessageType.Name);
            return new HandlingOutcome(
                Error.Failure(
                    MessengerErrorCodes.UnhandledException,
                    $"The lock of '{rule.MessageType.Name}' could not be acquired: {ex.Message}"),
                []);
        }

        if (acquired is null)
        {
            return new HandlingOutcome(
                Error.Conflict(
                    MessengerErrorCodes.Overlapping,
                    $"Another '{rule.MessageType.Name}' with the lock key '{key}' is being handled."),
                []);
        }

        try
        {
            return await RunPipelineAsync(envelope, ct);
        }
        finally
        {
            await ReleaseAsync(acquired, rule);
        }
    }

    // Released even when stopping. A lock that expired meanwhile means the handling may have overlapped another.
    private async Task ReleaseAsync(IMessageLock acquired, OverlapRule rule)
    {
        try
        {
            if (!await acquired.ReleaseAsync(CancellationToken.None))
                LogLockExpired(acquired.Key, rule.LockFor);
        }
        catch (Exception ex)
        {
            LogReleaseFailed(ex, acquired.Key);
        }
    }

    private async Task<HandlingOutcome> RunPipelineAsync(Envelope envelope, CancellationToken ct)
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

    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "The lock of '{Message}' could not be acquired.")]
    private partial void LogLockFailed(Exception exception, string message);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "The lock of '{Key}' expired after {LockFor} while its message was handled; another message with the same key may have run at the same time. Raise LockFor.")]
    private partial void LogLockExpired(string key, TimeSpan lockFor);

    [LoggerMessage(EventId = 5, Level = LogLevel.Error, Message = "The lock of '{Key}' could not be released; it holds until it expires.")]
    private partial void LogReleaseFailed(Exception exception, string key);
}