using System.Globalization;

namespace DeepSeekPeakWarner;

/// <summary>
/// Evaluates the configured DeepSeek peak pricing windows in UTC so daylight
/// saving is automatic. Chinese public holidays are not tracked.
/// </summary>
public static class Service_PeakTime
{
    public static bool IsPeakNow(AppSettings settings) => IsPeak(DateTime.UtcNow, settings);

    public static bool IsPeak(DateTime utc, AppSettings settings)
    {
        foreach (PeakWindow window in settings.PeakWindows)
        {
            if (!window.IncludesDay(utc.DayOfWeek))
            {
                continue;
            }

            if (utc.Hour >= window.StartHourUtc && utc.Hour < window.EndHourUtc)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Local time the current peak window ends. Call only while peak.</summary>
    public static DateTime CurrentPeakEndLocal(AppSettings settings)
    {
        DateTime utc = DateTime.UtcNow;
        DateTime? earliestEndUtc = null;

        foreach (PeakWindow window in settings.PeakWindows)
        {
            if (!window.IncludesDay(utc.DayOfWeek))
            {
                continue;
            }

            if (utc.Hour >= window.StartHourUtc && utc.Hour < window.EndHourUtc)
            {
                DateTime endUtc = utc.Date.AddHours(window.EndHourUtc);
                if (earliestEndUtc is null || endUtc < earliestEndUtc)
                {
                    earliestEndUtc = endUtc;
                }
            }
        }

        return (earliestEndUtc ?? utc).ToLocalTime();
    }

    /// <summary>Local time the next peak window starts.</summary>
    public static DateTime NextPeakStartLocal(AppSettings settings)
    {
        DateTime utc = DateTime.UtcNow;
        DateTime? nextStartUtc = null;

        for (int dayOffset = 0; dayOffset <= 14; dayOffset++)
        {
            DateTime date = utc.Date.AddDays(dayOffset);
            foreach (PeakWindow window in settings.PeakWindows.OrderBy(w => w.StartHourUtc))
            {
                if (!window.IncludesDay(date.DayOfWeek))
                {
                    continue;
                }

                DateTime startUtc = date.AddHours(window.StartHourUtc);
                if (startUtc > utc && (nextStartUtc is null || startUtc < nextStartUtc))
                {
                    nextStartUtc = startUtc;
                }
            }

            if (nextStartUtc is not null)
            {
                break;
            }
        }

        return nextStartUtc?.ToLocalTime() ?? DateTime.MaxValue;
    }

    /// <summary>Local time the next cheap period begins (current peak end, or the end of the next peak window).</summary>
    public static DateTime NextPeakEndLocal(AppSettings settings)
    {
        if (IsPeakNow(settings))
        {
            return CurrentPeakEndLocal(settings);
        }

        DateTime utc = DateTime.UtcNow;
        DateTime? bestStartUtc = null;
        DateTime? bestEndUtc = null;

        for (int dayOffset = 0; dayOffset <= 14; dayOffset++)
        {
            DateTime date = utc.Date.AddDays(dayOffset);
            foreach (PeakWindow window in settings.PeakWindows)
            {
                if (!window.IncludesDay(date.DayOfWeek) || window.EndHourUtc <= window.StartHourUtc)
                {
                    continue;
                }

                DateTime startUtc = date.AddHours(window.StartHourUtc);
                if (startUtc <= utc)
                {
                    continue;
                }

                if (bestStartUtc is null || startUtc < bestStartUtc)
                {
                    bestStartUtc = startUtc;
                    bestEndUtc = date.AddHours(window.EndHourUtc);
                }
            }

            if (bestStartUtc is not null)
            {
                break;
            }
        }

        return bestEndUtc?.ToLocalTime() ?? DateTime.MaxValue;
    }

    /// <summary>Total peak hours that fall on today's local calendar day.</summary>
    public static int TotalPeakHoursTodayLocal(AppSettings settings)
    {
        int count = 0;
        DateTime today = DateTime.Today;
        for (int hour = 0; hour < 24; hour++)
        {
            DateTime local = DateTime.SpecifyKind(today.AddHours(hour), DateTimeKind.Local);
            if (IsPeak(local.ToUniversalTime(), settings))
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>Human-readable schedule converted from UTC into the current local time zone.</summary>
    public static string DescribeLocalSchedule(AppSettings settings)
    {
        if (settings.PeakWindows.Count == 0)
        {
            return "No peak windows configured.";
        }

        DateTime utcToday = DateTime.UtcNow.Date;
        var descriptions = new List<string>();

        foreach (PeakWindow window in settings.PeakWindows)
        {
            if (window.EndHourUtc <= window.StartHourUtc || !window.HasAnyDay)
            {
                descriptions.Add("(incomplete window)");
                continue;
            }

            var localDays = new HashSet<DayOfWeek>();
            DateTime? sampleStartLocal = null;
            DateTime? sampleEndLocal = null;

            for (int dayOffset = 0; dayOffset < 7; dayOffset++)
            {
                DateTime utcDate = utcToday.AddDays(dayOffset);
                if (!window.IncludesDay(utcDate.DayOfWeek))
                {
                    continue;
                }

                DateTime startLocal = utcDate.AddHours(window.StartHourUtc).ToLocalTime();
                DateTime endLocal = utcDate.AddHours(window.EndHourUtc).ToLocalTime();
                localDays.Add(startLocal.DayOfWeek);
                sampleStartLocal ??= startLocal;
                sampleEndLocal ??= endLocal;
            }

            if (sampleStartLocal is null || sampleEndLocal is null)
            {
                descriptions.Add("(no days)");
                continue;
            }

            string days = FormatDays(localDays);
            string timeRange = FormatLocalTimeRange(sampleStartLocal.Value, sampleEndLocal.Value);
            descriptions.Add($"{days} {timeRange}");
        }

        return string.Join(" · ", descriptions);
    }

    private static string FormatLocalTimeRange(DateTime startLocal, DateTime endLocal)
    {
        bool startPm = startLocal.Hour >= 12;
        bool endPm = endLocal.Hour >= 12;
        if (startPm == endPm)
        {
            return $"{startLocal.ToString("h:mm", CultureInfo.InvariantCulture)}–{endLocal.ToString("h:mm tt", CultureInfo.InvariantCulture)}";
        }

        return $"{startLocal.ToString("h:mm tt", CultureInfo.InvariantCulture)}–{endLocal.ToString("h:mm tt", CultureInfo.InvariantCulture)}";
    }

    private static string FormatDays(IEnumerable<DayOfWeek> days)
    {
        List<int> sorted = days.Select(day => (int)day).Distinct().OrderBy(value => value).ToList();
        if (sorted.Count == 7)
        {
            return "Every day";
        }

        var parts = new List<string>();
        for (int index = 0; index < sorted.Count; index++)
        {
            int start = sorted[index];
            int end = start;
            while (index + 1 < sorted.Count && sorted[index + 1] == end + 1)
            {
                index++;
                end = sorted[index];
            }

            parts.Add(start == end ? DayName(start) : $"{DayName(start)}–{DayName(end)}");
        }

        return string.Join(", ", parts);
    }

    private static string DayName(int day) => ((DayOfWeek)day).ToString()[..3];
}
