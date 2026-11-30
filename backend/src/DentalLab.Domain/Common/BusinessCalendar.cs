namespace DentalLab.Domain.Common;

/// <summary>
/// Business dates are calendar dates in the laboratory's time zone, Europe/Tirane; timestamps are
/// stored in UTC (CLAUDE.md, ADR 0001). The zone is always resolved explicitly, never from the
/// server's own time zone setting.
/// </summary>
public static class BusinessCalendar
{
    /// <summary>IANA id of the business time zone.</summary>
    public const string TimeZoneId = "Europe/Tirane";

    /// <summary>
    /// Windows id of the same zone (CLDR mapping for Europe/Tirane: CET/CEST). Used when the IANA id
    /// can't be resolved, i.e. on Windows builds where .NET runs without ICU (NLS mode).
    /// </summary>
    public const string WindowsTimeZoneId = "Central Europe Standard Time";

    public static TimeZoneInfo TimeZone { get; } = ResolveTimeZone(TimeZoneInfo.FindSystemTimeZoneById);

    /// <summary>Resolves the IANA id first and falls back to the equivalent Windows id.</summary>
    public static TimeZoneInfo ResolveTimeZone(Func<string, TimeZoneInfo> findById)
    {
        ArgumentNullException.ThrowIfNull(findById);

        try
        {
            return findById(TimeZoneId);
        }
        catch (TimeZoneNotFoundException)
        {
            return findById(WindowsTimeZoneId);
        }
    }

    /// <summary>The business date (Europe/Tirane) of an instant.</summary>
    public static DateOnly ToBusinessDate(DateTimeOffset instant) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, TimeZone).DateTime);

    /// <summary>Today's business date according to <paramref name="clock"/>.</summary>
    public static DateOnly Today(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return ToBusinessDate(clock.GetUtcNow());
    }
}
