using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Messenger.Scheduling;

using Cronos;

namespace ArielEspinoza.Messenger;

/// <summary>
/// Sets when a scheduled message is sent: one frequency, optional constraints, and how the entry is identified and
/// catches up. Frequencies follow the calendar, not a timer: <see cref="Hourly"/> runs at minute 0 of every hour,
/// whatever time the application started.
/// </summary>
public sealed class ScheduleEntryBuilder
{
    private static readonly int[] SecondsAndMinutes = [1, 2, 3, 4, 5, 6, 10, 12, 15, 20, 30];
    private static readonly int[] Hours = [1, 2, 3, 4, 6, 8, 12];

    private readonly Type _messageType;
    private readonly Func<ScheduledRun, object?> _factory;

    // A frequency is either six generated fields (seconds first) or the expression given to Cron(...).
    private string[]? _fields;
    private string? _cron;
    private CronExpression? _cronExpression;
    private string? _frequency;
    private bool _allowsDays;

    private string? _days;
    private string? _daysMethod;
    private TimeOnly? _from;
    private TimeOnly? _to;
    private string? _name;
    private MissedRuns? _missedRuns;
    private TimeZoneInfo? _timeZone;

    internal ScheduleEntryBuilder(Type messageType, Func<ScheduledRun, object?> factory)
    {
        _messageType = messageType;
        _factory = factory;
    }

    /// <summary>Sends the message every <paramref name="seconds"/> seconds, from second 0 of each minute.</summary>
    /// <param name="seconds">A divisor of 60 below it: 1, 2, 3, 4, 5, 6, 10, 12, 15, 20 or 30.</param>
    /// <returns>The entry builder, for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="seconds"/> does not divide 60.</exception>
    /// <exception cref="InvalidOperationException">The entry already has a frequency.</exception>
    public ScheduleEntryBuilder EverySeconds(int seconds)
    {
        EnsureDivisor(seconds, SecondsAndMinutes, 60, "seconds", nameof(seconds));
        return Frequency($"EverySeconds({seconds})", allowsDays: true, $"*/{seconds}", "*", "*", "*", "*", "*");
    }

    /// <summary>Sends the message every <paramref name="minutes"/> minutes, from minute 0 of each hour.</summary>
    /// <param name="minutes">A divisor of 60 below it: 1, 2, 3, 4, 5, 6, 10, 12, 15, 20 or 30.</param>
    /// <returns>The entry builder, for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="minutes"/> does not divide 60.</exception>
    /// <exception cref="InvalidOperationException">The entry already has a frequency.</exception>
    public ScheduleEntryBuilder EveryMinutes(int minutes)
    {
        EnsureDivisor(minutes, SecondsAndMinutes, 60, "minutes", nameof(minutes));
        return Frequency($"EveryMinutes({minutes})", allowsDays: true, "0", $"*/{minutes}", "*", "*", "*", "*");
    }

    /// <summary>Sends the message every <paramref name="hours"/> hours, from midnight.</summary>
    /// <param name="hours">A divisor of 24 below it: 1, 2, 3, 4, 6, 8 or 12.</param>
    /// <returns>The entry builder, for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="hours"/> does not divide 24.</exception>
    /// <exception cref="InvalidOperationException">The entry already has a frequency.</exception>
    public ScheduleEntryBuilder EveryHours(int hours)
    {
        EnsureDivisor(hours, Hours, 24, "hours", nameof(hours));
        return Frequency($"EveryHours({hours})", allowsDays: true, "0", "0", $"*/{hours}", "*", "*", "*");
    }

    /// <summary>Sends the message at minute 0 of every hour.</summary>
    /// <returns>The entry builder, for chaining.</returns>
    /// <exception cref="InvalidOperationException">The entry already has a frequency.</exception>
    public ScheduleEntryBuilder Hourly() => HourlyAt(0);

    /// <summary>Sends the message every hour, at <paramref name="minute"/>.</summary>
    /// <param name="minute">The minute, from 0 to 59.</param>
    /// <returns>The entry builder, for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="minute"/> is out of range.</exception>
    /// <exception cref="InvalidOperationException">The entry already has a frequency.</exception>
    public ScheduleEntryBuilder HourlyAt(int minute)
    {
        EnsureMinute(minute);
        return Frequency($"HourlyAt({minute})", allowsDays: true, "0", $"{minute}", "*", "*", "*", "*");
    }

    /// <summary>Sends the message every day at midnight.</summary>
    /// <returns>The entry builder, for chaining.</returns>
    /// <exception cref="InvalidOperationException">The entry already has a frequency.</exception>
    public ScheduleEntryBuilder Daily() => DailyAt(0, 0);

    /// <summary>Sends the message every day at <paramref name="hour"/>:<paramref name="minute"/>.</summary>
    /// <param name="hour">The hour, from 0 to 23.</param>
    /// <param name="minute">The minute, from 0 to 59.</param>
    /// <returns>The entry builder, for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="hour"/> or <paramref name="minute"/> is out of range.</exception>
    /// <exception cref="InvalidOperationException">The entry already has a frequency.</exception>
    public ScheduleEntryBuilder DailyAt(int hour, int minute)
    {
        EnsureTime(hour, minute);
        return Frequency($"DailyAt({hour}, {minute})", allowsDays: true, "0", $"{minute}", $"{hour}", "*", "*", "*");
    }

    /// <summary>Sends the message every Sunday at midnight.</summary>
    /// <returns>The entry builder, for chaining.</returns>
    /// <exception cref="InvalidOperationException">The entry already has a frequency or days of the week.</exception>
    public ScheduleEntryBuilder Weekly() => WeeklyOn(DayOfWeek.Sunday, 0, 0);

    /// <summary>Sends the message every week on <paramref name="day"/> at <paramref name="hour"/>:<paramref name="minute"/>.</summary>
    /// <param name="day">The day of the week.</param>
    /// <param name="hour">The hour, from 0 to 23.</param>
    /// <param name="minute">The minute, from 0 to 59.</param>
    /// <returns>The entry builder, for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">An argument is out of range.</exception>
    /// <exception cref="InvalidOperationException">The entry already has a frequency or days of the week.</exception>
    public ScheduleEntryBuilder WeeklyOn(DayOfWeek day, int hour, int minute)
    {
        EnsureDay(day, nameof(day));
        EnsureTime(hour, minute);
        return Frequency($"WeeklyOn({day}, {hour}, {minute})", allowsDays: false, "0", $"{minute}", $"{hour}", "*", "*", $"{(int)day}");
    }

    /// <summary>Sends the message on the first day of every month at midnight.</summary>
    /// <returns>The entry builder, for chaining.</returns>
    /// <exception cref="InvalidOperationException">The entry already has a frequency or days of the week.</exception>
    public ScheduleEntryBuilder Monthly() => MonthlyOn(1, 0, 0);

    /// <summary>
    /// Sends the message every month on <paramref name="day"/> at <paramref name="hour"/>:<paramref name="minute"/>.
    /// Months without that day are skipped; use <see cref="LastDayOfMonth"/> for the end of the month.
    /// </summary>
    /// <param name="day">The day of the month, from 1 to 31.</param>
    /// <param name="hour">The hour, from 0 to 23.</param>
    /// <param name="minute">The minute, from 0 to 59.</param>
    /// <returns>The entry builder, for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">An argument is out of range.</exception>
    /// <exception cref="InvalidOperationException">The entry already has a frequency or days of the week.</exception>
    public ScheduleEntryBuilder MonthlyOn(int day, int hour, int minute)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(day, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(day, 31);
        EnsureTime(hour, minute);
        return Frequency($"MonthlyOn({day}, {hour}, {minute})", allowsDays: false, "0", $"{minute}", $"{hour}", $"{day}", "*", "*");
    }

    /// <summary>Sends the message on the last day of every month at <paramref name="hour"/>:<paramref name="minute"/>.</summary>
    /// <param name="hour">The hour, from 0 to 23.</param>
    /// <param name="minute">The minute, from 0 to 59.</param>
    /// <returns>The entry builder, for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="hour"/> or <paramref name="minute"/> is out of range.</exception>
    /// <exception cref="InvalidOperationException">The entry already has a frequency or days of the week.</exception>
    public ScheduleEntryBuilder LastDayOfMonth(int hour, int minute)
    {
        EnsureTime(hour, minute);
        return Frequency($"LastDayOfMonth({hour}, {minute})", allowsDays: false, "0", $"{minute}", $"{hour}", "L", "*", "*");
    }

    /// <summary>
    /// Sends the message on a cron expression: five fields (minute, hour, day of month, month, day of week) or six,
    /// with seconds first.
    /// </summary>
    /// <param name="expression">The cron expression, such as <c>0 */6 * * *</c>.</param>
    /// <returns>The entry builder, for chaining.</returns>
    /// <exception cref="ArgumentException"><paramref name="expression"/> is empty or not a valid cron expression.</exception>
    /// <exception cref="InvalidOperationException">The entry already has a frequency or days of the week.</exception>
    public ScheduleEntryBuilder Cron(string expression)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);

        var fieldCount = expression.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        if (fieldCount is not (5 or 6))
            throw new ArgumentException(
                $"'{expression}' is not a valid cron expression: it needs five fields, or six with seconds first.",
                nameof(expression));

        CronExpression parsed;
        try
        {
            parsed = CronExpression.Parse(expression, fieldCount == 6 ? CronFormat.IncludeSeconds : CronFormat.Standard);
        }
        catch (CronFormatException exception)
        {
            throw new ArgumentException(
                $"'{expression}' is not a valid cron expression: {exception.Message}", nameof(expression), exception);
        }

        Frequency($"Cron(\"{expression}\")", allowsDays: false);
        _cron = expression;
        _cronExpression = parsed;
        return this;
    }

    /// <summary>Limits the entry to Monday to Friday.</summary>
    /// <returns>The entry builder, for chaining.</returns>
    /// <exception cref="InvalidOperationException">
    /// The entry already has days of the week, or its frequency does not combine with them (weekly, monthly or cron).
    /// </exception>
    public ScheduleEntryBuilder Weekdays() => Days("Weekdays()", "1-5");

    /// <summary>Limits the entry to Saturday and Sunday.</summary>
    /// <returns>The entry builder, for chaining.</returns>
    /// <exception cref="InvalidOperationException">
    /// The entry already has days of the week, or its frequency does not combine with them (weekly, monthly or cron).
    /// </exception>
    public ScheduleEntryBuilder Weekends() => Days("Weekends()", "0,6");

    /// <summary>Limits the entry to <paramref name="days"/>.</summary>
    /// <param name="days">The days of the week.</param>
    /// <returns>The entry builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="days"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="days"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A day is not a day of the week.</exception>
    /// <exception cref="InvalidOperationException">
    /// The entry already has days of the week, or its frequency does not combine with them (weekly, monthly or cron).
    /// </exception>
    public ScheduleEntryBuilder On(params DayOfWeek[] days)
    {
        ArgumentNullException.ThrowIfNull(days);
        if (days.Length == 0)
            throw new ArgumentException("Give at least one day of the week.", nameof(days));

        foreach (var day in days)
            EnsureDay(day, nameof(days));

        var field = string.Join(",", days.Distinct().Order().Select(d => (int)d));
        return Days($"On({string.Join(", ", days)})", field);
    }

    /// <summary>
    /// Limits the entry to occurrences between <paramref name="start"/> and <paramref name="end"/>, both included, in
    /// the entry's time zone. A start after the end spans midnight, such as 22:00 to 06:00.
    /// </summary>
    /// <param name="start">The first time of day.</param>
    /// <param name="end">The last time of day.</param>
    /// <returns>The entry builder, for chaining.</returns>
    /// <exception cref="ArgumentException"><paramref name="start"/> equals <paramref name="end"/>.</exception>
    /// <exception cref="InvalidOperationException">The entry already has a time range.</exception>
    public ScheduleEntryBuilder Between(TimeOnly start, TimeOnly end)
    {
        if (start == end)
            throw new ArgumentException($"The time range starts and ends at {start}; give two different times.", nameof(end));

        if (_from is not null)
            throw Already($"a time range ({_from} to {_to})");

        _from = start;
        _to = end;
        return this;
    }

    /// <summary>
    /// Names the entry. The name keeps its state (last run, missed runs) across deploys and servers; without it, the
    /// name is the message alias or type name and the cron expression, so changing the frequency starts the entry over.
    /// Two entries of the same message and frequency need different names.
    /// </summary>
    /// <param name="name">A stable name, such as <c>purge-old-messages</c>.</param>
    /// <returns>The entry builder, for chaining.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty.</exception>
    /// <exception cref="InvalidOperationException">The entry already has a name.</exception>
    public ScheduleEntryBuilder Named(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (_name is not null)
            throw Already($"the name '{_name}'");

        _name = name;
        return this;
    }

    /// <summary>
    /// Sets what the entry does with occurrences missed while no scheduler was running; <see cref="MissedRuns.RunLast"/>
    /// by default. Windows built from <see cref="ScheduledRun.PreviousAt"/> need <see cref="MissedRuns.RunAll"/>.
    /// </summary>
    /// <param name="missedRuns">The policy.</param>
    /// <returns>The entry builder, for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="missedRuns"/> is not a defined value.</exception>
    /// <exception cref="InvalidOperationException">The policy is already set.</exception>
    public ScheduleEntryBuilder OnMissedRuns(MissedRuns missedRuns)
    {
        if (!Enum.IsDefined(missedRuns))
            throw new ArgumentOutOfRangeException(nameof(missedRuns), missedRuns, "Not a defined missed runs policy.");

        if (_missedRuns is not null)
            throw Already($"a missed runs policy ({_missedRuns})");

        _missedRuns = missedRuns;
        return this;
    }

    /// <summary>Evaluates the entry in <paramref name="timeZone"/>, instead of the schedule's time zone.</summary>
    /// <param name="timeZone">The time zone.</param>
    /// <returns>The entry builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="timeZone"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The entry already has a time zone.</exception>
    public ScheduleEntryBuilder InTimeZone(TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        if (_timeZone is not null)
            throw Already($"the time zone '{_timeZone.Id}'");

        _timeZone = timeZone;
        return this;
    }

    internal ScheduleEntry Build(TimeZoneInfo scheduleTimeZone, IReadOnlyDictionary<Type, string> aliases)
    {
        if (_frequency is null)
            throw new InvalidOperationException(
                $"The schedule entry of '{_messageType.Name}' has no frequency; give it one, such as Hourly() or Cron(...).");

        string expression;
        CronExpression cron;
        if (_cron is not null)
        {
            expression = _cron;
            cron = _cronExpression!;
        }
        else
        {
            var fields = (string[])_fields!.Clone();
            if (_days is not null)
                fields[5] = _days;

            expression = string.Join(' ', fields);
            cron = CronExpression.Parse(expression, CronFormat.IncludeSeconds);
        }

        var messageName = aliases.TryGetValue(_messageType, out var alias) ? alias : _messageType.FullName ?? _messageType.Name;

        return new ScheduleEntry(
            _name ?? $"{messageName} {expression}",
            _messageType,
            expression,
            cron,
            _timeZone ?? scheduleTimeZone,
            _from,
            _to,
            _missedRuns ?? MissedRuns.RunLast,
            _factory);
    }

    private ScheduleEntryBuilder Frequency(string method, bool allowsDays, params string[] fields)
    {
        if (_frequency is not null)
            throw Already($"the frequency {_frequency}");

        if (_daysMethod is not null && !allowsDays)
            throw DaysDoNotCombine(method);

        _frequency = method;
        _allowsDays = allowsDays;
        _fields = fields.Length == 0 ? null : fields;
        return this;
    }

    private ScheduleEntryBuilder Days(string method, string field)
    {
        if (_daysMethod is not null)
            throw Already($"the days {_daysMethod}");

        if (_frequency is not null && !_allowsDays)
            throw DaysDoNotCombine(_frequency);

        _daysMethod = method;
        _days = field;
        return this;
    }

    private InvalidOperationException Already(string what) =>
        new($"The schedule entry of '{_messageType.Name}' already has {what}.");

    private InvalidOperationException DaysDoNotCombine(string frequency) =>
        new($"The schedule entry of '{_messageType.Name}' cannot combine {frequency} with days of the week: they combine "
            + "with frequencies up to daily. Write the days in the cron expression instead.");

    private static void EnsureDivisor(int value, int[] allowed, int of, string unit, string paramName)
    {
        if (!allowed.Contains(value))
            throw new ArgumentOutOfRangeException(
                paramName,
                value,
                $"Every {value} {unit} does not divide {of} evenly, so the runs would not be evenly spaced. "
                + $"Use {string.Join(", ", allowed)}, or Cron(...).");
    }

    private static void EnsureMinute(int minute)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minute);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(minute, 59);
    }

    private static void EnsureTime(int hour, int minute)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(hour);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(hour, 23);
        EnsureMinute(minute);
    }

    private static void EnsureDay(DayOfWeek day, string paramName)
    {
        if (!Enum.IsDefined(day))
            throw new ArgumentOutOfRangeException(paramName, day, "Not a day of the week.");
    }
}