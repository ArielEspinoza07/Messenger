using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Messenger.Tests.Support;
using ArielEspinoza.Results;

using Microsoft.Extensions.DependencyInjection;

namespace ArielEspinoza.Messenger.Tests;

public sealed class FailedMessagesTests : IDisposable
{
    private static readonly DateTimeOffset FailedAt = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeFailureStore _store = new();
    private readonly FakeTransport _async = new();
    private readonly ServiceProvider _provider;
    private readonly IServiceScope _scope;

    public FailedMessagesTests()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(_store);
        services.AddSingleton(_async);
        services.AddSingleton<ThrowingTransport>();
        services.AddMessenger(m => m
            .AddTransport<FakeTransport>(Queues.Async)
            .AddTransport<ThrowingTransport>(Queues.Other)
            .AddTransport<FakeFailureStore>(Queues.Failed)
            .FailureQueue(Queues.Failed));

        _provider = services.BuildServiceProvider();
        _scope = _provider.CreateScope();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IFailedMessageReader Reader => _scope.ServiceProvider.GetRequiredService<IFailedMessageReader>();

    private IFailedMessageRetrier Retrier => _scope.ServiceProvider.GetRequiredService<IFailedMessageRetrier>();

    private IFailedMessageDiscarder Discarder => _scope.ServiceProvider.GetRequiredService<IFailedMessageDiscarder>();

    private static Envelope Failed(object message, string code = "Job.Down", QueueName? queue = null, params IStamp[] stamps) =>
        new Envelope(message, stamps).With(new ErrorDetailsStamp(code, "It failed.", queue ?? Queues.Async, FailedAt));

    [Fact]
    public async Task Find_ShowsTheMessageAndWhyAndWhereItFailed()
    {
        var id = _store.Add(Failed(new Ping("a"), stamps: new RedeliveryStamp(3)));

        var found = await Reader.FindAsync(id, Ct);

        Assert.Equal(new FailedMessage(id, nameof(Ping), new Ping("a"), "Job.Down", "It failed.", Queues.Async, FailedAt, 3), found.Value);
    }

    [Fact]
    public async Task Find_AMessageThatCannotBeDeserialized_ShowsWhatIsKnown()
    {
        var storedAt = new DateTimeOffset(2026, 3, 2, 0, 0, 0, TimeSpan.Zero);
        var id = _store.Add(envelope: null, messageType: "orders.placed", storedAt: storedAt);

        var found = await Reader.FindAsync(id, Ct);

        Assert.Equal(
            new FailedMessage(id, "orders.placed", null, MessengerErrorCodes.NotDeserializable, "The message cannot be deserialized.", null, storedAt, 0),
            found.Value);
    }

    [Fact]
    public async Task Find_AMessageWithoutErrorDetails_HasAnUnknownFailure()
    {
        var id = _store.Add(new Envelope(new Ping("a")));

        var found = await Reader.FindAsync(id, Ct);

        Assert.Equal(MessengerErrorCodes.UnknownFailure, found.Value.ErrorCode);
        Assert.Null(found.Value.Queue);
    }

    [Fact]
    public async Task Find_AnUnknownId_IsNotFound()
    {
        var found = await Reader.FindAsync("404", Ct);

        Assert.Equal(MessengerErrorCodes.FailedMessageNotFound, found.Error.Code);
        Assert.Equal(ErrorType.NotFound, found.Error.Type);
    }

    [Fact]
    public async Task CountAndList_ApplyTheFilter_TheMostRecentFirst()
    {
        _store.Add(Failed(new Ping("1")));
        _store.Add(Failed(new Routed(), code: "Other.Error"));
        _store.Add(Failed(new Ping("2")));
        var pings = new FailedMessageFilter { MessageType = nameof(Ping) };

        Assert.Equal(3, (await Reader.CountAsync(ct: Ct)).Value);
        Assert.Equal(2, (await Reader.CountAsync(pings, Ct)).Value);
        Assert.Equal(1, (await Reader.CountAsync(new FailedMessageFilter { ErrorCode = "Other.Error" }, Ct)).Value);

        var listed = await Reader.ListAsync(0, 10, pings, Ct);
        Assert.Equal([new Ping("2"), new Ping("1")], listed.Value.Select(m => m.Message));
    }

    [Theory]
    [InlineData(-1, 10)]
    [InlineData(0, 0)]
    [InlineData(0, 501)]
    public async Task List_WithAnInvalidPage_IsAValidationError(int skip, int take)
    {
        var listed = await Reader.ListAsync(skip, take, ct: Ct);

        Assert.Equal(MessengerErrorCodes.InvalidPage, listed.Error.Code);
        Assert.Equal(ErrorType.Validation, listed.Error.Type);
    }

    [Fact]
    public async Task Retry_SendsTheMessageBackWithItsRetriesStartingOver_AndKeepsWhatFinished()
    {
        var id = _store.Add(Failed(new Ping("a"), stamps: [new HandledStamp("First"), new RedeliveryStamp(3)]));

        var result = await Retrier.RetryAsync(id, Ct);

        Assert.True(result.IsSuccess);
        Assert.Empty(_store.Entries);
        var (queue, envelope) = Assert.Single(_async.Sent);
        Assert.Equal(Queues.Async, queue);
        Assert.Equal(new Ping("a"), envelope.Message);
        Assert.Equal<IStamp>([new HandledStamp("First")], envelope.Stamps);
    }

    [Fact]
    public async Task Retry_AMessageThatCannotBeDeserialized_IsAConflict()
    {
        var id = _store.Add(envelope: null, messageType: "orders.placed");

        var result = await Retrier.RetryAsync(id, Ct);

        Assert.Equal(MessengerErrorCodes.FailedMessageNotRetryable, result.Error.Code);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
        Assert.Contains("cannot be deserialized", result.Error.Message, StringComparison.Ordinal);
        Assert.Single(_store.Entries);
    }

    [Fact]
    public async Task Retry_AMessageOfAQueueNoLongerRegistered_IsAConflict()
    {
        var id = _store.Add(Failed(new Ping("a"), queue: new QueueName("removed")));

        var result = await Retrier.RetryAsync(id, Ct);

        Assert.Equal(MessengerErrorCodes.FailedMessageNotRetryable, result.Error.Code);
        Assert.Contains("'removed'", result.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Retry_AMessageSomeoneElseClaimed_IsAConflict_AndSendsNothing()
    {
        var id = _store.Add(Failed(new Ping("a")));
        _store.Entries[0].Claimed = true;

        var result = await Retrier.RetryAsync(id, Ct);

        Assert.Equal(MessengerErrorCodes.FailedMessageInUse, result.Error.Code);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
        Assert.Empty(_async.Sent);
    }

    [Fact]
    public async Task Retry_WhenSendingFails_KeepsTheMessageInTheFailureQueue()
    {
        var id = _store.Add(Failed(new Ping("a"), queue: Queues.Other));

        var result = await Retrier.RetryAsync(id, Ct);

        Assert.Equal(MessengerErrorCodes.SendFailed, result.Error.Code);
        Assert.Single(_store.Entries);
    }

    [Fact]
    public async Task RetryAll_RetriesWhatItCan_AndLeavesTheRest()
    {
        for (var i = 0; i < 150; i++)
            _store.Add(Failed(new Ping($"{i}")));
        _store.Add(envelope: null, messageType: "orders.placed");
        _store.Add(Failed(new Routed(), code: "Other.Error"));

        var retried = await Retrier.RetryAllAsync(new FailedMessageFilter { MessageType = nameof(Ping) }, Ct);

        Assert.Equal(150, retried.Value);
        Assert.Equal(150, _async.Sent.Count);
        Assert.Equal(["orders.placed", nameof(Routed)], _store.Entries.Select(e => e.MessageType));

        Assert.Equal(1, (await Retrier.RetryAllAsync(ct: Ct)).Value);
    }

    [Fact]
    public async Task Discard_RemovesTheMessage()
    {
        var id = _store.Add(Failed(new Ping("a")));

        Assert.True((await Discarder.DiscardAsync(id, Ct)).IsSuccess);
        Assert.Empty(_store.Entries);
        Assert.Equal(MessengerErrorCodes.FailedMessageNotFound, (await Discarder.DiscardAsync(id, Ct)).Error.Code);
    }

    [Fact]
    public async Task DiscardAll_RemovesTheSelectedMessages()
    {
        _store.Add(Failed(new Ping("1")));
        _store.Add(Failed(new Ping("2"), code: "Other.Error"));
        _store.Add(envelope: null, messageType: "orders.placed");

        var discarded = await Discarder.DiscardAllAsync(new FailedMessageFilter { ErrorCode = "Job.Down" }, Ct);

        Assert.Equal(1, discarded.Value);
        Assert.Equal(2, _store.Entries.Count);
    }

    [Fact]
    public async Task AFailingFailureQueue_IsReportedAsUnavailable()
    {
        _store.Add(Failed(new Ping("a")));
        _store.Broken = true;

        Assert.Equal(MessengerErrorCodes.FailureQueueUnavailable, (await Reader.CountAsync(ct: Ct)).Error.Code);
        Assert.Equal(MessengerErrorCodes.FailureQueueUnavailable, (await Reader.FindAsync("1", Ct)).Error.Code);
        Assert.Equal(MessengerErrorCodes.FailureQueueUnavailable, (await Retrier.RetryAllAsync(ct: Ct)).Error.Code);
        Assert.Equal(ErrorType.Failure, (await Discarder.DiscardAsync("1", Ct)).Error.Type);
    }

    [Fact]
    public void WithoutAFailureQueue_ResolvingTheServicesThrows()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMessenger(m => m.AddInMemoryTransport(Queues.Async));
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var exception = Assert.Throws<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IFailedMessageReader>());

        Assert.Contains("need a failure queue", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WithAFailureQueueThatCannotBeBrowsed_ResolvingTheServicesThrows()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMessenger(m => m.AddInMemoryTransport(Queues.Failed).FailureQueue(Queues.Failed));
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var exception = Assert.Throws<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IFailedMessageRetrier>());

        Assert.Contains("cannot browse", exception.Message, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        _scope.Dispose();
        _provider.Dispose();
    }
}