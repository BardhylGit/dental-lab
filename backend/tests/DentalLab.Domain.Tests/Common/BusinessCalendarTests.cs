using DentalLab.Domain.Common;

namespace DentalLab.Domain.Tests.Common;

/// <summary>Europe/Tirane business dates (CET/CEST), resolved from the IANA id on any OS, including Windows.</summary>
public sealed class BusinessCalendarTests
{
    [Theory]
    [InlineData("2026-01-15T22:59:59Z", "2026-01-15")] // winter, UTC+1: 23:59:59 local
    [InlineData("2026-01-15T23:00:00Z", "2026-01-16")] // midnight local
    [InlineData("2026-07-15T21:59:59Z", "2026-07-15")] // summer, UTC+2: 23:59:59 local
    [InlineData("2026-07-15T22:00:00Z", "2026-07-16")] // midnight local
    [InlineData("2026-12-31T23:30:00Z", "2027-01-01")] // year boundary (document numbering year)
    public void ConvertsUtcInstantsToTiraneBusinessDates(string utc, string expectedDate)
    {
        var date = BusinessCalendar.ToBusinessDate(DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(DateOnly.Parse(expectedDate, System.Globalization.CultureInfo.InvariantCulture), date);
    }

    [Fact]
    public void FollowsDaylightSavingTransitions()
    {
        // 2026: CEST starts on 29 March at 01:00 UTC and ends on 25 October at 01:00 UTC.
        Assert.Equal(TimeSpan.FromHours(1), BusinessCalendar.TimeZone.GetUtcOffset(new DateTimeOffset(2026, 3, 29, 0, 59, 0, TimeSpan.Zero)));
        Assert.Equal(TimeSpan.FromHours(2), BusinessCalendar.TimeZone.GetUtcOffset(new DateTimeOffset(2026, 3, 29, 1, 0, 0, TimeSpan.Zero)));
        Assert.Equal(TimeSpan.FromHours(2), BusinessCalendar.TimeZone.GetUtcOffset(new DateTimeOffset(2026, 10, 25, 0, 59, 0, TimeSpan.Zero)));
        Assert.Equal(TimeSpan.FromHours(1), BusinessCalendar.TimeZone.GetUtcOffset(new DateTimeOffset(2026, 10, 25, 1, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void TodayUsesTheInjectedClock()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 7, 15, 22, 30, 0, TimeSpan.Zero));

        Assert.Equal(new DateOnly(2026, 7, 16), BusinessCalendar.Today(clock));
    }

    [Fact]
    public void FallsBackToTheWindowsIdWhenTheIanaIdIsUnavailable()
    {
        // Simulates .NET on Windows without ICU (NLS mode), where IANA ids can't be resolved.
        var resolved = BusinessCalendar.ResolveTimeZone(id => id == BusinessCalendar.TimeZoneId
            ? throw new TimeZoneNotFoundException(id)
            : TimeZoneInfo.FindSystemTimeZoneById(id));

        Assert.Equal(TimeSpan.FromHours(1), resolved.GetUtcOffset(new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero)));
        Assert.Equal(TimeSpan.FromHours(2), resolved.GetUtcOffset(new DateTimeOffset(2026, 7, 15, 12, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void WindowsFallbackHasTheSameRulesAsEuropeTirane()
    {
        // Every hour from 2025 to 2030: both ids give identical offsets, hence identical business dates.
        var iana = TimeZoneInfo.FindSystemTimeZoneById(BusinessCalendar.TimeZoneId);
        var windows = TimeZoneInfo.FindSystemTimeZoneById(BusinessCalendar.WindowsTimeZoneId);

        for (var instant = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero); instant.Year < 2031; instant = instant.AddHours(1))
        {
            Assert.Equal(iana.GetUtcOffset(instant), windows.GetUtcOffset(instant));
        }
    }

    private sealed class FixedClock(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
