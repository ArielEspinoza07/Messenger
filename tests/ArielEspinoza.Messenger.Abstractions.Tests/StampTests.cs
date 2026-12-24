namespace ArielEspinoza.Messenger.Abstractions.Tests;

public sealed class StampTests
{
    private static readonly QueueName Queue = new("async");

    [Fact]
    public void DelayStamp_AcceptsZeroAndPositiveDelays()
    {
        Assert.Equal(TimeSpan.Zero, new DelayStamp(TimeSpan.Zero).Delay);
        Assert.Equal(TimeSpan.FromMinutes(5), new DelayStamp(TimeSpan.FromMinutes(5)).Delay);
    }

    [Fact]
    public void DelayStamp_WhenTheDelayIsNegative_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DelayStamp(TimeSpan.FromSeconds(-1)));
    }

    [Fact]
    public void RedeliveryStamp_StartsAtOne()
    {
        Assert.Equal(1, new RedeliveryStamp(1).RetryCount);
        Assert.Throws<ArgumentOutOfRangeException>(() => new RedeliveryStamp(0));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void HandledStamp_WhenTheHandlerNameIsEmpty_Throws(string handlerName)
    {
        Assert.Throws<ArgumentException>(() => new HandledStamp(handlerName));
    }

    [Fact]
    public void ErrorDetailsStamp_KeepsTheErrorAndWhereAndWhenItFailed()
    {
        var failedAt = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var stamp = new ErrorDetailsStamp("Orders.NotFound", "The order does not exist.", new QueueName("async"), failedAt);

        Assert.Equal("Orders.NotFound", stamp.Code);
        Assert.Equal("The order does not exist.", stamp.Description);
        Assert.Equal(new QueueName("async"), stamp.Queue);
        Assert.Equal(failedAt, stamp.FailedAt);
    }

    [Fact]
    public void ErrorDetailsStamp_ValidatesItsArguments()
    {
        Assert.Throws<ArgumentException>(() => new ErrorDetailsStamp(" ", "description", Queue, default));
        Assert.Throws<ArgumentNullException>(() => new ErrorDetailsStamp("code", null!, Queue, default));
        Assert.Throws<ArgumentNullException>(() => new ErrorDetailsStamp("code", "description", null!, default));
    }

    [Fact]
    public void ScheduledStamp_KeepsTheEntryAndTheOccurrence()
    {
        var scheduledAt = new DateTimeOffset(2026, 1, 1, 3, 0, 0, TimeSpan.FromHours(-6));
        var stamp = new ScheduledStamp("purge-old", scheduledAt);

        Assert.Equal("purge-old", stamp.Name);
        Assert.Equal(scheduledAt, stamp.ScheduledAt);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void ScheduledStamp_WhenTheNameIsEmpty_Throws(string name)
    {
        Assert.Throws<ArgumentException>(() => new ScheduledStamp(name, default));
    }

    [Fact]
    public void ReceivedStamp_RequiresAQueue()
    {
        Assert.Equal(new QueueName("async"), new ReceivedStamp(new QueueName("async")).Queue);
        Assert.Throws<ArgumentNullException>(() => new ReceivedStamp(null!));
    }

    [Fact]
    public void OnlyStampsThatMustTravel_AreSendable()
    {
        Assert.IsAssignableFrom<ISendableStamp>(new RedeliveryStamp(1));
        Assert.IsAssignableFrom<ISendableStamp>(new HandledStamp("Handler"));
        Assert.IsAssignableFrom<ISendableStamp>(new ErrorDetailsStamp("code", "description", Queue, default));
        Assert.IsNotAssignableFrom<ISendableStamp>(new DelayStamp(TimeSpan.Zero));
        Assert.IsNotAssignableFrom<ISendableStamp>(new ReceivedStamp(new QueueName("async")));
    }
}