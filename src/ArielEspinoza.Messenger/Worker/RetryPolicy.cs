using ArielEspinoza.Results;

namespace ArielEspinoza.Messenger.Worker;

internal static class RetryPolicy
{
    // Retrying only helps when the failure is transient, as in HTTP: server errors, timeouts and throttling.
    public static bool IsRetryable(Result result)
    {
        if (result.Error.Code == MessengerErrorCodes.NoHandler)
            return false;

        var statusCode = result.Error.Type.StatusCode;
        return statusCode is >= 500 or 408 or 429;
    }

    // Exponential backoff from the initial delay, capped, with jitter either way.
    public static TimeSpan Delay(WorkerOptions options, int retry, double random)
    {
        var exponential = options.InitialDelay.TotalMilliseconds * Math.Pow(2, retry - 1);
        var capped = Math.Min(exponential, options.MaxDelay.TotalMilliseconds);
        var jittered = capped * (1 + (options.Jitter * ((random * 2) - 1)));

        return TimeSpan.FromMilliseconds(jittered);
    }
}