using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Messenger.Scheduling;

using Microsoft.Extensions.DependencyInjection;

namespace ArielEspinoza.Messenger.Tests;

public sealed class ScheduleTests
{
    public sealed record Purge;

    public sealed record SyncChanges(DateTimeOffset? Since, DateTimeOffset Until);

    private static readonly TimeZoneInfo CostaRica = TimeZoneInfo.CreateCustomTimeZone("Costa Rica", TimeSpan.FromHours(-6), "Costa Rica", "Costa Rica");

    private static IReadOnlyList<ScheduleEntry> Schedule(Action<MessengerBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddMessenger(configure);
        return services.BuildServiceProvider().GetRequiredService<MessengerConfiguration>().Schedule;
    }

    private static ScheduleEntry Entry(Action<ScheduleEntryBuilder> configure) =>
        Assert.Single(Schedule(m => m.Schedule(s => configure(s.Send(new Purge())))));

    public static TheoryData<Action<ScheduleEntryBuilder>, string> Frequencies => new()
    {
        { e => e.EverySeconds(30), "*/30 * * * * *" },
        { e => e.EveryMinutes(15), "0 */15 * * * *" },
        { e => e.EveryHours(6), "0 0 */6 * * *" },
        { e => e.Hourly(), "0 0 * * * *" },
        { e => e.HourlyAt(17), "0 17 * * * *" },
        { e => e.Daily(), "0 0 0 * * *" },
        { e => e.DailyAt(3, 30), "0 30 3 * * *" },
        { e => e.Weekly(), "0 0 0 * * 0" },
        { e => e.WeeklyOn(DayOfWeek.Monday, 8, 0), "0 0 8 * * 1" },
        { e => e.Monthly(), "0 0 0 1 * *" },
        { e => e.MonthlyOn(15, 9, 45), "0 45 9 15 * *" },
        { e => e.LastDayOfMonth(23, 0), "0 0 23 L * *" },
        { e => e.Cron("0 */6 * * *"), "0 */6 * * *" },
        { e => e.Cron("*/10 * * * * *"), "*/10 * * * * *" },
    };

    [Theory]
    [MemberData(nameof(Frequencies))]
    public void Frequencies_BuildTheirCronExpression(Action<ScheduleEntryBuilder> frequency, string expression)
    {
        Assert.Equal(expression, Entry(frequency).Expression);
    }

    [Fact]
    public void Frequencies_FollowTheCalendarNotTheStartTime()
    {
        var entry = Entry(e => e.Hourly());

        var next = entry.Cron.GetNextOccurrence(new DateTimeOffset(2026, 1, 1, 14, 27, 0, TimeSpan.Zero), TimeZoneInfo.Utc);

        Assert.Equal(new DateTimeOffset(2026, 1, 1, 15, 0, 0, TimeSpan.Zero), next);
    }

    [Fact]
    public void DaysOfTheWeek_ReplaceTheDayField()
    {
        Assert.Equal("0 0 8 * * 1-5", Entry(e => e.DailyAt(8, 0).Weekdays()).Expression);
        Assert.Equal("0 */5 * * * 0,6", Entry(e => e.Weekends().EveryMinutes(5)).Expression);
        Assert.Equal("0 0 * * * 1,3,5", Entry(e => e.Hourly().On(DayOfWeek.Friday, DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Monday)).Expression);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(0)]
    [InlineData(60)]
    public void EveryMinutes_ThatDoNotDivideAnHour_Throw(int minutes)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => Entry(e => e.EveryMinutes(minutes)));

        Assert.Contains("Cron(...)", exception.Message);
    }

    [Fact]
    public void EveryHours_ThatDoNotDivideADay_Throw()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Entry(e => e.EveryHours(5)));
    }

    [Fact]
    public void TimesOutOfRange_Throw()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Entry(e => e.DailyAt(24, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Entry(e => e.HourlyAt(60)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Entry(e => e.MonthlyOn(32, 0, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Entry(e => e.WeeklyOn((DayOfWeek)7, 0, 0)));
    }

    [Theory]
    [InlineData("* * * *")]
    [InlineData("0 99 * * *")]
    public void Cron_WithAnInvalidExpression_Throws(string expression)
    {
        var exception = Assert.Throws<ArgumentException>(() => Entry(e => e.Cron(expression)));

        Assert.StartsWith($"'{expression}' is not a valid cron expression", exception.Message);
    }

    [Fact]
    public void AnEntryWithoutAFrequency_Throws()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Entry(e => e.Weekdays()));

        Assert.Equal("The schedule entry of 'Purge' has no frequency; give it one, such as Hourly() or Cron(...).", exception.Message);
    }

    [Fact]
    public void ASecondFrequency_Throws()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Entry(e => e.Hourly().Daily()));

        Assert.Equal("The schedule entry of 'Purge' already has the frequency HourlyAt(0).", exception.Message);
    }

    [Fact]
    public void DaysOfTheWeek_WithACronExpression_Throw()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Entry(e => e.Cron("0 3 * * *").Weekdays()));

        Assert.StartsWith("The schedule entry of 'Purge' cannot combine Cron(\"0 3 * * *\") with days of the week", exception.Message);
    }

    [Fact]
    public void DaysOfTheWeek_WithWeeklyOrMonthlyFrequencies_Throw_InEitherOrder()
    {
        Assert.Throws<InvalidOperationException>(() => Entry(e => e.Weekly().Weekdays()));
        Assert.Throws<InvalidOperationException>(() => Entry(e => e.Weekends().Monthly()));
        Assert.Throws<InvalidOperationException>(() => Entry(e => e.On(DayOfWeek.Monday).LastDayOfMonth(0, 0)));
    }

    [Fact]
    public void DaysOfTheWeek_Twice_Throw()
    {
        Assert.Throws<InvalidOperationException>(() => Entry(e => e.Daily().Weekdays().Weekends()));
    }

    [Fact]
    public void Between_KeepsTheRangeAndCombinesWithAnyFrequency()
    {
        var entry = Entry(e => e.Cron("*/5 * * * *").Between(new TimeOnly(22, 0), new TimeOnly(6, 0)));

        Assert.Equal(new TimeOnly(22, 0), entry.From);
        Assert.Equal(new TimeOnly(6, 0), entry.To);
    }

    [Fact]
    public void Between_AnEmptyRange_Throws()
    {
        Assert.Throws<ArgumentException>(() => Entry(e => e.Hourly().Between(new TimeOnly(8, 0), new TimeOnly(8, 0))));
    }

    [Fact]
    public void AnEntryHasDefaults()
    {
        var entry = Entry(e => e.Hourly());

        Assert.Equal(MissedRuns.RunLast, entry.MissedRuns);
        Assert.Equal(TimeZoneInfo.Utc, entry.TimeZone);
        Assert.Null(entry.From);
        Assert.Equal(typeof(Purge), entry.MessageType);
    }

    [Fact]
    public void TheDefaultName_IsTheTypeNameAndTheExpression()
    {
        Assert.Equal($"{typeof(Purge).FullName} 0 0 * * * *", Entry(e => e.Hourly()).Name);
    }

    [Fact]
    public void TheDefaultName_UsesTheMessageAlias()
    {
        var entry = Assert.Single(Schedule(m => m
            .Schedule(s => s.Send(new Purge()).DailyAt(3, 0))
            .Message<Purge>("messages.purge")));

        Assert.Equal("messages.purge 0 0 3 * * *", entry.Name);
    }

    [Fact]
    public void Named_ReplacesTheDefaultName()
    {
        Assert.Equal("purge-old", Entry(e => e.Hourly().Named("purge-old")).Name);
    }

    [Fact]
    public void TwoEntriesWithTheSameName_Throw_EvenFromDifferentCalls()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Schedule(m => m
            .Schedule(s => s.Send(new Purge()).Hourly())
            .Schedule(s => s.Send(new Purge()).Hourly())));

        Assert.Equal(
            $"2 schedule entries are named '{typeof(Purge).FullName} 0 0 * * * *'; give them different names with Named(...).",
            exception.Message);
    }

    [Fact]
    public void Schedule_IsCumulative()
    {
        var entries = Schedule(m => m
            .Schedule(s => s.Send(new Purge()).Hourly())
            .Schedule(s => s.Send(new Purge()).Daily()));

        Assert.Equal(2, entries.Count);
    }

    [Fact]
    public void TheScheduleTimeZone_AppliesToEntriesWithoutTheirOwn()
    {
        var entries = Schedule(m => m.Schedule(s =>
        {
            s.UseTimeZone(CostaRica);
            s.Send(new Purge()).Hourly();
            s.Send(new Purge()).Daily().InTimeZone(TimeZoneInfo.Utc);
        }));

        Assert.Equal(CostaRica, entries[0].TimeZone);
        Assert.Equal(TimeZoneInfo.Utc, entries[1].TimeZone);
    }

    [Fact]
    public void TheScheduleTimeZone_Twice_Throws()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Schedule(m => m
            .Schedule(s => s.UseTimeZone(CostaRica))
            .Schedule(s => s.UseTimeZone(TimeZoneInfo.Utc))));

        Assert.Equal("The schedule's time zone is already set to 'Costa Rica'.", exception.Message);
    }

    [Fact]
    public void EntrySettings_Twice_Throw()
    {
        Assert.Throws<InvalidOperationException>(() => Entry(e => e.Hourly().Named("a").Named("b")));
        Assert.Throws<InvalidOperationException>(() => Entry(e => e.Hourly().OnMissedRuns(MissedRuns.Skip).OnMissedRuns(MissedRuns.RunAll)));
        Assert.Throws<InvalidOperationException>(() => Entry(e => e.Hourly().InTimeZone(CostaRica).InTimeZone(CostaRica)));
        Assert.Throws<InvalidOperationException>(() => Entry(e => e.Hourly().Between(new(8, 0), new(9, 0)).Between(new(8, 0), new(9, 0))));
    }

    [Fact]
    public void OnMissedRuns_WithAnUndefinedValue_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Entry(e => e.Hourly().OnMissedRuns((MissedRuns)9)));
    }

    [Fact]
    public void Send_AnInstance_ReturnsTheSameInstanceEveryTime()
    {
        var message = new Purge();
        var entry = Assert.Single(Schedule(m => m.Schedule(s => s.Send(message).Hourly())));
        var run = new ScheduledRun(entry.Name, DateTimeOffset.UnixEpoch, null);

        Assert.Same(message, entry.Factory(run));
        Assert.Same(message, entry.Factory(run));
    }

    [Fact]
    public void Send_AFactory_BuildsTheMessageFromTheRun()
    {
        var entry = Assert.Single(Schedule(m => m.Schedule(s =>
            s.Send(run => new SyncChanges(run.PreviousAt, run.ScheduledAt)).Hourly())));
        var previous = new DateTimeOffset(2026, 1, 1, 2, 0, 0, TimeSpan.Zero);
        var scheduledAt = previous.AddHours(1);

        var message = entry.Factory(new ScheduledRun(entry.Name, scheduledAt, previous));

        Assert.Equal(new SyncChanges(previous, scheduledAt), message);
        Assert.Equal(typeof(SyncChanges), entry.MessageType);
    }

    [Fact]
    public void ANullMessageOrFactory_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => Schedule(m => m.Schedule(s => s.Send<Purge>((Purge)null!))));
        Assert.Throws<ArgumentNullException>(() => Schedule(m => m.Schedule(s => s.Send((Func<ScheduledRun, Purge>)null!))));
    }

    [Fact]
    public void WithoutASchedule_ThereAreNoEntries()
    {
        Assert.Empty(Schedule(_ => { }));
    }
}