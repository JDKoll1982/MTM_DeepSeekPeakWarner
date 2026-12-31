using System.Globalization;
using System.Text.Json;

namespace DeepSeekPeakWarner;

public sealed class BalanceSample
{
    public DateTimeOffset Timestamp { get; set; }
    public decimal Total { get; set; }
    public string Currency { get; set; } = "USD";
}

public sealed class SpendBucket
{
    public DateTime StartLocal { get; init; }
    public string Label { get; init; } = string.Empty;
    public decimal Amount { get; init; }
    public bool IsToday { get; init; }
}

public sealed class BalanceChange
{
    public DateTimeOffset Timestamp { get; init; }
    public decimal Total { get; init; }
    public decimal Delta { get; init; }
}

public enum RangeKind
{
    Day,
    Week,
    Month,
    ThreeMonths,
    Custom,
}

public readonly record struct DateRange(RangeKind Kind, DateTime StartLocalDate, DateTime EndLocalDate)
{
    public int DayCount => Math.Max(1, (EndLocalDate.Date - StartLocalDate.Date).Days + 1);

    public DateTimeOffset StartTimestamp => new(DateTime.SpecifyKind(StartLocalDate.Date, DateTimeKind.Local));

    public DateTimeOffset EndTimestamp => new(DateTime.SpecifyKind(EndLocalDate.Date.AddDays(1).AddTicks(-1), DateTimeKind.Local));
}

public static class HistoryStore
{
    private static readonly object Sync = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static string HistoryPath => Path.Combine(AppSettings.SettingsDirectory, "history.json");

    public static List<BalanceSample> LoadSamples()
    {
        lock (Sync)
        {
            return LoadCore();
        }
    }

    public static void AddSample(decimal total, string currency)
    {
        lock (Sync)
        {
            List<BalanceSample> samples = LoadCore();
            DateTimeOffset now = DateTimeOffset.Now;
            if (samples.Count > 0)
            {
                BalanceSample last = samples[^1];
                bool sameValue = Math.Abs(last.Total - total) < 0.0001m;
                if (sameValue && now - last.Timestamp < TimeSpan.FromMinutes(10))
                {
                    return;
                }
            }

            samples.Add(new BalanceSample { Timestamp = now, Total = total, Currency = currency });
            if (samples.Count > 5000)
            {
                samples.RemoveRange(0, samples.Count - 5000);
            }

            SaveCore(samples);
        }
    }

    public static decimal GetSpendBetween(IReadOnlyList<BalanceSample> samples, DateTimeOffset start, DateTimeOffset end)
    {
        decimal spend = 0m;
        for (int i = 1; i < samples.Count; i++)
        {
            BalanceSample previous = samples[i - 1];
            BalanceSample current = samples[i];
            if (current.Timestamp < start || current.Timestamp > end)
            {
                continue;
            }

            if (current.Total < previous.Total)
            {
                spend += previous.Total - current.Total;
            }
        }

        return spend;
    }

    public static decimal GetSpendToday(IReadOnlyList<BalanceSample> samples, IReadOnlyDictionary<DateTime, decimal>? platformDailyCosts = null)
    {
        DateTime today = DateTime.Today;
        if (platformDailyCosts is not null)
        {
            return GetPlatformSpendForDate(platformDailyCosts, today);
        }

        return GetSpendBetween(
            samples,
            new DateTimeOffset(today, TimeZoneInfo.Local.GetUtcOffset(today)),
            new DateTimeOffset(today.AddDays(1).AddTicks(-1), TimeZoneInfo.Local.GetUtcOffset(today)));
    }

    public static List<SpendBucket> GetSpendBuckets(IReadOnlyList<BalanceSample> samples, DateRange range, IReadOnlyDictionary<DateTime, decimal>? platformDailyCosts = null)
    {
        DateTime start = range.StartLocalDate.Date;
        DateTime end = range.EndLocalDate.Date;
        int days = range.DayCount;
        var buckets = new List<SpendBucket>();

        if (days <= 31)
        {
            for (DateTime date = start; date <= end; date = date.AddDays(1))
            {
                DateTimeOffset dayStart = new(date, TimeZoneInfo.Local.GetUtcOffset(date));
                DateTimeOffset dayEnd = new(date.AddDays(1).AddTicks(-1), TimeZoneInfo.Local.GetUtcOffset(date));
                buckets.Add(new SpendBucket
                {
                    StartLocal = date,
                    Label = FormatDayLabel(date, days),
                    Amount = platformDailyCosts is not null
                        ? GetPlatformSpendForDate(platformDailyCosts, date)
                        : GetSpendBetween(samples, dayStart, dayEnd),
                    IsToday = date == DateTime.Today,
                });
            }

            return buckets;
        }

        // Longer ranges are grouped by week so the chart stays readable.
        for (DateTime weekStart = start; weekStart <= end; weekStart = weekStart.AddDays(7))
        {
            DateTime weekEnd = weekStart.AddDays(6) > end ? end : weekStart.AddDays(6);
            DateTimeOffset bucketStart = new(weekStart, TimeZoneInfo.Local.GetUtcOffset(weekStart));
            DateTimeOffset bucketEnd = new(weekEnd.AddDays(1).AddTicks(-1), TimeZoneInfo.Local.GetUtcOffset(weekEnd));
            buckets.Add(new SpendBucket
            {
                StartLocal = weekStart,
                Label = weekStart.ToString("M/d", CultureInfo.InvariantCulture),
                Amount = platformDailyCosts is not null
                    ? GetPlatformSpendBetween(platformDailyCosts, weekStart, weekEnd)
                    : GetSpendBetween(samples, bucketStart, bucketEnd),
                IsToday = weekEnd >= DateTime.Today,
            });
        }

        return buckets;
    }

    public static decimal GetPlatformSpendForDate(IReadOnlyDictionary<DateTime, decimal> dailyCosts, DateTime date)
    {
        return dailyCosts.TryGetValue(date.Date, out decimal amount) ? amount : 0m;
    }

    public static decimal GetPlatformSpendBetween(IReadOnlyDictionary<DateTime, decimal> dailyCosts, DateTime startDate, DateTime endDate)
    {
        decimal spend = 0m;
        for (DateTime date = startDate.Date; date <= endDate.Date; date = date.AddDays(1))
        {
            spend += GetPlatformSpendForDate(dailyCosts, date);
        }

        return spend;
    }

    public static List<BalanceChange> GetRecentChanges(IReadOnlyList<BalanceSample> samples, DateRange range, int max)
    {
        var changes = new List<BalanceChange>();
        DateTimeOffset start = range.StartTimestamp;
        DateTimeOffset end = range.EndTimestamp;

        for (int i = samples.Count - 1; i >= 1 && changes.Count < max; i--)
        {
            BalanceSample previous = samples[i - 1];
            BalanceSample current = samples[i];
            if (current.Timestamp < start || current.Timestamp > end)
            {
                continue;
            }

            decimal delta = current.Total - previous.Total;
            if (Math.Abs(delta) < 0.0001m)
            {
                continue;
            }

            changes.Add(new BalanceChange
            {
                Timestamp = current.Timestamp,
                Total = current.Total,
                Delta = delta,
            });
        }

        return changes;
    }

    public static decimal GetAverageDailySpend(IReadOnlyList<BalanceSample> samples, int days, IReadOnlyDictionary<DateTime, decimal>? platformDailyCosts = null)
    {
        if (days <= 0)
        {
            return 0m;
        }

        DateTime today = DateTime.Today;
        if (platformDailyCosts is not null)
        {
            DateTime platformStart = today.AddDays(-(days - 1));
            return GetPlatformSpendBetween(platformDailyCosts, platformStart, today) / days;
        }

        if (samples.Count == 0)
        {
            return 0m;
        }

        DateTime earliest = samples.Min(sample => sample.Timestamp.ToLocalTime().Date);
        DateTime startDate = today.AddDays(-(days - 1));
        if (earliest > startDate)
        {
            startDate = earliest;
        }

        int actualDays = (today - startDate).Days + 1;
        if (actualDays <= 0)
        {
            return 0m;
        }

        DateTimeOffset start = new(startDate, TimeZoneInfo.Local.GetUtcOffset(startDate));
        DateTimeOffset end = new(today.AddDays(1).AddTicks(-1), TimeZoneInfo.Local.GetUtcOffset(today));
        decimal spend = GetSpendBetween(samples, start, end);
        return spend / actualDays;
    }

    private static string FormatDayLabel(DateTime date, int rangeDays)
    {
        if (rangeDays <= 7)
        {
            return date.ToString("ddd", CultureInfo.InvariantCulture);
        }

        return date.Day.ToString(CultureInfo.InvariantCulture);
    }

    private static List<BalanceSample> LoadCore()
    {
        try
        {
            if (File.Exists(HistoryPath))
            {
                List<BalanceSample>? samples = JsonSerializer.Deserialize<List<BalanceSample>>(File.ReadAllText(HistoryPath), JsonOptions);
                if (samples is not null)
                {
                    return samples.OrderBy(sample => sample.Timestamp).ToList();
                }
            }
        }
        catch
        {
            // A corrupt history file is ignored; spending history starts fresh.
        }

        return [];
    }

    private static void SaveCore(List<BalanceSample> samples)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.SettingsDirectory);
            string tempPath = HistoryPath + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(samples, JsonOptions));
            File.Move(tempPath, HistoryPath, overwrite: true);
        }
        catch
        {
            // History is best-effort; settings and balance still work.
        }
    }
}
