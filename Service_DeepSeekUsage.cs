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
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public static string UsageUrl => "https://platform.deepseek.com/usage";
    public static string ApiKeysUrl => "https://platform.deepseek.com/api_keys";

    public static async Task<UsageResult> GetUsageAsync(string? sessionToken, DateRange range, CancellationToken cancellationToken = default)
    {
        string token = (sessionToken ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(token))
        {
            return new UsageResult { Status = UsageStatus.NoToken, Message = "No session token yet. Add one in Settings to see your models." };
        }

        try
        {
            string amountUrl = BuildUsageUrl(AmountUrl, range);
            string costUrl = BuildUsageUrl(CostUrl, range);
            (bool amountOk, bool amountExpired, string amountBody, string amountError) = await FetchAsync(amountUrl, token, cancellationToken).ConfigureAwait(false);
            if (amountExpired)
            {
                return new UsageResult { Status = UsageStatus.TokenExpired, Message = "Token expired — paste a new session token in Settings." };
            }

            (bool costOk, bool costExpired, string costBody, string costError) = await FetchAsync(costUrl, token, cancellationToken).ConfigureAwait(false);
            if (costExpired)
            {
                return new UsageResult { Status = UsageStatus.TokenExpired, Message = "Token expired — paste a new session token in Settings." };
            }

            if (!amountOk && !costOk)
            {
                return new UsageResult
                {
                    Status = UsageStatus.Error,
                    Message = string.IsNullOrWhiteSpace(amountError) ? (string.IsNullOrWhiteSpace(costError) ? "Could not load model usage." : costError) : amountError,
                };
            }

            var models = new Dictionary<string, ModelUsageRow>(StringComparer.OrdinalIgnoreCase);
            int totalRequests = 0;
            int cachedRequests = 0;
            decimal cachedPromptTokens = 0;
            decimal uncachedPromptTokens = 0;

            if (amountOk)
            {
                ParseAmountJson(amountBody, models, ref totalRequests, ref cachedRequests, ref cachedPromptTokens, ref uncachedPromptTokens);
            }

            IReadOnlyDictionary<DateTime, decimal>? dailyCosts = null;
            if (costOk)
            {
                dailyCosts = ParseCostJson(costBody, models, range);
            }

            int cachedPercent = totalRequests > 0 ? (int)Math.Round(100.0 * cachedRequests / totalRequests) : 0;
            if (cachedPercent == 0 && cachedRequests == 0 && cachedPromptTokens + uncachedPromptTokens > 0)
            {
                cachedPercent = (int)Math.Round(100m * cachedPromptTokens / (cachedPromptTokens + uncachedPromptTokens));
            }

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
                DailyCosts = dailyCosts,
            };
        }
        catch (OperationCanceledException)
        {
            return new UsageResult { Status = UsageStatus.Error, Message = "Model usage request timed out." };
        }
        catch (Exception)
        {
            return new UsageResult { Status = UsageStatus.Error, Message = "Could not load model usage." };
        }
    }

    public static async Task<HourlyUsageResult> GetTodayHourlyUsageAsync(string? sessionToken, CancellationToken cancellationToken = default)
    {
        string token = (sessionToken ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(token))
        {
            return new HourlyUsageResult { Status = UsageStatus.NoToken, Message = "No session token yet. Add one in Settings to see your models." };
        }

        DateRange today = new(RangeKind.Day, DateTime.Today, DateTime.Today);
        try
        {
            (bool amountOk, bool amountExpired, string amountBody, string amountError) = await FetchAsync(BuildUsageUrl(AmountUrl, today), token, cancellationToken).ConfigureAwait(false);
            if (amountExpired)
            {
                return new HourlyUsageResult { Status = UsageStatus.TokenExpired, Message = "Token expired — paste a new session token in Settings." };
            }

            (bool costOk, bool costExpired, string costBody, string costError) = await FetchAsync(BuildUsageUrl(CostUrl, today), token, cancellationToken).ConfigureAwait(false);
            if (costExpired)
            {
                return new HourlyUsageResult { Status = UsageStatus.TokenExpired, Message = "Token expired — paste a new session token in Settings." };
            }

            if (!amountOk || !costOk)
            {
                string error = !amountOk ? amountError : costError;
                return new HourlyUsageResult
                {
                    Status = UsageStatus.Error,
                    Message = string.IsNullOrWhiteSpace(error) ? "Could not load today's spending breakdown." : error,
                };
            }

            var points = new Dictionary<(string Model, long UnixTime), HourlyUsageAccumulator>();
            bool amountParsed = TryParseHourlyAmount(amountBody, points, out int amountBucketSeconds);
            bool costParsed = TryParseHourlyCost(costBody, points, out int costBucketSeconds);
            if (!amountParsed || !costParsed)
            {
                return new HourlyUsageResult { Status = UsageStatus.Error, Message = "Could not read today's hourly usage." };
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
            return new HourlyUsageResult { Status = UsageStatus.Error, Message = "Today's usage request timed out." };
        }
        catch (Exception)
        {
            return new HourlyUsageResult { Status = UsageStatus.Error, Message = "Could not load today's spending breakdown." };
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
            (bool costOk, bool costExpired, string costBody, _) = await FetchAsync(BuildUsageUrl(CostUrl, range), token, cancellationToken).ConfigureAwait(false);
            if (!costOk || costExpired)
            {
                return null;
            }

            var models = new Dictionary<string, ModelUsageRow>(StringComparer.OrdinalIgnoreCase);
            return ParseCostJson(costBody, models, range);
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

    private static string BuildUsageUrl(string baseUrl, DateRange range)
    {
        DateTime startLocal = DateTime.SpecifyKind(range.StartLocalDate.Date, DateTimeKind.Unspecified);
        DateTime endLocalExclusive = DateTime.SpecifyKind(range.EndLocalDate.Date.AddDays(1), DateTimeKind.Unspecified);
        TimeSpan startOffset = TimeZoneInfo.Local.GetUtcOffset(startLocal);
        TimeSpan endOffset = TimeZoneInfo.Local.GetUtcOffset(endLocalExclusive);
        long start = new DateTimeOffset(startLocal, startOffset).ToUnixTimeSeconds();

        // The platform expects an exclusive end boundary; a 23:59:59 end is rejected with INVALID_PARAM.
        long end = new DateTimeOffset(endLocalExclusive, endOffset).ToUnixTimeSeconds();

        // Website convention: tz is the local UTC offset in seconds (CST shows -21600).
        int tz = (int)startOffset.TotalSeconds;
        return $"{baseUrl}?start={start}&end={end}&tz={tz}";
    }

    private static async Task<(bool Ok, bool Expired, string Body, string Error)> FetchAsync(string url, string token, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using HttpResponseMessage response = await Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
        {
            return (false, true, string.Empty, "Token expired.");
        }

        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return (false, false, string.Empty, $"DeepSeek returned {(int)response.StatusCode}.");
        }

        if (TryGetBusinessError(body, out string businessError))
        {
            return (false, false, string.Empty, businessError);
        }

        return (true, false, body, string.Empty);
    }

    private static bool TryGetBusinessError(string body, out string message)
    {
        message = string.Empty;
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("data", out JsonElement data)
                && data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty("biz_code", out JsonElement code)
                && code.ValueKind == JsonValueKind.Number
                && code.TryGetInt32(out int bizCode)
                && bizCode != 0)
            {
                string bizMessage = data.TryGetProperty("biz_msg", out JsonElement messageElement) && messageElement.ValueKind == JsonValueKind.String
                    ? messageElement.GetString() ?? string.Empty
                    : string.Empty;
                message = string.IsNullOrWhiteSpace(bizMessage)
                    ? $"DeepSeek rejected the usage request ({bizCode})."
                    : $"DeepSeek rejected the usage request ({bizMessage}).";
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

    private static IReadOnlyDictionary<DateTime, decimal>? ParseCostJson(string json, Dictionary<string, ModelUsageRow> models, DateRange range)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (TryParseCostStructured(root, models, range, out IReadOnlyDictionary<DateTime, decimal> dailyCosts))
            {
                return dailyCosts;
            }

            int totalRequests = 0;
            int cachedRequests = 0;
            Walk(root, models, ref totalRequests, ref cachedRequests, isCost: true);
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool TryParseCostStructured(JsonElement root, Dictionary<string, ModelUsageRow> models, DateRange range, out IReadOnlyDictionary<DateTime, decimal> dailyCosts)
    {
        dailyCosts = new Dictionary<DateTime, decimal>();
        if (!TryGetBizData(root, out JsonElement bizData)
            || !bizData.TryGetProperty("data", out JsonElement dataRoot)
            || dataRoot.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var daily = new Dictionary<DateTime, decimal>();
        for (DateTime date = range.StartLocalDate.Date; date <= range.EndLocalDate.Date; date = date.AddDays(1))
        {
            daily[date] = 0m;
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
                        DateTime localDate = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).ToLocalTime().Date;
                        if (daily.ContainsKey(localDate))
                        {
                            daily[localDate] += cost;
                        }
                    }
                }
            }
        }

        dailyCosts = daily;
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
