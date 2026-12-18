namespace ArielEspinoza.Messenger.Abstractions.Tests;

public sealed class EnvelopeTests
{
    private sealed record SampleMessage(string Text);

    private sealed record SampleStamp(int Number) : IStamp;

    private sealed record OtherStamp : IStamp;

    [Fact]
    public void Constructor_KeepsTheMessageAndTheStampsInOrder()
    {
        var message = new SampleMessage("hello");

        var envelope = new Envelope(message, new SampleStamp(1), new SampleStamp(2));

        Assert.Same(message, envelope.Message);
        Assert.Equal([new SampleStamp(1), new SampleStamp(2)], envelope.Stamps);
    }

    [Fact]
    public void Constructor_WithoutStamps_HasNoStamps()
    {
        var envelope = new Envelope(new SampleMessage("hello"));

        Assert.Empty(envelope.Stamps);
    }

    [Fact]
    public void Constructor_WhenMessageIsNull_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new Envelope(null!));
    }

    [Fact]
    public void Constructor_WhenMessageIsAnEnvelope_Throws()
    {
        var inner = new Envelope(new SampleMessage("hello"));

        var exception = Assert.Throws<ArgumentException>(() => new Envelope(inner));

        Assert.Equal("message", exception.ParamName);
    }

    [Fact]
    public void Constructor_WhenAStampIsNull_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new Envelope(new SampleMessage("hello"), new SampleStamp(1), null!));
    }

    [Fact]
    public void With_ReturnsANewEnvelopeAndLeavesTheOriginalUnchanged()
    {
        var original = new Envelope(new SampleMessage("hello"), new SampleStamp(1));

        var updated = original.With(new SampleStamp(2), new OtherStamp());

        Assert.NotSame(original, updated);
        Assert.Same(original.Message, updated.Message);
        Assert.Equal([new SampleStamp(1)], original.Stamps);
        Assert.Equal([new SampleStamp(1), new SampleStamp(2), new OtherStamp()], updated.Stamps);
    }

    [Fact]
    public void With_WhenAStampIsNull_Throws()
    {
        var envelope = new Envelope(new SampleMessage("hello"));

        Assert.Throws<ArgumentNullException>(() => envelope.With((IStamp)null!));
    }

    [Fact]
    public void Without_RemovesOnlyTheStampsOfThatType()
    {
        var envelope = new Envelope(new SampleMessage("hello"), new SampleStamp(1), new OtherStamp(), new SampleStamp(2));

        var updated = envelope.Without<SampleStamp>();

        Assert.Equal([new OtherStamp()], updated.Stamps);
        Assert.Equal(3, envelope.Stamps.Count);
    }

    [Fact]
    public void Last_ReturnsTheLastStampOfThatType()
    {
        var envelope = new Envelope(new SampleMessage("hello"), new SampleStamp(1), new OtherStamp(), new SampleStamp(2));

        Assert.Equal(new SampleStamp(2), envelope.Last<SampleStamp>());
    }

    [Fact]
    public void Last_WhenThereIsNoStampOfThatType_ReturnsNull()
    {
        var envelope = new Envelope(new SampleMessage("hello"), new OtherStamp());

        Assert.Null(envelope.Last<SampleStamp>());
    }

    [Fact]
    public void All_ReturnsTheStampsOfThatTypeInOrder()
    {
        var envelope = new Envelope(new SampleMessage("hello"), new SampleStamp(1), new OtherStamp(), new SampleStamp(2));

        Assert.Equal([new SampleStamp(1), new SampleStamp(2)], envelope.All<SampleStamp>());
    }

    [Fact]
    public void All_ByInterface_ReturnsTheSendableStampsOnly()
    {
        var envelope = new Envelope(new SampleMessage("hello"), new RedeliveryStamp(1), new OtherStamp(), new HandledStamp("Handler"));

        Assert.Equal<IStamp>([new RedeliveryStamp(1), new HandledStamp("Handler")], envelope.All<ISendableStamp>());
    }
}