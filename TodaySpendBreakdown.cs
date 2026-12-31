namespace DeepSeekPeakWarner;

public sealed class SpendBreakdownRow
{
    public string Model { get; init; } = string.Empty;
    public decimal Tokens { get; init; }
    public int Requests { get; init; }
    public decimal Cost { get; init; }
}

public sealed class TodaySpendBreakdown
{
    public bool Available { get; init; }
    public string Message { get; init; } = string.Empty;
    public IReadOnlyList<SpendBreakdownRow> ExpensiveModels { get; init; } = [];
    public IReadOnlyList<SpendBreakdownRow> CheapModels { get; init; } = [];
    public decimal ExpensiveTotal { get; init; }
    public decimal CheapTotal { get; init; }
    public int ExpensiveSharePercent { get; init; }
    public int CheapSharePercent { get; init; }
    public string? OnlyModelUsed { get; init; }

    public decimal Total => ExpensiveTotal + CheapTotal;
    public decimal DisplayExpensiveTotal => Math.Round(ExpensiveTotal, 2, MidpointRounding.AwayFromZero);
    public decimal DisplayCheapTotal => Math.Round(CheapTotal, 2, MidpointRounding.AwayFromZero);
    public decimal DisplayTotal => DisplayExpensiveTotal + DisplayCheapTotal;

    public static TodaySpendBreakdown Unavailable(string message) => new()
    {
        Available = false,
        Message = message,
    };

    public static TodaySpendBreakdown Build(HourlyUsageResult hourly, AppSettings settings)
    {
        if (hourly.Status != UsageStatus.Success)
        {
            return Unavailable(hourly.Message);
        }

        if (hourly.BucketSeconds != 3600)
        {
            return Unavailable("Hourly platform data is not available.");
        }

        var accumulated = new Dictionary<(string Model, bool IsPeak), BreakdownAccumulator>();
        foreach (HourlyUsagePoint point in hourly.Points)
        {
            if (point.Tokens <= 0 && point.Requests <= 0 && point.Cost <= 0)
            {
                continue;
            }

            DateTime utc = DateTimeOffset.FromUnixTimeSeconds(point.UnixTime).UtcDateTime;
            bool isPeak = Service_PeakTime.IsPeak(utc, settings);
            (string Model, bool IsPeak) key = (point.Model, isPeak);
            if (!accumulated.TryGetValue(key, out BreakdownAccumulator? accumulator))
            {
                accumulator = new BreakdownAccumulator();
                accumulated[key] = accumulator;
            }

            accumulator.Tokens += point.Tokens;
            accumulator.Requests += point.Requests;
            accumulator.Cost += point.Cost;
        }

        List<SpendBreakdownRow> expensiveModels = BuildRows(accumulated, isPeak: true);
        List<SpendBreakdownRow> cheapModels = BuildRows(accumulated, isPeak: false);
        decimal expensiveTotal = expensiveModels.Sum(model => model.Cost);
        decimal cheapTotal = cheapModels.Sum(model => model.Cost);
        decimal total = expensiveTotal + cheapTotal;

        int expensiveShare = total > 0
            ? (int)Math.Round(100m * expensiveTotal / total, MidpointRounding.AwayFromZero)
            : 0;
        int cheapShare = total > 0 ? 100 - expensiveShare : 0;
        List<string> modelNames = expensiveModels
            .Concat(cheapModels)
            .Select(model => model.Model)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new TodaySpendBreakdown
        {
            Available = true,
            ExpensiveModels = expensiveModels,
            CheapModels = cheapModels,
            ExpensiveTotal = expensiveTotal,
            CheapTotal = cheapTotal,
            ExpensiveSharePercent = expensiveShare,
            CheapSharePercent = cheapShare,
            OnlyModelUsed = modelNames.Count == 1 ? modelNames[0] : null,
        };
    }

    private static List<SpendBreakdownRow> BuildRows(Dictionary<(string Model, bool IsPeak), BreakdownAccumulator> accumulated, bool isPeak)
    {
        return accumulated
            .Where(entry => entry.Key.IsPeak == isPeak)
            .Select(entry => new SpendBreakdownRow
            {
                Model = entry.Key.Model,
                Tokens = entry.Value.Tokens,
                Requests = entry.Value.Requests,
                Cost = entry.Value.Cost,
            })
            .OrderByDescending(row => row.Cost)
            .ThenByDescending(row => row.Tokens)
            .ThenBy(row => row.Model, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private sealed class BreakdownAccumulator
    {
        public decimal Tokens { get; set; }
        public int Requests { get; set; }
        public decimal Cost { get; set; }
    }
}
