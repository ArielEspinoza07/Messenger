using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Messenger.Handling;
using ArielEspinoza.Messenger.Locking;
using ArielEspinoza.Results;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ArielEspinoza.Messenger.Worker;

// Consumes one queue: one DI scope per message, retries with backoff, then the failure queue.
internal sealed partial class MessengerWorker(
    QueueName queue,
    WorkerOptions options,
    MessengerConfiguration configuration,
    IServiceScopeFactory scopeFactory,
    TimeProvider time,
    ILogger<MessengerWorker> logger) : BackgroundService
{
    private static readonly TimeSpan ReceiveFailureDelay = TimeSpan.FromSeconds(5);

    // Canceled only when the host shutdown timeout expires, so the messages being handled can finish first.
    private readonly CancellationTokenSource _handling = new();

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await using var registration = cancellationToken.Register(_handling.Cancel);
        await base.StopAsync(cancellationToken);
    }

    public override void Dispose()
    {
        _handling.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ConsumeAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                LogReceiveFailed(ex, queue.Value, ReceiveFailureDelay);
                try
                {
                    await Task.Delay(ReceiveFailureDelay, time, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    // Stopping ends the receiving; messages already taken finish with the handling token.
    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        await using var receiveScope = scopeFactory.CreateAsyncScope();
        var receiver = (IMessageReceiver)receiveScope.ServiceProvider.GetRequiredService(configuration.Transports[queue]);

        await Parallel.ForEachAsync(
            receiver.ReceiveAsync(queue, stoppingToken),
            new ParallelOptions { MaxDegreeOfParallelism = options.Concurrency },
            async (received, _) => await ProcessAsync(received, _handling.Token));
    }

    private async Task ProcessAsync(IReceivedMessage received, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var envelope = received.Envelope.With(new ReceivedStamp(queue));

        HandlingOutcome outcome;
        try
        {
            outcome = await scope.ServiceProvider.GetRequiredService<MessageHandling>().HandleAsync(envelope, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Not acknowledged: the transport delivers it again.
            return;
        }

        try
        {
            if (outcome.Result.IsFailure
                && outcome.Result.Error.Code == MessengerErrorCodes.Overlapping
                && configuration.Overlapping.TryGetValue(envelope.Message.GetType(), out var rule))
                await HandleLockedAsync(envelope, rule, ct);
            else if (outcome.Result.IsFailure)
                await HandleFailureAsync(envelope, outcome, ct);

            await received.AckAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Not acknowledged: the transport delivers it again, so no message is lost.
            LogFailureHandlingFailed(ex, envelope.Message.GetType().Name, queue.Value);
        }
    }

    // Another message with the same lock key is being handled: not a failure, so it never reaches the failure queue.
    // Delayed, it keeps its retry count.
    private async Task HandleLockedAsync(Envelope envelope, OverlapRule rule, CancellationToken ct)
    {
        var messageName = envelope.Message.GetType().Name;

        if (rule.WhenLocked == WhenLocked.Discard)
        {
            LogDiscardedWhileLocked(messageName, queue.Value);
            return;
        }

        LogDelayedWhileLocked(messageName, queue.Value, rule.DelayWhenLocked);

        await using var scope = scopeFactory.CreateAsyncScope();
        var next = envelope.Without<ReceivedStamp>().Without<DelayStamp>().With(new DelayStamp(rule.DelayWhenLocked));
        await SendAsync(scope.ServiceProvider, queue, next, ct);
    }

    // In a new scope: the scope of the failed handlers may hold changes they did not save, and a transactional sender
    // commits its scope.
    private async Task HandleFailureAsync(Envelope envelope, HandlingOutcome outcome, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;

        var messageName = envelope.Message.GetType().Name;
        var error = outcome.Result.Error;
        var retry = (envelope.Last<RedeliveryStamp>()?.RetryCount ?? 0) + 1;

        // The handlers that finished are not run again.
        var next = envelope
            .Without<ReceivedStamp>()
            .Without<DelayStamp>()
            .With(outcome.HandledBy.Select(name => new HandledStamp(name)));

        if (RetryPolicy.IsRetryable(outcome.Result) && retry <= options.MaxRetries)
        {
            var delay = RetryPolicy.Delay(options, retry, Random.Shared.NextDouble());
            LogRetrying(messageName, queue.Value, retry, options.MaxRetries, delay, error.Code);

            await SendAsync(services, queue, next.Without<RedeliveryStamp>().With(new RedeliveryStamp(retry), new DelayStamp(delay)), ct);
            return;
        }

        if (configuration.FailureQueue is not { } failureQueue)
        {
            LogDropped(messageName, queue.Value, error.Code, error.Message);
            return;
        }

        LogSentToFailureQueue(messageName, queue.Value, failureQueue.Value, error.Code, error.Message);
        await SendAsync(services, failureQueue, next.Without<ErrorDetailsStamp>().With(new ErrorDetailsStamp(error.Code, error.Message, queue, time.GetUtcNow())), ct);
    }

    private async Task SendAsync(IServiceProvider services, QueueName destination, Envelope envelope, CancellationToken ct)
    {
        var sender = (IMessageSender)services.GetRequiredService(configuration.Transports[destination]);
        await sender.SendAsync(destination, envelope, ct);

        if (sender is ITransactionalMessageSender transactional)
            await transactional.CommitAsync(ct);
    }

    [LoggerMessage(EventId = 25, Level = LogLevel.Debug, Message = "'{Message}' from queue '{Queue}' waits for another message with the same lock key; delivered again in {Delay}.")]
    private partial void LogDelayedWhileLocked(string message, string queue, TimeSpan delay);

    [LoggerMessage(EventId = 26, Level = LogLevel.Information, Message = "'{Message}' from queue '{Queue}' was discarded: another message with the same lock key is being handled.")]
    private partial void LogDiscardedWhileLocked(string message, string queue);

    [LoggerMessage(EventId = 20, Level = LogLevel.Error, Message = "Receiving from queue '{Queue}' failed; retrying in {Delay}.")]
    private partial void LogReceiveFailed(Exception exception, string queue, TimeSpan delay);

    [LoggerMessage(EventId = 21, Level = LogLevel.Warning, Message = "'{Message}' from queue '{Queue}' failed with '{ErrorCode}'; retry {Retry} of {MaxRetries} in {Delay}.")]
    private partial void LogRetrying(string message, string queue, int retry, int maxRetries, TimeSpan delay, string errorCode);

    [LoggerMessage(EventId = 22, Level = LogLevel.Warning, Message = "'{Message}' from queue '{Queue}' failed for good and was sent to the failure queue '{FailureQueue}': {ErrorCode} {ErrorMessage}")]
    private partial void LogSentToFailureQueue(string message, string queue, string failureQueue, string errorCode, string errorMessage);

    [LoggerMessage(EventId = 23, Level = LogLevel.Error, Message = "'{Message}' from queue '{Queue}' failed for good and was dropped, as there is no failure queue: {ErrorCode} {ErrorMessage}")]
    private partial void LogDropped(string message, string queue, string errorCode, string errorMessage);

    [LoggerMessage(EventId = 24, Level = LogLevel.Error, Message = "Handling the outcome of '{Message}' from queue '{Queue}' failed; it was not acknowledged and will be delivered again.")]
    private partial void LogFailureHandlingFailed(Exception exception, string message, string queue);
}