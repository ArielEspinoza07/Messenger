using ArielEspinoza.Messenger.Abstractions;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace ArielEspinoza.Messenger.EntityFrameworkCore;

// Scoped. A claim opens a transaction on the application's DbContext and runs a conditional update (or an insert for
// an entry that never ran), so concurrent schedulers cannot both win. The scheduler sends the message in the same
// scope: with the Entity Framework Core transport, the message is saved inside that transaction, and completing the
// claim commits both.
internal sealed class EntityFrameworkCoreScheduleStateStore<TContext>(TContext context) : IScheduleStateStore
    where TContext : DbContext
{
    private DbSet<MessengerSchedule> Schedules => context.Set<MessengerSchedule>();

    public async Task<DateTimeOffset?> GetLastRunAsync(string name, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var lastRuns = await Schedules.AsNoTracking()
            .Where(s => s.Name == name)
            .Select(s => s.LastRunAt)
            .ToListAsync(ct);

        return lastRuns.Count == 0 ? null : new DateTimeOffset(DateTime.SpecifyKind(lastRuns[0], DateTimeKind.Utc));
    }

    public async Task<IScheduleClaim?> TryClaimAsync(string name, DateTimeOffset? previous, DateTimeOffset occurrence, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Length > MessengerModelBuilderExtensions.MaxScheduleNameLength)
            throw new InvalidOperationException(
                $"The schedule entry name '{name}' is longer than {MessengerModelBuilderExtensions.MaxScheduleNameLength} "
                + "characters; give the entry a shorter name with Named(...).");

        // Joins a transaction the caller already started; then the caller commits or rolls it back.
        var transaction = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(ct)
            : null;

        try
        {
            var claimed = previous is { } last
                ? await UpdateAsync(name, last.UtcDateTime, occurrence.UtcDateTime, ct)
                : await InsertAsync(name, occurrence.UtcDateTime, ct);

            if (claimed)
                return new Claim(transaction);

            if (transaction is not null)
                await transaction.DisposeAsync();

            return null;
        }
        catch
        {
            if (transaction is not null)
                await transaction.DisposeAsync();

            throw;
        }
    }

    private async Task<bool> UpdateAsync(string name, DateTime previous, DateTime occurrence, CancellationToken ct)
    {
        var updated = await Schedules
            .Where(s => s.Name == name && s.LastRunAt == previous)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastRunAt, occurrence), ct);

        return updated == 1;
    }

    // Another scheduler inserting the same entry first makes the primary key reject this one.
    private async Task<bool> InsertAsync(string name, DateTime occurrence, CancellationToken ct)
    {
        var entry = Schedules.Add(new MessengerSchedule { Name = name, LastRunAt = occurrence });
        try
        {
            await context.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            entry.State = EntityState.Detached;
            return false;
        }
    }

    // Disposing an uncommitted transaction rolls it back.
    private sealed class Claim(IDbContextTransaction? transaction) : IScheduleClaim
    {
        public async Task CompleteAsync(CancellationToken ct = default)
        {
            if (transaction is not null)
                await transaction.CommitAsync(ct);
        }

        public ValueTask DisposeAsync() => transaction?.DisposeAsync() ?? ValueTask.CompletedTask;
    }
}