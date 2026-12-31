namespace DeepSeekPeakWarner;

/// <summary>
/// DeepSeek peak pricing windows: 01:00-04:00 and 06:00-10:00 UTC,
/// Monday-Friday (double the off-peak rates). Suspended on Chinese
/// public holidays, which this app does not track.
/// Checking in UTC makes daylight saving automatic.
/// </summary>
public static class Service_PeakTime
{
    public static bool IsPeakNow() => IsPeak(DateTime.UtcNow);

    public static bool IsPeak(DateTime utc)
    {
        if (utc.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            return false;
        }

        return (utc.Hour >= 1 && utc.Hour < 4)
            || (utc.Hour >= 6 && utc.Hour < 10);
    }

    /// <summary>Local time the current peak window ends. Call only while peak.</summary>
    public static DateTime CurrentPeakEndLocal()
    {
        DateTime utc = DateTime.UtcNow;
        int endHourUtc = utc.Hour < 4 ? 4 : 10;
        var endUtc = new DateTime(utc.Year, utc.Month, utc.Day, endHourUtc, 0, 0, DateTimeKind.Utc);
        return endUtc.ToLocalTime();
    }

    /// <summary>Local time the next peak window starts.</summary>
    public static DateTime NextPeakStartLocal()
    {
        DateTime utc = DateTime.UtcNow;
        for (int dayOffset = 0; dayOffset < 8; dayOffset++)
        {
            DateTime day = utc.Date.AddDays(dayOffset);
            if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            {
                continue;
            }

            foreach (int startHourUtc in new[] { 1, 6 })
            {
                var startUtc = new DateTime(day.Year, day.Month, day.Day, startHourUtc, 0, 0, DateTimeKind.Utc);
                if (startUtc > utc)
                {
                    return startUtc.ToLocalTime();
                }
            }
        }

        return DateTime.MaxValue;
    }
}
