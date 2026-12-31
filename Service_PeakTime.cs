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

    /// <summary>Human-readable schedule converted from UTC into the current local time zone.</summary>
    public static string DescribeLocalSchedule(AppSettings settings)
    {
        if (settings.PeakWindows.Count == 0)
        {
            return "No peak windows configured.";
        }

        TimeSpan offset = TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow);
        string sign = offset < TimeSpan.Zero ? "-" : "+";
        string offsetText = $"UTC{sign}{offset.Duration().ToString(@"hh\:mm", CultureInfo.InvariantCulture)}";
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
            string start = sampleStartLocal.Value.ToString("h:mm tt", CultureInfo.InvariantCulture);
            string end = sampleEndLocal.Value.ToString("h:mm tt", CultureInfo.InvariantCulture);
            descriptions.Add($"{days} {start}–{end}");
        }

        return $"Your local time ({offsetText}): {string.Join(" · ", descriptions)}";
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
