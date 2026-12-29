using Microsoft.EntityFrameworkCore;

namespace ArielEspinoza.Messenger.EntityFrameworkCore;

/// <summary>Adds the Messenger tables to an Entity Framework Core model.</summary>
public static class MessengerModelBuilderExtensions
{
    internal const int MaxMessageTypeLength = 500;
    internal const int MaxErrorCodeLength = 200;
    internal const int MaxScheduleNameLength = 200;
    internal const int MaxLockKeyLength = 200;

    /// <summary>
    /// Maps every Messenger table: the queued messages (<c>messenger_messages</c>), the schedule state
    /// (<c>messenger_schedules</c>) and the message locks (<c>messenger_locks</c>). Call it from <c>OnModelCreating</c>
    /// of the application's <see cref="DbContext"/>, then add a migration: Messenger never creates tables itself. Call
    /// <see cref="AddMessengerMessages"/>, <see cref="AddMessengerSchedules"/> or <see cref="AddMessengerLocks"/>
    /// instead to map only some of them, or to name them.
    /// </summary>
    /// <param name="modelBuilder">The model builder.</param>
    /// <param name="schema">The schema of the tables, or <see langword="null"/> for the default one.</param>
    /// <returns>The same <paramref name="modelBuilder"/>, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="modelBuilder"/> is <see langword="null"/>.</exception>
    public static ModelBuilder AddMessenger(this ModelBuilder modelBuilder, string? schema = null) =>
        modelBuilder
            .AddMessengerMessages(schema: schema)
            .AddMessengerSchedules(schema: schema)
            .AddMessengerLocks(schema: schema);

    /// <summary>
    /// Maps the table that holds the queued messages. Call it from <c>OnModelCreating</c> of the application's
    /// <see cref="DbContext"/>, then add a migration: Messenger never creates tables itself.
    /// </summary>
    /// <param name="modelBuilder">The model builder.</param>
    /// <param name="tableName">The table name.</param>
    /// <param name="schema">The schema, or <see langword="null"/> for the default one.</param>
    /// <returns>The same <paramref name="modelBuilder"/>, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="modelBuilder"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="tableName"/> is empty.</exception>
    public static ModelBuilder AddMessengerMessages(
        this ModelBuilder modelBuilder,
        string tableName = "messenger_messages",
        string? schema = null)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);

        modelBuilder.Entity<MessengerMessage>(message =>
        {
            message.ToTable(tableName, schema);
            message.HasKey(m => m.Id);
            message.Property(m => m.Id).ValueGeneratedOnAdd();
            message.Property(m => m.QueueName).HasMaxLength(80).IsRequired();
            message.Property(m => m.MessageType).HasMaxLength(MaxMessageTypeLength).IsRequired();
            message.Property(m => m.ErrorCode).HasMaxLength(MaxErrorCodeLength);
            message.Property(m => m.Body).IsRequired();
            message.Property(m => m.Headers).IsRequired();
            message.HasIndex(m => new { m.QueueName, m.AvailableAt, m.Id });
            message.HasIndex(m => new { m.QueueName, m.MessageType });
            message.HasIndex(m => new { m.QueueName, m.ErrorCode });
        });

        return modelBuilder;
    }

    /// <summary>
    /// Maps the table that holds the last run of each schedule entry, used by <c>AddEntityFrameworkCoreScheduleStore</c>.
    /// Call it from <c>OnModelCreating</c> of the application's <see cref="DbContext"/>, then add a migration: Messenger
    /// never creates tables itself.
    /// </summary>
    /// <param name="modelBuilder">The model builder.</param>
    /// <param name="tableName">The table name.</param>
    /// <param name="schema">The schema, or <see langword="null"/> for the default one.</param>
    /// <returns>The same <paramref name="modelBuilder"/>, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="modelBuilder"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="tableName"/> is empty.</exception>
    public static ModelBuilder AddMessengerSchedules(
        this ModelBuilder modelBuilder,
        string tableName = "messenger_schedules",
        string? schema = null)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);

        modelBuilder.Entity<MessengerSchedule>(schedule =>
        {
            schedule.ToTable(tableName, schema);
            schedule.HasKey(s => s.Name);
            schedule.Property(s => s.Name).HasMaxLength(MaxScheduleNameLength);
        });

        return modelBuilder;
    }

    /// <summary>
    /// Maps the table that holds the locks of the messages declared with <c>WithoutOverlapping</c>, used by
    /// <c>AddEntityFrameworkCoreLockStore</c>. Call it from <c>OnModelCreating</c> of the application's
    /// <see cref="DbContext"/>, then add a migration: Messenger never creates tables itself.
    /// </summary>
    /// <param name="modelBuilder">The model builder.</param>
    /// <param name="tableName">The table name.</param>
    /// <param name="schema">The schema, or <see langword="null"/> for the default one.</param>
    /// <returns>The same <paramref name="modelBuilder"/>, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="modelBuilder"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="tableName"/> is empty.</exception>
    public static ModelBuilder AddMessengerLocks(
        this ModelBuilder modelBuilder,
        string tableName = "messenger_locks",
        string? schema = null)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);

        modelBuilder.Entity<MessengerLock>(messageLock =>
        {
            messageLock.ToTable(tableName, schema);
            messageLock.HasKey(l => l.Key);
            messageLock.Property(l => l.Key).HasMaxLength(MaxLockKeyLength);
        });

        return modelBuilder;
    }
}