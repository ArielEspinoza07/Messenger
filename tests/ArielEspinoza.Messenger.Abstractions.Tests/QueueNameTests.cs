namespace ArielEspinoza.Messenger.Abstractions.Tests;

public sealed class QueueNameTests
{
    [Theory]
    [InlineData("async")]
    [InlineData("high-priority")]
    [InlineData("failed_messages")]
    [InlineData("Queue2")]
    public void Constructor_AcceptsLettersDigitsHyphensAndUnderscores(string value)
    {
        var queue = new QueueName(value);

        Assert.Equal(value, queue.Value);
        Assert.Equal(value, queue.ToString());
    }

    [Fact]
    public void Constructor_AcceptsEightyCharacters()
    {
        var value = new string('a', 80);

        Assert.Equal(value, new QueueName(value).Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("orders.placed")]
    [InlineData("with space")]
    [InlineData("colas-ñ")]
    public void Constructor_WhenTheValueIsInvalid_Throws(string value)
    {
        Assert.ThrowsAny<ArgumentException>(() => new QueueName(value));
    }

    [Fact]
    public void Constructor_WhenTheValueIsTooLong_Throws()
    {
        Assert.Throws<ArgumentException>(() => new QueueName(new string('a', 81)));
    }

    [Fact]
    public void Constructor_WhenTheValueIsNull_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new QueueName(null!));
    }

    [Fact]
    public void QueueNames_WithTheSameValue_AreEqual()
    {
        Assert.Equal(new QueueName("async"), new QueueName("async"));
        Assert.NotEqual(new QueueName("async"), new QueueName("failed"));
    }

    [Fact]
    public void TheQueuesUsedWhenNoneIsNamed_AreAsyncAndFailed()
    {
        Assert.Equal(new QueueName("async"), QueueName.Async);
        Assert.Equal(new QueueName("failed"), QueueName.Failed);
        Assert.Equal(QueueName.AsyncValue, QueueName.Async.Value);
        Assert.Equal(QueueName.FailedValue, QueueName.Failed.Value);
    }
}