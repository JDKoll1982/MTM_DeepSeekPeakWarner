using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeepSeekPeakWarner;

public sealed class PeakWindow
{
    public int StartHourUtc { get; set; }
    public int EndHourUtc { get; set; }
    public bool Sunday { get; set; }
    public bool Monday { get; set; }
    public bool Tuesday { get; set; }
    public bool Wednesday { get; set; }
    public bool Thursday { get; set; }
    public bool Friday { get; set; }
    public bool Saturday { get; set; }

    [JsonIgnore]
    public bool HasAnyDay =>
        Sunday || Monday || Tuesday || Wednesday || Thursday || Friday || Saturday;

    public bool IncludesDay(DayOfWeek day) => day switch
    {
        DayOfWeek.Sunday => Sunday,
        DayOfWeek.Monday => Monday,
        DayOfWeek.Tuesday => Tuesday,
        DayOfWeek.Wednesday => Wednesday,
        DayOfWeek.Thursday => Thursday,
        DayOfWeek.Friday => Friday,
        DayOfWeek.Saturday => Saturday,
        _ => false,
    };

    public bool Overlaps(PeakWindow other)
    {
        bool sharesDay =
            (Sunday && other.Sunday)
            || (Monday && other.Monday)
            || (Tuesday && other.Tuesday)
            || (Wednesday && other.Wednesday)
            || (Thursday && other.Thursday)
            || (Friday && other.Friday)
            || (Saturday && other.Saturday);

        return sharesDay
            && StartHourUtc < other.EndHourUtc
            && other.StartHourUtc < EndHourUtc;
    }

    public static PeakWindow Default(int startHourUtc, int endHourUtc) => new()
    {
        StartHourUtc = startHourUtc,
        EndHourUtc = endHourUtc,
        Monday = true,
        Tuesday = true,
        Wednesday = true,
        Thursday = true,
        Friday = true,
    };
}

public sealed class AppSettings
{
    public const string CloseBehaviorAsk = "Ask";
    public const string CloseBehaviorKeepInTray = "KeepInTray";
    public const string CloseBehaviorCloseEntirely = "CloseEntirely";
    public static readonly int[] TopUpAmounts = [2, 5, 10, 20, 50, 100, 500];
    public const int DefaultTopUpAmountUsd = 20;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public bool WarningsEnabled { get; set; } = true;
    public int WarnCooldownMinutes { get; set; } = 30;
    public int CheckIntervalSeconds { get; set; } = 60;
    public bool StartWithWindows { get; set; }
    public bool StartMinimizedToTray { get; set; } = true;
    public bool WarnOnlyWhenProcessOpen { get; set; } = true;
    public string WatchedProcessName { get; set; } = "Code";
    public List<PeakWindow> PeakWindows { get; set; } = CreateDefaultPeakWindows();
    public string ApiKeyProtected { get; set; } = string.Empty;
    public string SessionTokenProtected { get; set; } = string.Empty;
    public double AlertBelowUsd { get; set; } = 5;
    public int CheckMoneyEveryMinutes { get; set; } = 5;
    public bool ShowBalanceInTrayTip { get; set; } = true;
    public string CloseBehavior { get; set; } = CloseBehaviorAsk;
    public int AutoTopUpAmountUsd { get; set; } = DefaultTopUpAmountUsd;

    public static string SettingsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeepSeekPeakWarner");

    public static string SettingsPath => Path.Combine(SettingsDirectory, "settings.json");

    public static List<PeakWindow> CreateDefaultPeakWindows() =>
    [
        PeakWindow.Default(1, 4),
        PeakWindow.Default(6, 10),
    ];

    public static AppSettings CreateDefault() => new();

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                AppSettings? loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), JsonOptions);
                if (loaded is not null)
                {
                    loaded.Normalize();
                    return loaded;
                }
            }
        }
        catch
        {
            // A corrupt or unreadable settings file falls back to defaults.
        }

        AppSettings defaults = CreateDefault();
        defaults.Normalize();
        return defaults;
    }

    public void Save()
    {
        Normalize();
        Directory.CreateDirectory(SettingsDirectory);
        string tempPath = SettingsPath + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(this, JsonOptions));
        File.Move(tempPath, SettingsPath, overwrite: true);
    }

    public void Normalize()
    {
        WarnCooldownMinutes = Math.Clamp(WarnCooldownMinutes, 1, 1440);
        CheckIntervalSeconds = Math.Clamp(CheckIntervalSeconds, 5, 3600);
        CheckMoneyEveryMinutes = Math.Clamp(CheckMoneyEveryMinutes, 1, 1440);
        AlertBelowUsd = double.IsNaN(AlertBelowUsd) || double.IsInfinity(AlertBelowUsd)
            ? 5
            : Math.Clamp(AlertBelowUsd, 0, 100000);
        ApiKeyProtected ??= string.Empty;
        SessionTokenProtected ??= string.Empty;
        CloseBehavior = CloseBehavior is CloseBehaviorAsk or CloseBehaviorKeepInTray or CloseBehaviorCloseEntirely
            ? CloseBehavior
            : CloseBehaviorAsk;
        AutoTopUpAmountUsd = NormalizeTopUpAmount(AutoTopUpAmountUsd);
        WatchedProcessName = NormalizeProcessName(WatchedProcessName);
        PeakWindows ??= CreateDefaultPeakWindows();

        foreach (PeakWindow window in PeakWindows)
        {
            window.StartHourUtc = Math.Clamp(window.StartHourUtc, 0, 23);
            window.EndHourUtc = Math.Clamp(window.EndHourUtc, 1, 24);
        }

        if (!ValidatePeakWindows(out _))
        {
            PeakWindows = CreateDefaultPeakWindows();
        }
    }

    public bool TryValidate(out string error)
    {
        if (WarnCooldownMinutes is < 1 or > 1440)
        {
            error = "Warning cooldown must be between 1 and 1440 minutes.";
            return false;
        }

        if (CheckIntervalSeconds is < 5 or > 3600)
        {
            error = "Check interval must be between 5 and 3600 seconds.";
            return false;
        }

        if (CheckMoneyEveryMinutes is < 1 or > 1440)
        {
            error = "Check money every (min) must be between 1 and 1440.";
            return false;
        }

        if (double.IsNaN(AlertBelowUsd) || double.IsInfinity(AlertBelowUsd) || AlertBelowUsd is < 0 or > 100000)
        {
            error = "Alert me below ($) must be between 0 and 100000.";
            return false;
        }

        WatchedProcessName = NormalizeProcessName(WatchedProcessName);
        if (string.IsNullOrWhiteSpace(WatchedProcessName))
        {
            error = "Enter an app to watch, for example Code.";
            return false;
        }

        return ValidatePeakWindows(out error);
    }

    private bool ValidatePeakWindows(out string error)
    {
        if (PeakWindows is null || PeakWindows.Count == 0)
        {
            error = "Add at least one peak window.";
            return false;
        }

        for (int i = 0; i < PeakWindows.Count; i++)
        {
            PeakWindow window = PeakWindows[i];
            if (window.StartHourUtc is < 0 or > 23)
            {
                error = $"Window {i + 1}: start hour must be between 00:00 and 23:00 UTC.";
                return false;
            }

            if (window.EndHourUtc is < 1 or > 24)
            {
                error = $"Window {i + 1}: end hour must be between 01:00 and 24:00 UTC.";
                return false;
            }

            if (window.EndHourUtc <= window.StartHourUtc)
            {
                error = $"Window {i + 1}: end time must be after start time.";
                return false;
            }

            if (!window.HasAnyDay)
            {
                error = $"Window {i + 1}: select at least one day of the week.";
                return false;
            }
        }

        for (int i = 0; i < PeakWindows.Count; i++)
        {
            for (int j = i + 1; j < PeakWindows.Count; j++)
            {
                if (PeakWindows[i].Overlaps(PeakWindows[j]))
                {
                    error = $"Windows {i + 1} and {j + 1} overlap on a shared day.";
                    return false;
                }
            }
        }

        error = string.Empty;
        return true;
    }

    public static int NormalizeTopUpAmount(int amount) =>
        TopUpAmounts.Contains(amount) ? amount : DefaultTopUpAmountUsd;

    public static bool LooksLikePath(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && (value.Contains('\\') || value.Contains('/') || value.Contains(':'));

    public static string NormalizeProcessName(string? processName)
    {
        string value = (processName ?? string.Empty).Trim().Trim('"').Trim();
        if (LooksLikePath(value))
        {
            return value;
        }

        if (value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            value = value[..^4].Trim();
        }

        return value;
    }

    /// <summary>Process name used for lookup; full exe paths resolve to their file name without extension.</summary>
    public static string GetProcessLookupName(string? watchedProcess)
    {
        string value = NormalizeProcessName(watchedProcess);
        if (!LooksLikePath(value))
        {
            return value;
        }

        try
        {
            string fileName = Path.GetFileNameWithoutExtension(value.TrimEnd('\\', '/'));
            return string.IsNullOrWhiteSpace(fileName) ? string.Empty : fileName;
        }
        catch
        {
            return string.Empty;
        }
    }
}
