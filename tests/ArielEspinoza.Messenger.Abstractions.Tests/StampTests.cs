namespace ArielEspinoza.Messenger.Abstractions.Tests;

public sealed class StampTests
{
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
    public void ErrorDetailsStamp_KeepsCodeAndDescription()
    {
        var stamp = new ErrorDetailsStamp("Orders.NotFound", "The order does not exist.");

        Assert.Equal("Orders.NotFound", stamp.Code);
        Assert.Equal("The order does not exist.", stamp.Description);
    }

    [Fact]
    public void ErrorDetailsStamp_ValidatesItsArguments()
    {
        Assert.Throws<ArgumentException>(() => new ErrorDetailsStamp(" ", "description"));
        Assert.Throws<ArgumentNullException>(() => new ErrorDetailsStamp("code", null!));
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
        Assert.IsAssignableFrom<ISendableStamp>(new ErrorDetailsStamp("code", "description"));
        Assert.IsNotAssignableFrom<ISendableStamp>(new DelayStamp(TimeSpan.Zero));
        Assert.IsNotAssignableFrom<ISendableStamp>(new ReceivedStamp(new QueueName("async")));
    }
}