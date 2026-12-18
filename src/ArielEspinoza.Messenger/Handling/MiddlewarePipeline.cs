using ArielEspinoza.Messenger.Abstractions;

using Microsoft.Extensions.DependencyInjection;

namespace ArielEspinoza.Messenger.Handling;

internal static class MiddlewarePipeline
{
    // The first middleware is the outermost one; the terminal step runs last.
    public static MessagePipelineNext Build(IServiceProvider services, IReadOnlyList<Type> middleware, MessagePipelineNext terminal)
    {
        var pipeline = terminal;
        for (var i = middleware.Count - 1; i >= 0; i--)
        {
            var current = (IMessageMiddleware)services.GetRequiredService(middleware[i]);
            var nextStep = pipeline;
            pipeline = (envelope, ct) => current.InvokeAsync(envelope, nextStep, ct);
        }

        return pipeline;
    }
}