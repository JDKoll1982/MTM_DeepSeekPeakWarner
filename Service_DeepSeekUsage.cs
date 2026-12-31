using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;

namespace DeepSeekPeakWarner;

public sealed class ModelUsageRow
{
    public string Model { get; init; } = string.Empty;
    public decimal Tokens { get; set; }
    public decimal Cost { get; set; }
    public int Requests { get; set; }
    public bool Cached { get; set; }
}

public sealed class DailyModelCost
{
    public DateTime Date { get; init; }
    public string Model { get; init; } = string.Empty;
    public decimal Cost { get; init; }
}

public enum UsageStatus
{
    Success,
    NoToken,
    TokenExpired,
    Error,
}

public sealed class UsageResult
{
    public UsageStatus Status { get; init; }
    public string Message { get; init; } = string.Empty;
    public List<ModelUsageRow> Models { get; init; } = [];
    public int TotalRequests { get; init; }
    public int CachedPercent { get; init; }

    /// <summary>
    /// Authoritative per-day platform cost for the requested range when the cost endpoint succeeded; null means fall back to local samples.
    /// </summary>
    public IReadOnlyDictionary<DateTime, decimal>? DailyCosts { get; init; }

    /// <summary>Per-day, per-model platform cost used by the Balance page daily breakdown.</summary>
    public IReadOnlyList<DailyModelCost> DailyModelCosts { get; init; } = [];
}

public sealed class HourlyUsagePoint
{
    public string Model { get; init; } = string.Empty;
    public long UnixTime { get; init; }
    public decimal Tokens { get; init; }
    public int Requests { get; init; }
    public decimal Cost { get; init; }
}

public sealed class HourlyUsageResult
{
    public UsageStatus Status { get; init; }
    public string Message { get; init; } = string.Empty;
    public int BucketSeconds { get; init; }
    public List<HourlyUsagePoint> Points { get; init; } = [];
}

public static class Service_DeepSeekUsage
{
    private const string AmountUrl = "https://platform.deepseek.com/api/v0/usage/by_api_key/amount";
    private const string CostUrl = "https://platform.deepseek.com/api/v0/usage/by_api_key/cost";

    // The platform rejects ranges longer than 31 calendar days with INVALID_PARAM.
    private const int MaxRangeDaysPerRequest = 31;
    private const string FriendlyUsageErrorMessage = "Couldn't load model usage — try Refresh to retry.";
    private const string TokenExpiredMessage = "Token expired — paste a new session token in Settings.";
    private const string NoTokenMessage = "No session token yet. Add one in Settings to see your models.";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly SemaphoreSlim HttpGate = new(1, 1);
    private static readonly TimeSpan RequestSpacing = TimeSpan.FromMilliseconds(350);

    public static string UsageUrl => "https://platform.deepseek.com/usage";
    public static string ApiKeysUrl => "https://platform.deepseek.com/api_keys";

    public static async Task<UsageResult> GetUsageAsync(string? sessionToken, DateRange range, CancellationToken cancellationToken = default)
    {
        string token = (sessionToken ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(token))
        {
            return new UsageResult { Status = UsageStatus.NoToken, Message = NoTokenMessage };
        }

        try
        {
            var models = new Dictionary<string, ModelUsageRow>(StringComparer.OrdinalIgnoreCase);
            int totalRequests = 0;
            int cachedRequests = 0;
            decimal cachedPromptTokens = 0;
            decimal uncachedPromptTokens = 0;
            var dailyCosts = new Dictionary<DateTime, decimal>();
            var modelDailyCosts = new Dictionary<(DateTime Date, string Model), decimal>();

            for (DateTime date = range.StartLocalDate.Date; date <= range.EndLocalDate.Date; date = date.AddDays(1))
            {
                dailyCosts[date] = 0m;
            }

            TimeSpan queryOffset = GetQueryOffset(range);
            bool costStructured = true;
            foreach (DateRange chunk in SplitRange(range, MaxRangeDaysPerRequest))
            {
                RangePartsResult amountParts = await FetchRangePartsAsync(AmountUrl, token, chunk, queryOffset, cancellationToken).ConfigureAwait(false);
                if (amountParts.Expired)
                {
                    return new UsageResult { Status = UsageStatus.TokenExpired, Message = TokenExpiredMessage };
                }

                if (amountParts.Failed)
                {
                    return new UsageResult { Status = UsageStatus.Error, Message = FriendlyUsageErrorMessage };
                }

                RangePartsResult costParts = await FetchRangePartsAsync(CostUrl, token, chunk, queryOffset, cancellationToken).ConfigureAwait(false);
                if (costParts.Expired)
                {
                    return new UsageResult { Status = UsageStatus.TokenExpired, Message = TokenExpiredMessage };
                }

                if (costParts.Failed)
                {
                    return new UsageResult { Status = UsageStatus.Error, Message = FriendlyUsageErrorMessage };
                }

                foreach ((DateRange partRange, string amountBody) in amountParts.Parts)
                {
                    _ = partRange;
                    ParseAmountJson(amountBody, models, ref totalRequests, ref cachedRequests, ref cachedPromptTokens, ref uncachedPromptTokens);
                }

                foreach ((DateRange partRange, string costBody) in costParts.Parts)
                {
                    if (!TryParseCostJsonInto(costBody, models, partRange, queryOffset, dailyCosts, modelDailyCosts))
                    {
                        costStructured = false;
                    }
                }
            }

            int cachedPercent = totalRequests > 0 ? (int)Math.Round(100.0 * cachedRequests / totalRequests) : 0;
            if (cachedPercent == 0 && cachedRequests == 0 && cachedPromptTokens + uncachedPromptTokens > 0)
            {
                cachedPercent = (int)Math.Round(100m * cachedPromptTokens / (cachedPromptTokens + uncachedPromptTokens));
            }

            List<DailyModelCost> dailyModelList = costStructured
                ? modelDailyCosts
                    .Where(entry => entry.Value > 0m)
                    .Select(entry => new DailyModelCost { Date = entry.Key.Date, Model = entry.Key.Model, Cost = entry.Value })
                    .OrderByDescending(entry => entry.Date)
                    .ThenByDescending(entry => entry.Cost)
                    .ThenBy(entry => entry.Model, StringComparer.OrdinalIgnoreCase)
                    .ToList()
                : [];

            return new UsageResult
            {
                Status = UsageStatus.Success,
                Models = models.Values
                    .Where(model => model.Tokens > 0 || model.Requests > 0 || model.Cost > 0)
                    .OrderByDescending(model => model.Cost)
                    .ThenByDescending(model => model.Tokens)
                    .ToList(),
                TotalRequests = totalRequests,
                CachedPercent = cachedPercent,
                DailyCosts = costStructured ? dailyCosts : null,
                DailyModelCosts = dailyModelList,
            };
        }
        catch (OperationCanceledException)
        {
            return new UsageResult { Status = UsageStatus.Error, Message = FriendlyUsageErrorMessage };
        }
        catch (Exception)
        {
            return new UsageResult { Status = UsageStatus.Error, Message = FriendlyUsageErrorMessage };
        }
    }

    private static IEnumerable<DateRange> SplitRange(DateRange range, int maxDays)
    {
        DateTime start = range.StartLocalDate.Date;
        DateTime end = range.EndLocalDate.Date;
        for (DateTime chunkStart = start; chunkStart <= end; chunkStart = chunkStart.AddDays(maxDays))
        {
            DateTime chunkEnd = chunkStart.AddDays(maxDays - 1);
            if (chunkEnd > end)
            {
                chunkEnd = end;
            }

            yield return new DateRange(RangeKind.Custom, chunkStart, chunkEnd);
        }
    }

    public static async Task<HourlyUsageResult> GetTodayHourlyUsageAsync(string? sessionToken, CancellationToken cancellationToken = default)
    {
        string token = (sessionToken ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(token))
        {
            return new HourlyUsageResult { Status = UsageStatus.NoToken, Message = NoTokenMessage };
        }

        DateRange today = new(RangeKind.Day, DateTime.Today, DateTime.Today);
        TimeSpan queryOffset = GetQueryOffset(today);
        try
        {
            FetchResult amount = await FetchWithRetryAsync(BuildUsageUrl(AmountUrl, today, queryOffset), token, cancellationToken).ConfigureAwait(false);
            if (amount.Outcome == FetchOutcome.Expired)
            {
                return new HourlyUsageResult { Status = UsageStatus.TokenExpired, Message = TokenExpiredMessage };
            }

            FetchResult cost = await FetchWithRetryAsync(BuildUsageUrl(CostUrl, today, queryOffset), token, cancellationToken).ConfigureAwait(false);
            if (cost.Outcome == FetchOutcome.Expired)
            {
                return new HourlyUsageResult { Status = UsageStatus.TokenExpired, Message = TokenExpiredMessage };
            }

            if (amount.Outcome != FetchOutcome.Success || cost.Outcome != FetchOutcome.Success)
            {
                return new HourlyUsageResult { Status = UsageStatus.Error, Message = FriendlyUsageErrorMessage };
            }

            var points = new Dictionary<(string Model, long UnixTime), HourlyUsageAccumulator>();
            bool amountParsed = TryParseHourlyAmount(amount.Body, points, out int amountBucketSeconds);
            bool costParsed = TryParseHourlyCost(cost.Body, points, out int costBucketSeconds);
            if (!amountParsed || !costParsed)
            {
                return new HourlyUsageResult { Status = UsageStatus.Error, Message = FriendlyUsageErrorMessage };
            }

            int bucketSeconds = amountBucketSeconds > 0 ? amountBucketSeconds : costBucketSeconds;
            return new HourlyUsageResult
            {
                Status = UsageStatus.Success,
                BucketSeconds = bucketSeconds,
                Points = points.Values
                    .Where(point => point.Tokens > 0 || point.Requests > 0 || point.Cost > 0)
                    .Select(point => new HourlyUsagePoint
                    {
                        Model = point.Model,
                        UnixTime = point.UnixTime,
                        Tokens = point.Tokens,
                        Requests = point.Requests,
                        Cost = point.Cost,
                    })
                    .OrderBy(point => point.UnixTime)
                    .ThenBy(point => point.Model, StringComparer.OrdinalIgnoreCase)
                    .ToList(),
            };
        }
        catch (OperationCanceledException)
        {
            return new HourlyUsageResult { Status = UsageStatus.Error, Message = FriendlyUsageErrorMessage };
        }
        catch (Exception)
        {
            return new HourlyUsageResult { Status = UsageStatus.Error, Message = FriendlyUsageErrorMessage };
        }
    }

    public static async Task<IReadOnlyDictionary<DateTime, decimal>?> GetDailyCostsAsync(string? sessionToken, DateRange range, CancellationToken cancellationToken = default)
    {
        string token = (sessionToken ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(token))
        {
            return null;
        }

        try
        {
            var models = new Dictionary<string, ModelUsageRow>(StringComparer.OrdinalIgnoreCase);
            var dailyCosts = new Dictionary<DateTime, decimal>();
            var modelDailyCosts = new Dictionary<(DateTime Date, string Model), decimal>();
            for (DateTime date = range.StartLocalDate.Date; date <= range.EndLocalDate.Date; date = date.AddDays(1))
            {
                dailyCosts[date] = 0m;
            }

            bool costStructured = true;
            TimeSpan queryOffset = GetQueryOffset(range);
            foreach (DateRange chunk in SplitRange(range, MaxRangeDaysPerRequest))
            {
                RangePartsResult costParts = await FetchRangePartsAsync(CostUrl, token, chunk, queryOffset, cancellationToken).ConfigureAwait(false);
                if (costParts.Expired || costParts.Failed)
                {
                    return null;
                }

                foreach ((DateRange partRange, string costBody) in costParts.Parts)
                {
                    if (!TryParseCostJsonInto(costBody, models, partRange, queryOffset, dailyCosts, modelDailyCosts))
                    {
                        costStructured = false;
                    }
                }
            }

            return costStructured ? dailyCosts : null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static TimeSpan GetQueryOffset(DateRange range)
    {
        // Use one fixed offset for both boundaries and tz. Mixing the offsets of a DST transition
        // makes the span longer than 31 days and the platform rejects it with INVALID_PARAM.
        DateTime endLocal = DateTime.SpecifyKind(range.EndLocalDate.Date, DateTimeKind.Unspecified);
        return TimeZoneInfo.Local.GetUtcOffset(endLocal);
    }

    private static string BuildUsageUrl(string baseUrl, DateRange range, TimeSpan queryOffset)
    {
        DateTime startLocal = DateTime.SpecifyKind(range.StartLocalDate.Date, DateTimeKind.Unspecified);
        DateTime endLocalExclusive = DateTime.SpecifyKind(range.EndLocalDate.Date.AddDays(1), DateTimeKind.Unspecified);
        long start = new DateTimeOffset(startLocal, queryOffset).ToUnixTimeSeconds();

        // The platform expects an exclusive end boundary; a 23:59:59 end is rejected with INVALID_PARAM.
        long end = new DateTimeOffset(endLocalExclusive, queryOffset).ToUnixTimeSeconds();

        // Website convention: tz is the local UTC offset in seconds (CST shows -21600).
        int tz = (int)queryOffset.TotalSeconds;
        return $"{baseUrl}?start={start}&end={end}&tz={tz}";
    }

    private enum FetchOutcome
    {
        Success,
        Expired,
        InvalidParam,
        Transient,
        Error,
    }

    private sealed class FetchResult
    {
        public FetchOutcome Outcome { get; init; }
        public string Body { get; init; } = string.Empty;
    }

    private sealed class RangePartsResult
    {
        public bool Expired { get; set; }
        public bool Failed { get; set; }
        public List<(DateRange Range, string Body)> Parts { get; } = [];
    }

    private static async Task<FetchResult> FetchWithRetryAsync(string url, string token, CancellationToken cancellationToken)
    {
        FetchResult result = await FetchOnceAsync(url, token, cancellationToken).ConfigureAwait(false);
        int[] retryDelaysMs = [1200, 2800];
        foreach (int delayMs in retryDelaysMs)
        {
            if (result.Outcome != FetchOutcome.Transient)
            {
                break;
            }

            await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
            result = await FetchOnceAsync(url, token, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    private static async Task<FetchResult> FetchOnceAsync(string url, string token, CancellationToken cancellationToken)
    {
        await HttpGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Delay(RequestSpacing, cancellationToken).ConfigureAwait(false);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using HttpResponseMessage response = await Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                return new FetchResult { Outcome = FetchOutcome.Expired };
            }

            if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
            {
                return new FetchResult { Outcome = FetchOutcome.Transient };
            }

            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(body))
            {
                // The platform sometimes answers with an empty 202 challenge body; retry after a pause.
                return new FetchResult { Outcome = FetchOutcome.Transient };
            }

            if (!response.IsSuccessStatusCode)
            {
                return new FetchResult { Outcome = FetchOutcome.Error };
            }

            if (TryGetBusinessError(body, out string bizCode))
            {
                FetchOutcome outcome = string.Equals(bizCode, "INVALID_PARAM", StringComparison.OrdinalIgnoreCase)
                    ? FetchOutcome.InvalidParam
                    : FetchOutcome.Error;
                return new FetchResult { Outcome = outcome };
            }

            return new FetchResult { Outcome = FetchOutcome.Success, Body = body };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new FetchResult { Outcome = FetchOutcome.Transient };
        }
        catch (HttpRequestException)
        {
            return new FetchResult { Outcome = FetchOutcome.Transient };
        }
        finally
        {
            HttpGate.Release();
        }
    }

    private static async Task<RangePartsResult> FetchRangePartsAsync(string baseUrl, string token, DateRange range, TimeSpan queryOffset, CancellationToken cancellationToken)
    {
        FetchResult result = await FetchWithRetryAsync(BuildUsageUrl(baseUrl, range, queryOffset), token, cancellationToken).ConfigureAwait(false);
        if (result.Outcome == FetchOutcome.Expired)
        {
            return new RangePartsResult { Expired = true };
        }

        if (result.Outcome == FetchOutcome.Success)
        {
            var ok = new RangePartsResult();
            ok.Parts.Add((range, result.Body));
            return ok;
        }

        if (result.Outcome == FetchOutcome.InvalidParam)
        {
            if (range.DayCount <= 1)
            {
                // The platform rejects ranges that contain no usage data; treat an empty day as zero.
                return new RangePartsResult();
            }

            int leftDays = range.DayCount / 2;
            DateRange leftRange = new(RangeKind.Custom, range.StartLocalDate.Date, range.StartLocalDate.Date.AddDays(leftDays - 1));
            DateRange rightRange = new(RangeKind.Custom, range.StartLocalDate.Date.AddDays(leftDays), range.EndLocalDate.Date);
            RangePartsResult left = await FetchRangePartsAsync(baseUrl, token, leftRange, queryOffset, cancellationToken).ConfigureAwait(false);
            if (left.Expired || left.Failed)
            {
                return left;
            }

            RangePartsResult right = await FetchRangePartsAsync(baseUrl, token, rightRange, queryOffset, cancellationToken).ConfigureAwait(false);
            if (right.Expired || right.Failed)
            {
                return right;
            }

            var combined = new RangePartsResult();
            combined.Parts.AddRange(left.Parts);
            combined.Parts.AddRange(right.Parts);
            return combined;
        }

        return new RangePartsResult { Failed = true };
    }

    private static bool TryGetBusinessError(string body, out string bizCode)
    {
        bizCode = string.Empty;
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("data", out JsonElement data)
                && data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty("biz_code", out JsonElement code)
                && code.ValueKind == JsonValueKind.Number
                && code.TryGetInt32(out int bizCodeNumber)
                && bizCodeNumber != 0)
            {
                bizCode = data.TryGetProperty("biz_msg", out JsonElement messageElement) && messageElement.ValueKind == JsonValueKind.String
                    ? messageElement.GetString() ?? string.Empty
                    : string.Empty;
                return true;
            }
        }
        catch (JsonException)
        {
            // Non-JSON bodies are handled as successful HTTP responses with no parseable data.
        }

        return false;
    }

    private sealed class HourlyUsageAccumulator
    {
        public string Model { get; init; } = string.Empty;
        public long UnixTime { get; init; }
        public decimal Tokens { get; set; }
        public int Requests { get; set; }
        public decimal Cost { get; set; }
    }

    private static bool TryParseHourlyAmount(string json, Dictionary<(string Model, long UnixTime), HourlyUsageAccumulator> points, out int bucketSeconds)
    {
        bucketSeconds = 0;
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (!TryGetBizData(root, out JsonElement bizData)
                || !bizData.TryGetProperty("series", out JsonElement series)
                || series.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            if (bizData.TryGetProperty("bucket", out JsonElement bucketElement)
                && bucketElement.ValueKind == JsonValueKind.Number
                && bucketElement.TryGetInt32(out int parsedBucket))
            {
                bucketSeconds = parsedBucket;
            }

            foreach (JsonElement item in series.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                string modelName = ReadModelName(item);
                if (string.IsNullOrWhiteSpace(modelName)
                    || !item.TryGetProperty("buckets", out JsonElement buckets)
                    || buckets.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (JsonElement bucket in buckets.EnumerateArray())
                {
                    if (bucket.ValueKind != JsonValueKind.Object || !TryReadUnixTime(bucket, out long unixTime))
                    {
                        continue;
                    }

                    JsonElement usage = bucket.TryGetProperty("usage", out JsonElement usageElement) && usageElement.ValueKind == JsonValueKind.Object
                        ? usageElement
                        : bucket;
                    var row = new ModelUsageRow { Model = modelName };
                    int requests = 0;
                    int cachedRequests = 0;
                    decimal cachedPromptTokens = 0;
                    decimal uncachedPromptTokens = 0;
                    ApplyAmountUsage(usage, row, ref requests, ref cachedRequests, ref cachedPromptTokens, ref uncachedPromptTokens);
                    if (row.Tokens <= 0 && requests <= 0)
                    {
                        continue;
                    }

                    HourlyUsageAccumulator accumulator = GetOrCreateHourlyPoint(points, modelName, unixTime);
                    accumulator.Tokens += row.Tokens;
                    accumulator.Requests += requests;
                }
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryParseHourlyCost(string json, Dictionary<(string Model, long UnixTime), HourlyUsageAccumulator> points, out int bucketSeconds)
    {
        bucketSeconds = 0;
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (!TryGetBizData(root, out JsonElement bizData)
                || !bizData.TryGetProperty("data", out JsonElement dataRoot)
                || dataRoot.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            if (bizData.TryGetProperty("bucket", out JsonElement bucketElement)
                && bucketElement.ValueKind == JsonValueKind.Number
                && bucketElement.TryGetInt32(out int parsedBucket))
            {
                bucketSeconds = parsedBucket;
            }

            bool hasEntry = false;
            JsonElement selectedEntry = default;
            foreach (JsonElement entry in dataRoot.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                string currency = entry.TryGetProperty("currency", out JsonElement currencyElement) && currencyElement.ValueKind == JsonValueKind.String
                    ? currencyElement.GetString() ?? string.Empty
                    : string.Empty;
                if (string.Equals(currency, "USD", StringComparison.OrdinalIgnoreCase))
                {
                    selectedEntry = entry;
                    hasEntry = true;
                    break;
                }

                if (!hasEntry)
                {
                    selectedEntry = entry;
                    hasEntry = true;
                }
            }

            if (!hasEntry
                || !selectedEntry.TryGetProperty("series", out JsonElement costSeries)
                || costSeries.ValueKind != JsonValueKind.Array)
            {
                return true;
            }

            foreach (JsonElement item in costSeries.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                string modelName = ReadModelName(item);
                if (string.IsNullOrWhiteSpace(modelName)
                    || !item.TryGetProperty("buckets", out JsonElement buckets)
                    || buckets.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (JsonElement bucket in buckets.EnumerateArray())
                {
                    if (bucket.ValueKind != JsonValueKind.Object || !TryReadUnixTime(bucket, out long unixTime))
                    {
                        continue;
                    }

                    decimal cost = ReadBucketCost(bucket);
                    if (cost <= 0)
                    {
                        continue;
                    }

                    HourlyUsageAccumulator accumulator = GetOrCreateHourlyPoint(points, modelName, unixTime);
                    accumulator.Cost += cost;
                }
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static HourlyUsageAccumulator GetOrCreateHourlyPoint(Dictionary<(string Model, long UnixTime), HourlyUsageAccumulator> points, string modelName, long unixTime)
    {
        (string Model, long UnixTime) key = (modelName, unixTime);
        if (!points.TryGetValue(key, out HourlyUsageAccumulator? accumulator))
        {
            accumulator = new HourlyUsageAccumulator { Model = modelName, UnixTime = unixTime };
            points[key] = accumulator;
        }

        return accumulator;
    }

    private static bool TryReadUnixTime(JsonElement bucket, out long unixTime)
    {
        unixTime = 0;
        return bucket.TryGetProperty("time", out JsonElement timeElement)
            && timeElement.ValueKind == JsonValueKind.Number
            && timeElement.TryGetInt64(out unixTime);
    }

    private static void ParseAmountJson(string json, Dictionary<string, ModelUsageRow> models, ref int totalRequests, ref int cachedRequests, ref decimal cachedPromptTokens, ref decimal uncachedPromptTokens)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (TryParseAmountStructured(root, models, ref totalRequests, ref cachedRequests, ref cachedPromptTokens, ref uncachedPromptTokens))
            {
                return;
            }

            Walk(root, models, ref totalRequests, ref cachedRequests, isCost: false);
        }
        catch (JsonException)
        {
            // Undocumented endpoint may return HTML or an unexpected shape; treat as no data.
        }
    }

    private static bool TryParseAmountStructured(JsonElement root, Dictionary<string, ModelUsageRow> models, ref int totalRequests, ref int cachedRequests, ref decimal cachedPromptTokens, ref decimal uncachedPromptTokens)
    {
        if (!TryGetBizData(root, out JsonElement bizData)
            || !bizData.TryGetProperty("series", out JsonElement series)
            || series.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (JsonElement item in series.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string modelName = ReadModelName(item);
            if (string.IsNullOrWhiteSpace(modelName))
            {
                continue;
            }

            ModelUsageRow row = GetOrCreateModel(models, modelName);
            if (!item.TryGetProperty("buckets", out JsonElement buckets) || buckets.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (JsonElement bucket in buckets.EnumerateArray())
            {
                if (bucket.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                JsonElement usage = bucket.TryGetProperty("usage", out JsonElement usageElement) && usageElement.ValueKind == JsonValueKind.Object
                    ? usageElement
                    : bucket;
                ApplyAmountUsage(usage, row, ref totalRequests, ref cachedRequests, ref cachedPromptTokens, ref uncachedPromptTokens);
            }
        }

        return true;
    }

    private static void ApplyAmountUsage(JsonElement usage, ModelUsageRow row, ref int totalRequests, ref int cachedRequests, ref decimal cachedPromptTokens, ref decimal uncachedPromptTokens)
    {
        foreach (JsonProperty property in usage.EnumerateObject())
        {
            string name = property.Name;
            decimal number = ReadNumber(property.Value);
            if (name.Contains("token", StringComparison.OrdinalIgnoreCase))
            {
                row.Tokens += number;
                if (name.Contains("cache", StringComparison.OrdinalIgnoreCase))
                {
                    if (name.Contains("hit", StringComparison.OrdinalIgnoreCase))
                    {
                        cachedPromptTokens += number;
                        if (number > 0)
                        {
                            row.Cached = true;
                        }
                    }
                    else if (name.Contains("miss", StringComparison.OrdinalIgnoreCase))
                    {
                        uncachedPromptTokens += number;
                    }
                }
            }
            else if (name.Contains("request", StringComparison.OrdinalIgnoreCase))
            {
                int requests = (int)Math.Max(0, number);
                row.Requests += requests;
                totalRequests += requests;
                if (name.Contains("cache", StringComparison.OrdinalIgnoreCase))
                {
                    cachedRequests += requests;
                    row.Cached = true;
                }
            }
            else if (name.Contains("cache", StringComparison.OrdinalIgnoreCase) && number > 0)
            {
                row.Cached = true;
            }
        }
    }

    private static bool TryParseCostJsonInto(
        string json,
        Dictionary<string, ModelUsageRow> models,
        DateRange range,
        TimeSpan queryOffset,
        Dictionary<DateTime, decimal> dailyCosts,
        Dictionary<(DateTime Date, string Model), decimal> modelDailyCosts)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (TryParseCostStructured(root, models, range, queryOffset, dailyCosts, modelDailyCosts))
            {
                return true;
            }

            int totalRequests = 0;
            int cachedRequests = 0;
            Walk(root, models, ref totalRequests, ref cachedRequests, isCost: true);
            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryParseCostStructured(
        JsonElement root,
        Dictionary<string, ModelUsageRow> models,
        DateRange range,
        TimeSpan queryOffset,
        Dictionary<DateTime, decimal> dailyCosts,
        Dictionary<(DateTime Date, string Model), decimal> modelDailyCosts)
    {
        if (!TryGetBizData(root, out JsonElement bizData)
            || !bizData.TryGetProperty("data", out JsonElement dataRoot)
            || dataRoot.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        for (DateTime date = range.StartLocalDate.Date; date <= range.EndLocalDate.Date; date = date.AddDays(1))
        {
            if (!dailyCosts.ContainsKey(date))
            {
                dailyCosts[date] = 0m;
            }
        }

        bool hasEntry = false;
        JsonElement selectedEntry = default;
        foreach (JsonElement entry in dataRoot.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string currency = entry.TryGetProperty("currency", out JsonElement currencyElement) && currencyElement.ValueKind == JsonValueKind.String
                ? currencyElement.GetString() ?? string.Empty
                : string.Empty;
            if (string.Equals(currency, "USD", StringComparison.OrdinalIgnoreCase))
            {
                selectedEntry = entry;
                hasEntry = true;
                break;
            }

            if (!hasEntry)
            {
                selectedEntry = entry;
                hasEntry = true;
            }
        }

        if (hasEntry
            && selectedEntry.TryGetProperty("series", out JsonElement series)
            && series.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in series.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                string modelName = ReadModelName(item);
                if (string.IsNullOrWhiteSpace(modelName))
                {
                    continue;
                }

                ModelUsageRow row = GetOrCreateModel(models, modelName);
                if (!item.TryGetProperty("buckets", out JsonElement buckets) || buckets.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (JsonElement bucket in buckets.EnumerateArray())
                {
                    if (bucket.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    decimal cost = ReadBucketCost(bucket);
                    row.Cost += cost;
                    if (bucket.TryGetProperty("time", out JsonElement timeElement)
                        && timeElement.ValueKind == JsonValueKind.Number
                        && timeElement.TryGetInt64(out long unixSeconds))
                    {
                        DateTime localDate = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).ToOffset(queryOffset).Date;
                        if (dailyCosts.ContainsKey(localDate))
                        {
                            dailyCosts[localDate] += cost;
                        }

                        if (cost > 0m)
                        {
                            (DateTime Date, string Model) key = (localDate, modelName);
                            modelDailyCosts[key] = (modelDailyCosts.TryGetValue(key, out decimal existing) ? existing : 0m) + cost;
                        }
                    }
                }
            }
        }

        return true;
    }

    private static bool TryGetBizData(JsonElement root, out JsonElement bizData)
    {
        bizData = default;
        return root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("data", out JsonElement data)
            && data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("biz_data", out bizData)
            && bizData.ValueKind == JsonValueKind.Object;
    }

    private static ModelUsageRow GetOrCreateModel(Dictionary<string, ModelUsageRow> models, string modelName)
    {
        if (!models.TryGetValue(modelName, out ModelUsageRow? row))
        {
            row = new ModelUsageRow { Model = modelName };
            models[modelName] = row;
        }

        return row;
    }

    private static string ReadModelName(JsonElement element)
    {
        return element.TryGetProperty("model", out JsonElement modelElement) && modelElement.ValueKind == JsonValueKind.String
            ? (modelElement.GetString() ?? string.Empty).Trim()
            : string.Empty;
    }

    private static decimal ReadBucketCost(JsonElement bucket)
    {
        foreach (string key in new[] { "cost", "amount", "charge" })
        {
            if (bucket.TryGetProperty(key, out JsonElement value))
            {
                return ReadNumber(value);
            }
        }

        return 0m;
    }

    private static void Walk(JsonElement element, Dictionary<string, ModelUsageRow> models, ref int totalRequests, ref int cachedRequests, bool isCost)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                if (element.TryGetProperty("model", out JsonElement modelElement) && modelElement.ValueKind == JsonValueKind.String)
                {
                    string modelName = modelElement.GetString() ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(modelName))
                    {
                        if (!models.TryGetValue(modelName, out ModelUsageRow? row))
                        {
                            row = new ModelUsageRow { Model = modelName };
                            models[modelName] = row;
                        }

                        foreach (JsonProperty property in element.EnumerateObject())
                        {
                            string name = property.Name;
                            decimal number = ReadNumber(property.Value);
                            if (name.Contains("token", StringComparison.OrdinalIgnoreCase))
                            {
                                row.Tokens += number;
                            }
                            else if (isCost && (name.Contains("cost", StringComparison.OrdinalIgnoreCase) || name.Contains("amount", StringComparison.OrdinalIgnoreCase) || name.Contains("charge", StringComparison.OrdinalIgnoreCase)))
                            {
                                row.Cost += number;
                            }
                            else if (name.Contains("request", StringComparison.OrdinalIgnoreCase))
                            {
                                int requests = (int)Math.Max(0, number);
                                if (property.Name.Contains("cache", StringComparison.OrdinalIgnoreCase))
                                {
                                    cachedRequests += requests;
                                    row.Cached = true;
                                }

                                row.Requests += requests;
                                totalRequests += requests;
                            }
                            else if (name.Contains("cache", StringComparison.OrdinalIgnoreCase) && number > 0)
                            {
                                row.Cached = true;
                            }
                        }
                    }
                }

                foreach (JsonProperty property in element.EnumerateObject())
                {
                    if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    {
                        Walk(property.Value, models, ref totalRequests, ref cachedRequests, isCost);
                    }
                }

                break;
            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                {
                    if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    {
                        Walk(item, models, ref totalRequests, ref cachedRequests, isCost);
                    }
                }

                break;
        }
    }

    private static decimal ReadNumber(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out decimal number))
        {
            return number;
        }

        if (value.ValueKind == JsonValueKind.String
            && decimal.TryParse(value.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out decimal parsed))
        {
            return parsed;
        }

        return 0m;
    }
}
