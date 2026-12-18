using ArielEspinoza.Results;

namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>The next step of a middleware pipeline.</summary>
/// <param name="envelope">The envelope to pass on.</param>
/// <param name="ct">A token to cancel the operation.</param>
/// <returns>The result of the rest of the pipeline.</returns>
public delegate Task<Result> MessagePipelineNext(Envelope envelope, CancellationToken ct);

/// <summary>
/// Wraps the dispatch of a message, or the execution of its handlers, depending on where it is registered.
/// </summary>
/// <remarks>
/// Dispatch middleware runs once, when a message is dispatched, before it is sent or handled. Handle middleware runs
/// once around the handlers: in the dispatch for an unrouted message, or in the worker for a routed one. Middleware
/// runs in registration order, the first one outermost.
/// </remarks>
public interface IMessageMiddleware
{
    /// <summary>Runs the middleware.</summary>
    /// <param name="envelope">The envelope of the message.</param>
    /// <param name="nextStep">The rest of the pipeline; not calling it stops the message.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>The result of the pipeline, or of this middleware when it stops the message.</returns>
    Task<Result> InvokeAsync(Envelope envelope, MessagePipelineNext nextStep, CancellationToken ct);
}