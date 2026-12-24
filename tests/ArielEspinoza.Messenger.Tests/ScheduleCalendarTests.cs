using ArielEspinoza.Messenger.Scheduling;

using Microsoft.Extensions.DependencyInjection;

namespace ArielEspinoza.Messenger.Tests;

public sealed class ScheduleCalendarTests
{
    public sealed record Tick;

    private static ScheduleEntry Entry(Action<ScheduleEntryBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddMessenger(m => m.Schedule(s => configure(s.Send(new Tick()))));
        return Assert.Single(services.BuildServiceProvider().GetRequiredService<MessengerConfiguration>().Schedule);
    }

    private static DateTimeOffset Utc(int day, int hour, int minute) => new(2026, 1, day, hour, minute, 0, TimeSpan.Zero);

    [Fact]
    public void Next_IsTheFirstOccurrenceAfterTheInstant()
    {
        var entry = Entry(e => e.Hourly());

        Assert.Equal(Utc(1, 15, 0), entry.Next(Utc(1, 14, 27)));
        Assert.Equal(Utc(1, 16, 0), entry.Next(Utc(1, 15, 0)));
    }

    [Fact]
    public void Previous_IsTheLastOccurrenceBeforeTheInstant_OrAtItWhenInclusive()
    {
        var entry = Entry(e => e.Hourly());

        Assert.Equal(Utc(1, 14, 0), entry.Previous(Utc(1, 15, 0)));
        Assert.Equal(Utc(1, 15, 0), entry.Previous(Utc(1, 15, 0), inclusive: true));
    }

    [Fact]
    public void Occurrences_AreInTheEntrysTimeZone()
    {
        var costaRica = TimeZoneInfo.CreateCustomTimeZone("Costa Rica", TimeSpan.FromHours(-6), "Costa Rica", "Costa Rica");
        var entry = Entry(e => e.DailyAt(8, 0).InTimeZone(costaRica));

        var next = entry.Next(Utc(1, 0, 0));

        Assert.Equal(new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.FromHours(-6)), next);
        Assert.Equal(TimeSpan.FromHours(-6), next!.Value.Offset);
    }

    [Fact]
    public void AnOccurrenceInADaylightSavingGap_MovesToTheNextValidTime()
    {
        // In 2026, New York moves from 02:00 to 03:00 on March 8.
        var newYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var entry = Entry(e => e.DailyAt(2, 30).InTimeZone(newYork));

        var gapDay = entry.Next(new DateTimeOffset(2026, 3, 7, 12, 0, 0, TimeSpan.FromHours(-5)));
        var dayAfter = entry.Next(gapDay!.Value);

        Assert.Equal(new DateTimeOffset(2026, 3, 8, 3, 0, 0, TimeSpan.FromHours(-4)), gapDay);
        Assert.Equal(new DateTimeOffset(2026, 3, 9, 2, 30, 0, TimeSpan.FromHours(-4)), dayAfter);
    }

    [Fact]
    public void Between_SkipsOccurrencesOutsideTheRange_ToTheNextDay()
    {
        var entry = Entry(e => e.EveryMinutes(30).Between(new TimeOnly(8, 0), new TimeOnly(17, 0)));

        Assert.Equal(Utc(1, 17, 0), entry.Next(Utc(1, 16, 45)));
        Assert.Equal(Utc(2, 8, 0), entry.Next(Utc(1, 17, 0)));
        Assert.Equal(Utc(1, 17, 0), entry.Previous(Utc(2, 7, 0)));
    }

    [Fact]
    public void Between_WithAStartAfterTheEnd_SpansMidnight()
    {
        var entry = Entry(e => e.Hourly().Between(new TimeOnly(22, 0), new TimeOnly(6, 0)));

        Assert.Equal(Utc(1, 22, 0), entry.Next(Utc(1, 6, 0)));
        Assert.Equal(Utc(2, 0, 0), entry.Next(Utc(1, 23, 0)));
        Assert.Equal(Utc(1, 6, 0), entry.Previous(Utc(1, 21, 0)));
    }

    [Fact]
    public void Between_ThatNoOccurrenceFallsIn_HasNoOccurrences()
    {
        var entry = Entry(e => e.DailyAt(3, 0).Between(new TimeOnly(8, 0), new TimeOnly(17, 0)));

        Assert.Null(entry.Next(Utc(1, 0, 0)));
        Assert.Null(entry.Previous(Utc(1, 0, 0)));
    }

    [Fact]
    public void ACronExpressionThatNeverMatches_HasNoOccurrences()
    {
        Assert.Null(Entry(e => e.Cron("0 0 30 2 *")).Next(Utc(1, 0, 0)));
    }
}