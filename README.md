# ArielEspinoza.Messenger

[![CI](https://github.com/ArielEspinoza07/Messenger/actions/workflows/ci.yml/badge.svg)](https://github.com/ArielEspinoza07/Messenger/actions/workflows/ci.yml)
[![NuGet Version](https://img.shields.io/nuget/v/ArielEspinoza.Messenger)](https://www.nuget.org/packages/ArielEspinoza.Messenger)
[![NuGet Downloads](https://img.shields.io/nuget/dt/ArielEspinoza.Messenger)](https://www.nuget.org/packages/ArielEspinoza.Messenger)
[![License](https://img.shields.io/github/license/ArielEspinoza07/Messenger)](https://github.com/ArielEspinoza07/Messenger/blob/main/LICENSE)

A transport-agnostic message bus for .NET, integrated with `ArielEspinoza.Results`. A message is handled at once, or
sent to a queue and handled later by a worker, depending on routing. Retries, a failure queue and an outbox on
Entity Framework Core come out of the box. Inspired by Symfony Messenger, adapted to C# types.

Messenger delivers messages; it returns no business response. For request/response, use `ArielEspinoza.Cqrs`.

## Packages

| Package | Contents |
|---|---|
| `ArielEspinoza.Messenger` | The bus, routing, handlers, middleware, the worker with retries and a failure queue, the JSON serializer and an in-memory transport |
| `ArielEspinoza.Messenger.EntityFrameworkCore` | Queues in a table of your `DbContext`: an outbox, saved with your changes |
| `ArielEspinoza.Messenger.Abstractions` | The contracts, to write your own transport, serializer or middleware |

```bash
dotnet add package ArielEspinoza.Messenger
dotnet add package ArielEspinoza.Messenger.EntityFrameworkCore
```

---

## Quick start

### 1. Messages and handlers

A message is any class; it implements nothing. A handler implements `IMessageHandler<TMessage>` and returns a
`Result`. A message may have several handlers.

```csharp
using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Results;

public sealed record OrderPlaced(Guid OrderId, string CustomerEmail);

public sealed class SendOrderConfirmation(IEmailSender email) : IMessageHandler<OrderPlaced>
{
    public async Task<Result> HandleAsync(OrderPlaced message, CancellationToken ct)
    {
        await email.SendAsync(message.CustomerEmail, "Your order is confirmed", ct);
        return Result.Success();
    }
}
```

### 2. Configuration, in a file of its own

Keep `Program.cs` short: declare your queues once and configure Messenger in an extension method.

```csharp
using ArielEspinoza.Messenger;
using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Messenger.EntityFrameworkCore;

namespace MyApp.Messaging;

// Your queue names, declared once: no route repeats a string.
public static class AppQueues
{
    public static readonly QueueName Async = new("async");
    public static readonly QueueName Failed = new("failed");
}

public static class MessagingServiceCollectionExtensions
{
    public static IServiceCollection AddAppMessenger(this IServiceCollection services) =>
        services.AddMessenger(messenger => messenger
            .AddHandlersFromAssemblies(typeof(AppQueues).Assembly)
            .AddEntityFrameworkCoreTransport<AppDbContext>(AppQueues.Async, AppQueues.Failed)
            .Route<OrderPlaced>().To(AppQueues.Async)
            .FailureQueue(AppQueues.Failed)
            .AddWorker(AppQueues.Async));
}
```

```csharp
// Program.cs
builder.Services.AddDbContext<AppDbContext>(o => o.UseNpgsql(connectionString));
builder.Services.AddAppMessenger();
```

`AddMessenger` validates the configuration at startup: a route, the failure queue or a worker on a queue no transport
holds, a transport that is not registered, or a worker on the failure queue throws an `InvalidOperationException`
before the application serves a request.

### 3. Dispatch

```csharp
app.MapPost("/orders", async (PlaceOrder request, AppDbContext db, IMessageBus bus, CancellationToken ct) =>
{
    var order = Order.Place(request.CustomerEmail);
    db.Orders.Add(order);

    var dispatched = await bus.DispatchAsync(new OrderPlaced(order.Id, order.CustomerEmail), ct);
    if (dispatched.IsFailure)
        return Results.Problem(dispatched.Error.Message, statusCode: dispatched.Error.Type.StatusCode);

    await db.SaveChangesAsync(ct); // Saves the order and the message, in one transaction.
    return Results.Created($"/orders/{order.Id}", order.Id);
});
```

The `Result` of `DispatchAsync` depends on the route:

- **Routed to a queue**: the transport accepted the message. Its handlers run later, in the worker.
- **Not routed**: the handlers ran in this call, in this DI scope, and their results are combined. Validation errors
  are aggregated; otherwise the first error wins.
- **Not routed and no handler**: a `Messenger.NoHandler` error, as it is almost always a missing configuration.

The codes of the errors Messenger itself returns are constants of `MessengerErrorCodes`: `NoHandler`,
`UnhandledException`, `SendFailed` and `AmbiguousRoute`.

---

## Routing

Messages without a route are handled synchronously. Route by exact type, base class or interface; the most specific
route wins.

```csharp
messenger.Route<IDomainEvent>().To(AppQueues.Async);   // every domain event…
messenger.Route<OrderPaid>().Sync();                   // …except this one
```

A message that implements two routed interfaces with different queues fails with `Messenger.AmbiguousRoute`: add a
route for its own type. Routes live in code, not in `appsettings.json`; configuration holds what changes per
environment, such as connection strings.

### Aliases

A queued message stores its type name. Renaming the class or moving its namespace would leave pending messages that
nobody can read. Give messages that wait long in a queue, or cross applications, a stable alias:

```csharp
messenger.Message<OrderPlaced>("orders.placed");
```

### JSON options

Queued messages are serialized with System.Text.Json, starting from the web defaults (camelCase names). Add
converters for the types your messages carry, such as strongly typed ids or value objects:

```csharp
messenger.ConfigureJson(json =>
{
    json.Converters.Add(new OrderIdJsonConverter());
    json.Converters.Add(new JsonStringEnumConverter());
});
```

### Stamps

Callers may attach stamps to a message. A `DelayStamp` postpones delivery:

```csharp
await bus.DispatchAsync(new SendReminder(order.Id), [new DelayStamp(TimeSpan.FromHours(24))], ct);
```

---

## The worker

`AddWorker(queue)` registers a hosted service that consumes the queue: in the web application, or in a separate
Worker Service that scales on its own (register the same `AddAppMessenger()` there).

- **One DI scope per message**, so each message gets its own `DbContext`.
- **Concurrency** is 1 by default, which keeps arrival order; more than 1 gives no ordering guarantee.
- **Graceful shutdown**: on stop, the worker takes no new messages and lets the current ones finish within the host
  shutdown timeout. A message that does not finish is not acknowledged and is delivered again.

### Retries and the failure queue

What is retried follows HTTP semantics through `ErrorType.StatusCode`:

| Error | Retried |
|---|---|
| A handler exception, any 5xx, 408, 429 | Yes, with exponential backoff |
| Any other 4xx: `Validation`, `NotFound`, `Conflict`, `Forbidden`… | No, it goes to the failure queue at once |
| `Messenger.NoHandler` | No |

Your own `ErrorType`s fall into the rule by their status code. A retry runs only the handlers that failed: those that
succeeded are recorded in the message, by their full type name, and skipped. Renaming a handler while retries are
pending runs it again.

After the last retry, the message goes to the failure queue with the error in an `ErrorDetailsStamp`. Without a
failure queue, it is dropped and logged as an error.

```csharp
messenger.AddWorker(AppQueues.Async, worker =>
{
    worker.Concurrency = 4;                         // default 1
    worker.MaxRetries = 5;                          // default 3
    worker.InitialDelay = TimeSpan.FromSeconds(5);  // default 1 s, doubled on each retry
    worker.MaxDelay = TimeSpan.FromMinutes(30);     // default 1 h
    worker.Jitter = 0.2;                            // default 0.1: ±10% of each delay
});
```

Delivery is **at least once**: a worker that stops at the wrong moment may deliver a message twice. Make handlers
idempotent.

---

## Entity Framework Core: the outbox

The EF Core transport stores queued messages in a table of your `DbContext`. Dispatching a routed message adds a row
to the `DbContext` of the request, without saving it: your `SaveChangesAsync` saves it with your changes, in the same
transaction. If the save fails, no message exists; **if you never call `SaveChangesAsync`, nothing is sent.**

Map the table in your model, then add a migration as for any other table; Messenger never creates tables:

```csharp
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddMessengerMessages(); // table "messenger_messages"; name and schema are optional parameters
    }
}
```

```bash
dotnet ef migrations add AddMessengerMessages
```

Every queue of the transport shares the table. Workers poll it, reserve each message with a conditional update
(no provider-specific locking: it works the same on SQL Server, PostgreSQL, MySQL and SQLite) and delete it once
handled.

```csharp
messenger.AddEntityFrameworkCoreTransport<AppDbContext>([AppQueues.Async, AppQueues.Failed], transport =>
{
    transport.PollingInterval = TimeSpan.FromSeconds(2); // wait when a queue is empty; default 1 s
    transport.LockDuration = TimeSpan.FromMinutes(10);   // reservation of a received message; default 5 min
    transport.BatchSize = 20;                            // messages read per query; default 10
});
```

Keep `LockDuration` longer than your slowest handler: when a reservation expires, another worker may take the same
message. The reservation also brings back the messages of a worker that crashed.

A message that cannot be deserialized (a renamed class without an alias, for example) is logged and moved, as it is,
to the failure queue. Without a failure queue, it stays in its queue and is never delivered again, so you can inspect
it.

---

## Middleware

Middleware wraps the pipeline, with the same interface at two points:

- `UseDispatchMiddleware<T>()` runs in `DispatchAsync`, before the message is sent or handled.
- `UseHandleMiddleware<T>()` runs around the handlers, synchronously or in the worker.

The first registered is the outermost. A middleware may return a `Result` without calling the next step.

```csharp
public sealed class HandlingLogMiddleware(ILogger<HandlingLogMiddleware> logger) : IMessageMiddleware
{
    public async Task<Result> InvokeAsync(Envelope envelope, MessagePipelineNext nextStep, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var result = await nextStep(envelope, ct);

        logger.LogInformation(
            "Handled {Message} in {Elapsed} ({Outcome}), retry {Retry}",
            envelope.Message.GetType().Name,
            Stopwatch.GetElapsedTime(started),
            result.IsSuccess ? "success" : result.Error.Code,
            envelope.Last<RedeliveryStamp>()?.RetryCount ?? 0);

        return result;
    }
}

messenger.UseHandleMiddleware<HandlingLogMiddleware>();
```

A handler that needs the envelope, to know the retry count for example, injects `IMessageContext`.

---

## Testing

`AddInMemoryTransport` holds queues in memory: for tests and local development only, as messages are lost when the
process stops.

```csharp
services.AddMessenger(messenger => messenger
    .AddHandler<SendOrderConfirmation>()
    .AddInMemoryTransport(AppQueues.Async)
    .Route<OrderPlaced>().To(AppQueues.Async)
    .AddWorker(AppQueues.Async));
```

To test a handler alone, call `HandleAsync` directly: it is a plain class.

---

## Your own transport

Reference `ArielEspinoza.Messenger` and implement the contracts of `ArielEspinoza.Messenger.Abstractions`:

- `IMessageSender` to send. A sender that only stages messages, to be saved by a unit of work, implements
  `ITransactionalMessageSender`: the worker calls `CommitAsync` after the retries it sends.
- `IMessageReceiver` to receive, for workers. Each `IReceivedMessage` is acknowledged or rejected by the worker; until
  then, the transport must deliver it again if the worker stops. A transport that only sends skips it.
- `IMessageSerializer` turns an `Envelope` into a body and headers. Stamps travel only when they implement
  `ISendableStamp`. Delayed sends (`DelayStamp`) must be supported, as retries use them.
- `MessengerQueues` gives the failure queue, to set aside what cannot be deserialized.

Register it with an extension method on `MessengerBuilder`:

```csharp
public static MessengerBuilder AddMyTransport(this MessengerBuilder messenger, params QueueName[] queues)
{
    messenger.Services.TryAddSingleton<MyTransport>();
    return messenger.AddTransport<MyTransport>(queues);
}
```

## License

[MIT](LICENSE)
