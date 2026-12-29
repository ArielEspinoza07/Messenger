using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Messenger.Routing;
using ArielEspinoza.Results;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ArielEspinoza.Messenger.Tests;

public sealed class DefaultQueuesTests
{
    public sealed record ExportOrders;

    private static MessengerConfiguration Configuration(Action<MessengerBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMessenger(configure);
        return services.BuildServiceProvider().GetRequiredService<MessengerConfiguration>();
    }

    [Fact]
    public void AnInMemoryTransportWithoutQueues_HoldsTheAsyncAndFailedQueues()
    {
        var configuration = Configuration(m => m.AddInMemoryTransport());

        Assert.Equal(["async", "failed"], configuration.Transports.Keys.Select(q => q.Value).Order());
    }

    [Fact]
    public void RoutingAMessageAsync_SendsItToTheAsyncQueue()
    {
        var configuration = Configuration(m => m.AddInMemoryTransport().Route<ExportOrders>().Async());

        Assert.Equal(new MessageRoute(QueueName.Async), configuration.Routes[typeof(ExportOrders)]);
    }

    [Fact]
    public void AFailureQueueWithoutAName_IsTheFailedQueue()
    {
        var configuration = Configuration(m => m.AddInMemoryTransport().FailureQueue());

        Assert.Equal(QueueName.Failed, configuration.FailureQueue);
    }

    [Fact]
    public void AWorkerWithoutAQueue_ConsumesTheAsyncQueue_WithItsOptions()
    {
        var configuration = Configuration(m => m.AddInMemoryTransport().AddWorker(o => o.Concurrency = 3));

        var worker = Assert.Single(configuration.Workers);
        Assert.Equal(QueueName.Async, worker.Key);
        Assert.Equal(3, worker.Value.Concurrency);
    }

    [Fact]
    public async Task TheDefaults_HandleARoutedMessageInTheWorker()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var handled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        services.AddSingleton(handled);
        services.AddMessenger(m => m
            .AddInMemoryTransport()
            .AddHandler<ExportOrdersHandler>()
            .Route<ExportOrders>().Async()
            .FailureQueue()
            .AddWorker());
        await using var provider = services.BuildServiceProvider();
        var worker = Assert.Single(provider.GetServices<IHostedService>());
        await worker.StartAsync(TestContext.Current.CancellationToken);

        try
        {
            await using var scope = provider.CreateAsyncScope();
            var dispatched = await scope.ServiceProvider.GetRequiredService<IMessageBus>()
                .DispatchAsync(new ExportOrders(), TestContext.Current.CancellationToken);

            Assert.True(dispatched.IsSuccess);
            await handled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    public sealed class ExportOrdersHandler(TaskCompletionSource handled) : IMessageHandler<ExportOrders>
    {
        public Task<Result> HandleAsync(ExportOrders message, CancellationToken ct)
        {
            handled.TrySetResult();
            return Task.FromResult(Result.Success());
        }
    }
}