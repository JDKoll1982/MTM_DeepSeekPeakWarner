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
}

public static class Service_DeepSeekUsage
{
    private const string AmountUrl = "https://platform.deepseek.com/api/v0/usage/amount";
    private const string CostUrl = "https://platform.deepseek.com/api/v0/usage/cost";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public static string UsageUrl => "https://platform.deepseek.com/usage";
    public static string ApiKeysUrl => "https://platform.deepseek.com/api_keys";

    public static async Task<UsageResult> GetUsageAsync(string? sessionToken, CancellationToken cancellationToken = default)
    {
        string token = (sessionToken ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(token))
        {
            return new UsageResult { Status = UsageStatus.NoToken, Message = "No session token yet. Add one in Settings to see your models." };
        }

        try
        {
            (bool amountOk, bool amountExpired, string amountBody, string amountError) = await FetchAsync(AmountUrl, token, cancellationToken).ConfigureAwait(false);
            if (amountExpired)
            {
                return new UsageResult { Status = UsageStatus.TokenExpired, Message = "Token expired — paste a new session token in Settings." };
            }

            (bool costOk, bool costExpired, string costBody, string costError) = await FetchAsync(CostUrl, token, cancellationToken).ConfigureAwait(false);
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

            if (amountOk)
            {
                ParseUsageJson(amountBody, models, ref totalRequests, ref cachedRequests, isCost: false);
            }

            if (costOk)
            {
                ParseUsageJson(costBody, models, ref totalRequests, ref cachedRequests, isCost: true);
            }

            int cachedPercent = totalRequests > 0 ? (int)Math.Round(100.0 * cachedRequests / totalRequests) : 0;
            return new UsageResult
            {
                Status = UsageStatus.Success,
                Models = models.Values.OrderByDescending(model => model.Cost).ThenByDescending(model => model.Tokens).ToList(),
                TotalRequests = totalRequests,
                CachedPercent = cachedPercent,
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

        return (true, false, body, string.Empty);
    }

    private static void ParseUsageJson(string json, Dictionary<string, ModelUsageRow> models, ref int totalRequests, ref int cachedRequests, bool isCost)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            Walk(document.RootElement, models, ref totalRequests, ref cachedRequests, isCost);
        }
        catch (JsonException)
        {
            // Undocumented endpoint may return HTML or an unexpected shape; treat as no data.
        }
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
