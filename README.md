# ArielEspinoza.Messenger

[![CI](https://github.com/ArielEspinoza07/Messenger/actions/workflows/ci.yml/badge.svg)](https://github.com/ArielEspinoza07/Messenger/actions/workflows/ci.yml)
[![NuGet Version](https://img.shields.io/nuget/v/ArielEspinoza.Messenger)](https://www.nuget.org/packages/ArielEspinoza.Messenger)
[![NuGet Downloads](https://img.shields.io/nuget/dt/ArielEspinoza.Messenger)](https://www.nuget.org/packages/ArielEspinoza.Messenger)
[![License](https://img.shields.io/github/license/ArielEspinoza07/Messenger)](https://github.com/ArielEspinoza07/Messenger/blob/main/LICENSE)

A transport-agnostic message bus for .NET, integrated with `ArielEspinoza.Results`. A message is handled at once, or
sent to a queue and handled later by a worker, depending on routing. Retries, a failure queue, scheduled messages,
messages without overlapping and an outbox on Entity Framework Core come out of the box. Inspired by Symfony
Messenger, adapted to C# types.

Messenger delivers messages; it returns no business response. For request/response, use `ArielEspinoza.Cqrs`.

## Packages

| Package | Contents |
|---|---|
| `ArielEspinoza.Messenger` | The bus, routing, handlers, middleware, the worker with retries and a failure queue, the scheduler, messages without overlapping, the JSON serializer and an in-memory transport |
| `ArielEspinoza.Messenger.EntityFrameworkCore` | Queues in a table of your `DbContext`: an outbox, saved with your changes; the schedule state and the message locks |
| `ArielEspinoza.Messenger.Abstractions` | The contracts, to write your own transport, serializer, middleware, schedule store or lock store |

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

Keep `Program.cs` short: configure Messenger in an extension method. `QueueName.Async` holds the messages handled
later by a worker, and `QueueName.Failed` those that failed for good; every method below uses them when no queue is
named.

```csharp
using ArielEspinoza.Messenger;
using ArielEspinoza.Messenger.EntityFrameworkCore;

namespace MyApp.Messaging;

public static class MessagingServiceCollectionExtensions
{
    public static IServiceCollection AddAppMessenger(this IServiceCollection services) =>
        services.AddMessenger(messenger => messenger
            .AddHandlersFromAssemblies(typeof(MessagingServiceCollectionExtensions).Assembly)
            .AddEntityFrameworkCore<AppDbContext>() // the async and failed queues, the schedule state and the locks
            .Route<OrderPlaced>().Async()           // handled later, by the worker
            .FailureQueue()                         // keeps what failed for good in the failed queue
            .AddWorker());                          // consumes the async queue in this process
}
```

Map the Messenger tables in your `DbContext` and add a migration; Messenger never creates tables:

```csharp
protected override void OnModelCreating(ModelBuilder modelBuilder)
{
    modelBuilder.AddMessenger(); // messenger_messages, messenger_schedules and messenger_locks
}
```

```csharp
// Program.cs
builder.Services.AddDbContext<AppDbContext>(o => o.UseNpgsql(connectionString));
builder.Services.AddAppMessenger();
```

The worker and the failure queue stay explicit: an API and a worker service deployed apart configure the same
messages, and only the worker service calls `AddWorker()`. Without a failure queue, a message that failed for good is
dropped and logged.

Other queues are declared once, in a class of your own, and named where they are used:

```csharp
public static class AppQueues
{
    public static readonly QueueName Emails = new("emails");
}

messenger
    .AddEntityFrameworkCore<AppDbContext>([QueueName.Async, AppQueues.Emails, QueueName.Failed])
    .Route<SendWelcomeEmail>().To(AppQueues.Emails)
    .AddWorker()
    .AddWorker(AppQueues.Emails);
```

`AddMessenger` validates the configuration at startup: a route, the failure queue or a worker on a queue no transport
holds, a transport that is not registered, or a worker on the failure queue throws an `InvalidOperationException`
before the application serves a request.

### 3. Dispatch

Dispatch where you write, in the same unit of work as your changes. With the EF Core transport, the message is added
to the `DbContext` of the request, and your `SaveChangesAsync` saves it with your changes, in one transaction:

```csharp
public sealed class PlaceOrderAction(AppDbContext db, IMessageBus bus)
{
    public async Task<Result<Guid>> ExecuteAsync(PlaceOrder request, CancellationToken ct)
    {
        var order = Order.Place(request.CustomerEmail);
        db.Orders.Add(order);

        var dispatched = await bus.DispatchAsync(new OrderPlaced(order.Id, order.CustomerEmail), ct);
        if (dispatched.IsFailure)
            return dispatched.Error;

        await db.SaveChangesAsync(ct); // Saves the order and the message, in one transaction.
        return order.Id;
    }
}
```

```csharp
app.MapPost("/orders", async (PlaceOrder request, PlaceOrderAction placeOrder, CancellationToken ct) =>
    (await placeOrder.ExecuteAsync(request, ct)).Match(
        id => Results.Created($"/orders/{id}", id),
        failure => failure.ToProblemDetails())); // ArielEspinoza.Results.AspNetCore
```


The `Result` of `DispatchAsync` depends on the route:

- **Routed to a queue**: the transport accepted the message. Its handlers run later, in the worker.
- **Not routed**: the handlers ran in this call, in this DI scope, and their results are combined. Validation errors
  are aggregated; otherwise the first error wins.
- **Not routed and no handler**: a `Messenger.NoHandler` error, as it is almost always a missing configuration.

The codes of the errors Messenger itself returns are constants of `MessengerErrorCodes`, such as `NoHandler`,
`UnhandledException`, `SendFailed` and `AmbiguousRoute`, and those of the failed-message services below.

---

## Routing

Messages without a route are handled synchronously. Route by exact type, base class or interface; the most specific
route wins.

```csharp
messenger.Route<IDomainEvent>().Async();               // every domain event…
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

### Declared on the message

The alias, the route and [overlapping](#messages-without-overlapping) can be declared on the message itself, with
attributes of `ArielEspinoza.Messenger.Abstractions`, and read with `AddMessagesFromAssemblies`:

```csharp
[AsMessage("orders.placed", Queue = QueueName.AsyncValue)]
public sealed record OrderPlaced(Guid OrderId, string CustomerEmail);

[AsMessage(Queue = "async")] // every domain event, through the interface
public interface IDomainEvent;

[AsMessage("customers.sync", Queue = "async")]
[WithoutOverlapping(Key = nameof(CustomerId), LockFor = "00:30:00")]
public sealed record SyncCustomer(string CustomerId);
```

```csharp
messenger
    .AddHandlersFromAssemblies(typeof(Program).Assembly)
    .AddMessagesFromAssemblies(typeof(OrderPlaced).Assembly);
```

What is configured in code for the same type wins, whatever the order of the calls: a test or an environment can
route a message elsewhere, or handle it synchronously with `Sync()`, without touching the message. Attributes take
constants only, so queues are written as text (`QueueName.AsyncValue` holds `"async"`), a key is the name of a
property and durations are `TimeSpan` text; a key computed from several properties is declared in code. A queue that
no transport holds, an alias on an interface, a key that is not a property or a duration that cannot be read throws
at startup.

The attributes make the project of your messages reference the Abstractions package. Keep the configuration in code
instead when messages live in a domain that should not know about queues.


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
messenger.AddWorker(worker =>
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

## Failed messages

Three services review and reprocess the failure queue, one per kind of consumer:

| Service | For | Methods |
|---|---|---|
| `IFailedMessageReader` | Dashboards, health checks, alerts | `CountAsync`, `ListAsync` (most recent first), `FindAsync` |
| `IFailedMessageRetrier` | Operators, scheduled jobs | `RetryAsync`, `RetryAllAsync` |
| `IFailedMessageDiscarder` | Operators | `DiscardAsync`, `DiscardAllAsync` |

A `FailedMessage` carries the message, the error code and description, the queue it failed in, when it failed and how
many retries it had. A `FailedMessageFilter` selects messages by type (alias or type name) and error code.

**Retrying** sends the message back to the queue it failed in, with its retries starting over; handlers that finished
before the failure do not run again. Each message is reserved first, so two operators, or a double click, never send it
twice: the second gets a `FailedMessageInUse` conflict. A message that cannot be deserialized, or whose queue is no
longer registered, cannot be retried; discard it, or fix its type (with an alias, for example) and retry it.

Every method returns a `Result`, ready to become an HTTP response. Expose them in your own admin, with your own
authorization:

```csharp
var failed = app.MapGroup("/admin/failed-messages").RequireAuthorization("admin");

failed.MapGet("/", async (int? skip, int? take, string? errorCode, IFailedMessageReader reader, CancellationToken ct) =>
    (await reader.ListAsync(skip ?? 0, take ?? 50, new FailedMessageFilter { ErrorCode = errorCode }, ct)).ToHttpResult());

failed.MapPost("/{id}/retry", async (string id, IFailedMessageRetrier retrier, CancellationToken ct) =>
    (await retrier.RetryAsync(id, ct)).ToHttpResult());

failed.MapDelete("/{id}", async (string id, IFailedMessageDiscarder discarder, CancellationToken ct) =>
    (await discarder.DiscardAsync(id, ct)).ToHttpResult());
```

(`ToHttpResult` stands for your own mapping from `Result` to `IResult`.)

A [scheduled message](#scheduled-messages) can retry transient errors on its own; its handler only needs the retrier:

```csharp
public sealed record RetryGatewayTimeouts;

public sealed class RetryGatewayTimeoutsHandler(IFailedMessageRetrier retrier) : IMessageHandler<RetryGatewayTimeouts>
{
    public async Task<Result> HandleAsync(RetryGatewayTimeouts message, CancellationToken ct)
    {
        var retried = await retrier.RetryAllAsync(new FailedMessageFilter { ErrorCode = "Payments.GatewayTimeout" }, ct);
        return retried.IsSuccess ? Result.Success() : retried.Error;
    }
}
```

`RetryAllAsync` and `DiscardAllAsync` work in batches until no selected message is left. What they cannot retry stays
in the failure queue and is logged; what they did before a cancellation stays done.

The services need a failure queue whose transport can browse it (`IQueueBrowser`), as the EF Core transport does; the
in-memory transport and message brokers cannot. Resolving them otherwise throws an `InvalidOperationException` that
says why.

---

## Scheduled messages

`Schedule(...)` sends messages on a calendar, in the spirit of Laravel's scheduler, from inside your application: no
system cron and no extra process. Each call adds entries, so every module can schedule its own.

```csharp
messenger.Schedule(schedule =>
{
    schedule.UseTimeZone(TimeZoneInfo.FindSystemTimeZoneById("America/Costa_Rica")); // default UTC

    schedule.Send(new RetryGatewayTimeouts()).EveryMinutes(15);
    schedule.Send(new SendDailyDigest()).DailyAt(8, 0).Weekdays();
    schedule.Send(new PurgeOldOrders()).DailyAt(3, 0).InTimeZone(TimeZoneInfo.Utc);
    schedule.Send(new Reconcile()).Cron("0 */6 * * *");
});

messenger.Route<RetryGatewayTimeouts>().Async();
```

Each scheduled message goes through the bus, so **its route decides where it runs**. Route jobs to a queue: the
scheduler only sends them, and the worker gives them retries and the failure queue. An unrouted message runs its
handlers inside the scheduler, where a failure is logged and not retried.

Frequencies follow the calendar, not a timer: `Hourly()` runs at minute 0 of every hour, whatever time the application
started. An entry has one frequency:

| Frequency | Runs |
|---|---|
| `EverySeconds(n)`, `EveryMinutes(n)`, `EveryHours(n)` | Every `n` units; `n` must divide 60 (24 for hours), so runs stay evenly spaced |
| `Hourly()`, `HourlyAt(minute)` | Every hour |
| `Daily()`, `DailyAt(hour, minute)` | Every day; `Daily()` at midnight |
| `Weekly()`, `WeeklyOn(day, hour, minute)` | Every week; `Weekly()` on Sunday at midnight |
| `Monthly()`, `MonthlyOn(day, hour, minute)`, `LastDayOfMonth(hour, minute)` | Every month; `Monthly()` on the 1st at midnight |
| `Cron("...")` | A cron expression: five fields, or six with seconds first |

Constraints narrow it down: `Weekdays()`, `Weekends()` and `On(DayOfWeek...)` with frequencies up to daily, and
`Between(start, end)` with any of them (`EveryMinutes(5).Between(new(8, 30), new(17, 0))`; a start after the end spans
midnight). An entry without a frequency, with two, or with days of the week that do not fit its frequency throws at
startup, as does an invalid cron expression.

Cron expressions are evaluated by [Cronos](https://github.com/HangfireIO/Cronos). When an expression sets both the day
of the month and the day of the week, both must match, unlike Linux cron, which runs when either does: `0 0 1 * 1-5`
runs on the 1st only when it falls on a weekday. For the first weekday of the month, write `0 0 1W * *`.

### Messages built for each run

`Send(message)` sends the same instance every time, which suits messages without data. Messages that need the time
they run for take a factory, which receives a `ScheduledRun`:

```csharp
schedule.Send(run => new SyncChanges(Since: run.PreviousAt, Until: run.ScheduledAt))
    .Hourly()
    .OnMissedRuns(MissedRuns.RunAll);
```

`ScheduledAt` is the occurrence, in the entry's time zone, not the current time: a missed run caught up later keeps its
own time. `PreviousAt` is the occurrence before it by the calendar. Handlers read the same through the
`ScheduledStamp` of the envelope, with `IMessageContext`.

### State, missed runs and several servers

The scheduler keeps the last occurrence of each entry in a store. By default the store is in memory: each occurrence
is sent once per process, and a restart forgets everything. Keep it in your `DbContext` instead, so missed runs are
caught up after a restart and each occurrence is sent once across every server that runs the schedule.
`AddEntityFrameworkCore<AppDbContext>()` already does; to keep only the schedule state there:

```csharp
messenger.AddEntityFrameworkCoreScheduleStore<AppDbContext>();

// In AppDbContext.OnModelCreating, then add a migration:
modelBuilder.AddMessengerSchedules(); // table "messenger_schedules"
```

Each occurrence is claimed in the store and confirmed only after its message is sent; a failed send is tried again.
When the message is routed to the EF Core transport of the same `DbContext`, the claim and the message are saved in
one transaction. Delivery is at least once, as everywhere in Messenger.

What an entry does with the occurrences missed while no scheduler ran is set per entry with `OnMissedRuns(...)`:

| `MissedRuns` | Missed occurrences |
|---|---|
| `RunLast` (default) | The last one runs, once |
| `RunAll` | Every one runs, oldest first. Use it with `PreviousAt` windows, which otherwise leave gaps |
| `Skip` | None; the entry continues at its next occurrence |

A new entry catches up nothing: it starts at its next occurrence. The state belongs to the entry's name, by default
the message alias (or type name) and the cron expression, so changing the frequency starts the entry over. Name it to
keep its state, or to schedule one message twice; duplicate names throw at startup:

```csharp
schedule.Send(new PurgeOldOrders()).DailyAt(3, 0).Named("purge-old-orders");
```

The scheduler does not stop two runs of one message from overlapping: a job slower than its frequency, on a queue with
several workers or `Concurrency` above 1, may run twice at once. Declare it
[without overlapping](#messages-without-overlapping), with `WhenLocked.Discard` so a run is skipped while the previous
one is still going.

---

## Messages without overlapping

`WithoutOverlapping<T>()` keeps two messages of a type from being handled at the same time. With a key, only messages
with the same key exclude each other; the others run in parallel. Every message is still queued: what is excluded is
handling them at once, not sending them.

```csharp
messenger
    .WithoutOverlapping<GenerateReport>(o => o.WhenLocked = WhenLocked.Discard) // one at a time, whatever the message
    .WithoutOverlapping<SyncCustomer>(m => m.CustomerId)                        // one at a time per customer
    .WithoutOverlapping<ImportFeed>(m => m.FeedId, o => o.LockFor = TimeSpan.FromMinutes(30));
```

Or on the message, with `[WithoutOverlapping(Key = nameof(FeedId), LockFor = "00:30:00")]`; see
[Declared on the message](#declared-on-the-message).

The lock is taken before any handle middleware runs and released when the handlers finish, whatever the outcome. Its
key is the message alias (or full type name), plus the message key: `SyncCustomer:42`. An empty key is an error.

While another message with the same key is handled:

| `WhenLocked` | In the worker |
|---|---|
| `Delay` (default) | The message goes back to its queue, delivered again after `DelayWhenLocked` (10 s by default). It is not a retry: its retry count does not change |
| `Discard` | The message is acknowledged without being handled, and logged. For runs that the run in progress makes unnecessary, such as scheduled reports |

A message dispatched synchronously fails with `Messenger.Overlapping` (`ErrorType.Conflict`) in both cases: it cannot
wait, and discarding it would tell the caller the work was done. A delayed message goes to the end of its queue, so
arrival order is lost; with `Concurrency` 1 and a single worker, nothing overlaps in the first place.

The lock lasts one delivery: a failure releases it before the retry, which takes it again. It expires after `LockFor`
(1 hour by default), so a process that crashes does not hold its key forever. Set it above the longest handling of the
message: a handling that outlasts it is logged as a warning, as another message with the same key may have run
meanwhile.

By default, locks are kept in memory: they exclude messages within one process, whatever its workers and concurrency.
With several servers, keep them in your `DbContext`. `AddEntityFrameworkCore<AppDbContext>()` already does; to keep only
the locks there:

```csharp
messenger.AddEntityFrameworkCoreLockStore<AppDbContext>();

// In AppDbContext.OnModelCreating, then add a migration:
modelBuilder.AddMessengerLocks(); // table "messenger_locks"
```

Each lock is saved at once, in a `DbContext` of its own, outside the transaction of the handler, so every server sees
it. Expiry uses each server's clock: keep them in sync.


---

## Entity Framework Core: the outbox

The EF Core transport stores queued messages in a table of your `DbContext`. Dispatching a routed message adds a row
to the `DbContext` of the request, without saving it: your `SaveChangesAsync` saves it with your changes, in the same
transaction. If the save fails, no message exists; **if you never call `SaveChangesAsync`, nothing is sent.**

It works with any relational provider: messages are reserved with a conditional update, without provider-specific
SQL. The transport and the schedule store are tested on SQLite, PostgreSQL and SQL Server, including readers competing
for the same messages.

`AddEntityFrameworkCore<AppDbContext>()` keeps everything Messenger stores in your `DbContext`: the queues, the
schedule state and the message locks. Map the tables in your model, then add a migration as for any other table;
Messenger never creates tables:

```csharp
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddMessenger(); // messenger_messages, messenger_schedules and messenger_locks; the schema is optional
    }
}
```

```bash
dotnet ef migrations add AddMessenger
```

To keep only some of them, add the parts: `AddEntityFrameworkCoreTransport<AppDbContext>()`,
`AddEntityFrameworkCoreScheduleStore<AppDbContext>()` and `AddEntityFrameworkCoreLockStore<AppDbContext>()`, mapped by
`AddMessengerMessages()`, `AddMessengerSchedules()` and `AddMessengerLocks()`, whose table name and schema are optional
parameters.

Every queue of the transport shares the table. Workers poll it, reserve each message with a conditional update
(no provider-specific locking: it works the same on SQL Server, PostgreSQL, MySQL and SQLite) and delete it once
handled. The `MessageType` and `ErrorCode` columns (the latter set only on failed messages) make the failure queue easy
to filter and to read with plain SQL.

```csharp
messenger.AddEntityFrameworkCore<AppDbContext>(transport =>
{
    transport.PollingInterval = TimeSpan.FromSeconds(2); // wait when a queue is empty; default 1 s
    transport.LockDuration = TimeSpan.FromMinutes(10);   // reservation of a received message; default 5 min
    transport.BatchSize = 20;                            // messages read per query; default 10
});
```

Keep `LockDuration` longer than your slowest handler: when a reservation expires, another worker may take the same
message. The reservation also brings back the messages of a worker that crashed.

A message that cannot be deserialized (a renamed class without an alias, for example) is logged and moved, as it is,
to the failure queue, with the error code `Messenger.NotDeserializable`. Without a failure queue, it stays in its queue
and is never delivered again, so you can inspect it.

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
    .AddInMemoryTransport()
    .Route<OrderPlaced>().Async()
    .AddWorker());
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
- `IQueueBrowser`, optional, lets the failed-message services count, list, find, reserve and delete messages in the
  failure queue. Implement it when your technology can browse a queue.
- `MessengerQueues` gives the failure queue, to set aside what cannot be deserialized.

Register it with an extension method on `MessengerBuilder`:

```csharp
public static MessengerBuilder AddMyTransport(this MessengerBuilder messenger, params QueueName[] queues)
{
    messenger.Services.TryAddSingleton<MyTransport>();
    return messenger.AddTransport<MyTransport>(queues);
}
```

A schedule store for another database implements `IScheduleStateStore`: reading an entry's last run, and claiming an
occurrence only while the last run is still the one the scheduler read. The `IScheduleClaim` it returns becomes
permanent on `CompleteAsync`, and is reverted when disposed without it. Register it in the service collection inside
`AddMessenger`, with the lifetime it needs; it replaces the in-memory store.

A lock store implements `IMessageLockStore`: acquiring a key only while no lock that has not expired holds it, with
an owner of its own. The `IMessageLock` it returns releases the key only for that owner, and reports `false` when the
lock had expired. Register it the same way; it replaces the in-memory store.

## License

[MIT](LICENSE)
