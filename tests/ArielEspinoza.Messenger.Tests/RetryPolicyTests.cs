using ArielEspinoza.Messenger.Worker;
using ArielEspinoza.Results;

namespace ArielEspinoza.Messenger.Tests;

public sealed class RetryPolicyTests
{
    public static TheoryData<Error, bool> Errors => new()
    {
        { Error.Failure("Down", "Down."), true },
        { new Error("Timeout", "Timeout.", new ErrorType("Timeout", 408)), true },
        { new Error("Throttled", "Throttled.", new ErrorType("TooManyRequests", 429)), true },
        { new Error("Unavailable", "Unavailable.", new ErrorType("Unavailable", 503)), true },
        { Error.Validation("Invalid", "Invalid."), false },
        { Error.NotFound("Missing", "Missing."), false },
        { Error.Conflict("Conflict", "Conflict."), false },
        { Error.Forbidden("Forbidden", "Forbidden."), false },
        { Error.Failure(MessengerErrorCodes.NoHandler, "No handler."), false },
    };

    [Theory]
    [MemberData(nameof(Errors))]
    public void IsRetryable_FollowsHttpSemantics(Error error, bool retryable)
    {
        Assert.Equal(retryable, RetryPolicy.IsRetryable(error));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(4, 8)]
    public void Delay_DoublesWithEachRetry(int retry, int expectedSeconds)
    {
        var options = new WorkerOptions { InitialDelay = TimeSpan.FromSeconds(1), Jitter = 0 };

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), RetryPolicy.Delay(options, retry, random: 0.5));
    }

    [Fact]
    public void Delay_IsCappedAtTheMaximum()
    {
        var options = new WorkerOptions { InitialDelay = TimeSpan.FromSeconds(1), MaxDelay = TimeSpan.FromSeconds(5), Jitter = 0 };

        Assert.Equal(TimeSpan.FromSeconds(5), RetryPolicy.Delay(options, 10, random: 0.5));
    }

    [Theory]
    [InlineData(0.0, 9)]
    [InlineData(0.5, 10)]
    [InlineData(1.0, 11)]
    public void Delay_VariesByTheJitterEitherWay(double random, int expectedSeconds)
    {
        var options = new WorkerOptions { InitialDelay = TimeSpan.FromSeconds(10), Jitter = 0.1 };

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), RetryPolicy.Delay(options, 1, random));
    }
}