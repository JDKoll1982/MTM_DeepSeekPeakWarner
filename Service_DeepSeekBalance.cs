using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;

namespace DeepSeekPeakWarner;

public sealed class BalanceSnapshot
{
    public bool IsAvailable { get; init; }
    public decimal Total { get; init; }
    public decimal Granted { get; init; }
    public decimal ToppedUp { get; init; }
    public string Currency { get; init; } = "USD";
    public DateTimeOffset CheckedAt { get; init; } = DateTimeOffset.Now;

    public string Symbol => Currency.Equals("CNY", StringComparison.OrdinalIgnoreCase) ? "¥" : "$";
    public string CurrencyCode => Currency;
}

public enum BalanceStatus
{
    Success,
    NoKey,
    InvalidKey,
    NetworkError,
}

public sealed class BalanceResult
{
    public BalanceStatus Status { get; init; }
    public BalanceSnapshot? Snapshot { get; init; }
    public string Message { get; init; } = string.Empty;
}

public static class Service_DeepSeekBalance
{
    private const string Endpoint = "https://api.deepseek.com/user/balance";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public static string TopUpUrl => "https://platform.deepseek.com/top_up";

    /// <summary>
    /// The DeepSeek top-up page does not document a preselect parameter, so the amount is passed as a
    /// best-effort query hint (ignored by the site when unsupported) while the app also copies the
    /// amount to the clipboard for one-paste entry.
    /// </summary>
    public static string GetTopUpUrl(int amountUsd) => $"{TopUpUrl}?amount={amountUsd}";

    public static async Task<BalanceResult> GetBalanceAsync(string? apiKey, CancellationToken cancellationToken = default)
    {
        string key = (apiKey ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(key))
        {
            return new BalanceResult { Status = BalanceStatus.NoKey, Message = "Add your API key in Settings to see your balance." };
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using HttpResponseMessage response = await Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                return new BalanceResult { Status = BalanceStatus.InvalidKey, Message = "Your API key was rejected. Check it in Settings." };
            }

            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new BalanceResult
                {
                    Status = BalanceStatus.NetworkError,
                    Message = $"DeepSeek returned {(int)response.StatusCode}. Try Refresh again.",
                };
            }

            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            bool isAvailable = root.TryGetProperty("is_available", out JsonElement available) && available.ValueKind == JsonValueKind.True;

            BalanceSnapshot snapshot = new()
            {
                IsAvailable = isAvailable,
                CheckedAt = DateTimeOffset.Now,
            };

            if (root.TryGetProperty("balance_infos", out JsonElement infos) && infos.ValueKind == JsonValueKind.Array && infos.GetArrayLength() > 0)
            {
                JsonElement selected = infos[0];
                foreach (JsonElement info in infos.EnumerateArray())
                {
                    if (info.TryGetProperty("currency", out JsonElement currency) && currency.GetString()?.Equals("USD", StringComparison.OrdinalIgnoreCase) == true)
                    {
                        selected = info;
                        break;
                    }
                }

                snapshot = new BalanceSnapshot
                {
                    IsAvailable = isAvailable,
                    Currency = selected.TryGetProperty("currency", out JsonElement cur) ? cur.GetString() ?? "USD" : "USD",
                    Total = ParseDecimal(selected, "total_balance"),
                    Granted = ParseDecimal(selected, "granted_balance"),
                    ToppedUp = ParseDecimal(selected, "topped_up_balance"),
                    CheckedAt = DateTimeOffset.Now,
                };
            }

            return new BalanceResult { Status = BalanceStatus.Success, Snapshot = snapshot };
        }
        catch (OperationCanceledException)
        {
            return new BalanceResult { Status = BalanceStatus.NetworkError, Message = "Balance check timed out. Try Refresh again." };
        }
        catch (Exception)
        {
            return new BalanceResult { Status = BalanceStatus.NetworkError, Message = "Could not reach DeepSeek. Try Refresh again." };
        }
    }

    private static decimal ParseDecimal(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement value))
        {
            return 0m;
        }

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
