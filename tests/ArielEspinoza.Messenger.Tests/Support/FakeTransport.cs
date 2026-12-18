using System.Runtime.CompilerServices;

using ArielEspinoza.Messenger.Abstractions;

namespace ArielEspinoza.Messenger.Tests.Support;

internal sealed class FakeTransport : IMessageSender, IMessageReceiver
{
    public List<(QueueName Queue, Envelope Envelope)> Sent { get; } = [];

    public Task SendAsync(QueueName queue, Envelope envelope, CancellationToken ct)
    {
        Sent.Add((queue, envelope));
        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<IReceivedMessage> ReceiveAsync(QueueName queue, [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.CompletedTask;
        yield break;
    }
}

internal sealed class OtherFakeTransport : IMessageSender
{
    public Task SendAsync(QueueName queue, Envelope envelope, CancellationToken ct) => Task.CompletedTask;
}