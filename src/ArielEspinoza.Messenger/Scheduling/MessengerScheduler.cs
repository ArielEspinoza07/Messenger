using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Messenger.Routing;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ArielEspinoza.Messenger.Scheduling;

// Sends each schedule entry's message through the bus on its occurrences. Every entry runs on its own, so a slow
// unrouted handler delays only its entry. An occurrence is claimed in the state store, sent, and only then completed;
// a failed send reverts the claim and the occurrence is tried again.
internal sealed partial class MessengerScheduler(
    MessengerConfiguration configuration,
    MessageRouter router,
    IServiceScopeFactory scopeFactory,
    TimeProvider time,
    ILogger<MessengerScheduler> logger) : BackgroundService
{
    internal static readonly TimeSpan FailureDelay = TimeSpan.FromSeconds(5);

    // Task.Delay accepts at most about 49 days, and shorter waits also follow changes of the clock.
    private static readonly TimeSpan MaxWait = TimeSpan.FromHours(1);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(configuration.Schedule.Select(entry => RunAsync(entry, stoppingToken)));

    private async Task RunAsync(ScheduleEntry entry, CancellationToken ct)
    {
        try
        {
            var cursor = await StartingPointAsync(entry, ct);
            while (true)
            {
                if (entry.Next(cursor) is not { } occurrence)
                {
                    LogNoOccurrences(entry.Name);
                    return;
                }

                await WaitUntilAsync(occurrence, ct);

                while (!await SendAsync(entry, occurrence, ct))
                    await Task.Delay(FailureDelay, time, ct);

                cursor = occurrence;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    // The instant right before the first occurrence to send: the next one after now, or a missed one.
    private async Task<DateTimeOffset> StartingPointAsync(ScheduleEntry entry, CancellationToken ct)
    {
        while (true)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var lastRun = await scope.ServiceProvider.GetRequiredService<IScheduleStateStore>().GetLastRunAsync(entry.Name, ct);
                var now = time.GetUtcNow();

                if (lastRun is not { } last || entry.MissedRuns == MissedRuns.Skip)
                    return now;

                if (entry.MissedRuns == MissedRuns.RunAll)
                    return last;

                return entry.Previous(now, inclusive: true) is { } lastMissed && lastMissed > last
                    ? lastMissed.AddTicks(-1)
                    : now;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                LogStateUnavailable(ex, entry.Name, FailureDelay);
                await Task.Delay(FailureDelay, time, ct);
            }
        }
    }

    private async Task WaitUntilAsync(DateTimeOffset occurrence, CancellationToken ct)
    {
        for (var remaining = occurrence - time.GetUtcNow(); remaining > TimeSpan.Zero; remaining = occurrence - time.GetUtcNow())
            await Task.Delay(remaining < MaxWait ? remaining : MaxWait, time, ct);
    }

    // True when the occurrence is done with: sent now, or already sent by another scheduler.
    private async Task<bool> SendAsync(ScheduleEntry entry, DateTimeOffset occurrence, CancellationToken ct)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var store = services.GetRequiredService<IScheduleStateStore>();

            var lastRun = await store.GetLastRunAsync(entry.Name, ct);
            if (lastRun >= occurrence)
                return true;

            await using var claim = await store.TryClaimAsync(entry.Name, lastRun, occurrence, ct);
            if (claim is null)
                return true;

            var message = entry.Factory(new ScheduledRun(entry.Name, occurrence, entry.Previous(occurrence)));
            if (message is null)
            {
                LogNullMessage(entry.Name, occurrence);
                await claim.CompleteAsync(ct);
                return true;
            }

            var result = await services.GetRequiredService<IMessageBus>()
                .DispatchAsync(message, [new ScheduledStamp(entry.Name, occurrence)], ct);

            var route = router.Resolve(message.GetType());
            if (route.IsSuccess && route.Value.Queue is { } queue)
            {
                // Not accepted by its queue: the claim is reverted and the occurrence is sent again.
                if (result.IsFailure)
                {
                    LogSendFailed(entry.Name, occurrence, queue.Value, result.Error.Code, result.Error.Message, FailureDelay);
                    return false;
                }

                if (services.GetRequiredService(configuration.Transports[queue]) is ITransactionalMessageSender transactional)
                    await transactional.CommitAsync(ct);
            }
            else if (result.IsFailure)
            {
                // Handled in the dispatch, or not routable: sending it again would not help.
                LogHandlingFailed(entry.Name, occurrence, result.Error.Code, result.Error.Message);
            }

            await claim.CompleteAsync(ct);
            LogSent(message.GetType().Name, entry.Name, occurrence);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogOccurrenceFailed(ex, entry.Name, occurrence, FailureDelay);
            return false;
        }
    }

    [LoggerMessage(EventId = 50, Level = LogLevel.Debug, Message = "Sent '{Message}' for schedule entry '{Entry}' at {Occurrence}.")]
    private partial void LogSent(string message, string entry, DateTimeOffset occurrence);

    [LoggerMessage(EventId = 51, Level = LogLevel.Error, Message = "Schedule entry '{Entry}' could not send its occurrence at {Occurrence} to queue '{Queue}': {ErrorCode} {ErrorMessage}. Retrying in {Delay}.")]
    private partial void LogSendFailed(string entry, DateTimeOffset occurrence, string queue, string errorCode, string errorMessage, TimeSpan delay);

    [LoggerMessage(EventId = 52, Level = LogLevel.Error, Message = "Schedule entry '{Entry}' failed at {Occurrence}: {ErrorCode} {ErrorMessage}. It is not retried; route the message to a queue to get retries.")]
    private partial void LogHandlingFailed(string entry, DateTimeOffset occurrence, string errorCode, string errorMessage);

    [LoggerMessage(EventId = 53, Level = LogLevel.Error, Message = "Schedule entry '{Entry}' failed at {Occurrence}; retrying in {Delay}.")]
    private partial void LogOccurrenceFailed(Exception exception, string entry, DateTimeOffset occurrence, TimeSpan delay);

    [LoggerMessage(EventId = 54, Level = LogLevel.Error, Message = "Reading the state of schedule entry '{Entry}' failed; retrying in {Delay}.")]
    private partial void LogStateUnavailable(Exception exception, string entry, TimeSpan delay);

    [LoggerMessage(EventId = 55, Level = LogLevel.Error, Message = "The factory of schedule entry '{Entry}' returned no message at {Occurrence}; the occurrence is skipped.")]
    private partial void LogNullMessage(string entry, DateTimeOffset occurrence);

    [LoggerMessage(EventId = 56, Level = LogLevel.Warning, Message = "Schedule entry '{Entry}' has no more occurrences; it stops.")]
    private partial void LogNoOccurrences(string entry);
}