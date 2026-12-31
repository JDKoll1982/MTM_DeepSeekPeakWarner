using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace DeepSeekPeakWarner;

public sealed class PeakWindowRow : INotifyPropertyChanged
{
    private static readonly IReadOnlyList<string> StartHourLabels =
        Enumerable.Range(0, 24).Select(hour => $"{hour:00}:00").ToArray();

    private static readonly IReadOnlyList<string> EndHourLabels =
        Enumerable.Range(1, 24).Select(hour => $"{hour:00}:00").ToArray();

    private int _startHourUtc;
    private int _endHourUtc;
    private bool _sunday;
    private bool _monday;
    private bool _tuesday;
    private bool _wednesday;
    private bool _thursday;
    private bool _friday;
    private bool _saturday;

    public PeakWindowRow(PeakWindow window)
    {
        _startHourUtc = Math.Clamp(window.StartHourUtc, 0, 23);
        _endHourUtc = Math.Clamp(window.EndHourUtc, 1, 24);
        _sunday = window.Sunday;
        _monday = window.Monday;
        _tuesday = window.Tuesday;
        _wednesday = window.Wednesday;
        _thursday = window.Thursday;
        _friday = window.Friday;
        _saturday = window.Saturday;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<string> StartHourOptions => StartHourLabels;

    public IReadOnlyList<string> EndHourOptions => EndHourLabels;

    public int StartHour
    {
        get => _startHourUtc;
        set
        {
            int clamped = Math.Clamp(value, 0, 23);
            if (_startHourUtc != clamped)
            {
                _startHourUtc = clamped;
                OnPropertyChanged();
            }
        }
    }

    public int EndHourIndex
    {
        get => _endHourUtc - 1;
        set
        {
            int clamped = Math.Clamp(value + 1, 1, 24);
            if (_endHourUtc != clamped)
            {
                _endHourUtc = clamped;
                OnPropertyChanged();
            }
        }
    }

    public bool Sunday { get => _sunday; set => SetField(ref _sunday, value); }
    public bool Monday { get => _monday; set => SetField(ref _monday, value); }
    public bool Tuesday { get => _tuesday; set => SetField(ref _tuesday, value); }
    public bool Wednesday { get => _wednesday; set => SetField(ref _wednesday, value); }
    public bool Thursday { get => _thursday; set => SetField(ref _thursday, value); }
    public bool Friday { get => _friday; set => SetField(ref _friday, value); }
    public bool Saturday { get => _saturday; set => SetField(ref _saturday, value); }

    public PeakWindow ToModel() => new()
    {
        StartHourUtc = _startHourUtc,
        EndHourUtc = _endHourUtc,
        Sunday = _sunday,
        Monday = _monday,
        Tuesday = _tuesday,
        Wednesday = _wednesday,
        Thursday = _thursday,
        Friday = _friday,
        Saturday = _saturday,
    };

    private void SetField(ref bool field, bool value, [CallerMemberName] string? propertyName = null)
    {
        if (field != value)
        {
            field = value;
            OnPropertyChanged(propertyName);
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
