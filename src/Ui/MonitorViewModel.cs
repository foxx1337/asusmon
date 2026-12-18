using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using AsusMon.Monitors;
using Microsoft.UI.Xaml;

namespace AsusMon.Ui;

/// <summary>One labelled read-only value in the summary card.</summary>
/// <remarks>
/// The XAML type-info generator constructs view-model types through a
/// parameterless constructor and assigns members individually, so these types
/// deliberately avoid <c>required</c> and <c>init</c> accessors.
/// </remarks>
public sealed class SettingViewModel
{
    public SettingViewModel()
    {
    }

    public SettingViewModel(string label, string value)
    {
        Label = label;
        Value = value;
    }

    public string Label { get; set; } = string.Empty;

    public string Value { get; set; } = string.Empty;
}

/// <summary>One selectable GameVisual preset.</summary>
public sealed class ModeViewModel
{
    public string Id { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    internal GameVisualMode Mode { get; set; } = null!;
}

/// <summary>Presentation state for a single monitor card.</summary>
public sealed class MonitorViewModel : INotifyPropertyChanged
{
    private int _selectedModeIndex = -1;
    private double _brightness;
    private double _contrast;
    private bool _hasBrightness;
    private bool _hasContrast;
    private double _brightnessMaximum = 100;
    private double _contrastMaximum = 100;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal int MonitorIndex { get; set; }

    internal string DeviceName { get; set; } = string.Empty;

    internal int AppliedModeIndex { get; set; } = -1;

    public string Title { get; set; } = string.Empty;

    public string Subtitle { get; set; } = string.Empty;

    public bool IsAsus { get; set; }

    public Visibility AsusBadgeVisibility => IsAsus ? Visibility.Visible : Visibility.Collapsed;

    public bool CanChangeMode { get; set; }

    public ObservableCollection<ModeViewModel> Modes { get; } = [];

    public ObservableCollection<SettingViewModel> Settings { get; } = [];

    public int SelectedModeIndex
    {
        get => _selectedModeIndex;
        set
        {
            if (_selectedModeIndex == value)
            {
                return;
            }

            _selectedModeIndex = value;
            OnPropertyChanged();
        }
    }

    // ------------------------------------------------------- level sliders

    // A preset switch can change both whether a level is adjustable and its
    // range, so these notify rather than binding once.

    public bool HasBrightness
    {
        get => _hasBrightness;
        set
        {
            if (_hasBrightness == value)
            {
                return;
            }

            _hasBrightness = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(BrightnessVisibility));
        }
    }

    public bool HasContrast
    {
        get => _hasContrast;
        set
        {
            if (_hasContrast == value)
            {
                return;
            }

            _hasContrast = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ContrastVisibility));
        }
    }

    public Visibility BrightnessVisibility => HasBrightness ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ContrastVisibility => HasContrast ? Visibility.Visible : Visibility.Collapsed;

    public double BrightnessMaximum
    {
        get => _brightnessMaximum;
        set
        {
            if (Math.Abs(_brightnessMaximum - value) < 0.5)
            {
                return;
            }

            _brightnessMaximum = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(BrightnessText));
        }
    }

    public double ContrastMaximum
    {
        get => _contrastMaximum;
        set
        {
            if (Math.Abs(_contrastMaximum - value) < 0.5)
            {
                return;
            }

            _contrastMaximum = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ContrastText));
        }
    }

    public double Brightness
    {
        get => _brightness;
        set
        {
            if (Math.Abs(_brightness - value) < 0.5)
            {
                return;
            }

            _brightness = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(BrightnessText));
        }
    }

    public double Contrast
    {
        get => _contrast;
        set
        {
            if (Math.Abs(_contrast - value) < 0.5)
            {
                return;
            }

            _contrast = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ContrastText));
        }
    }

    public string BrightnessText => $"{(int)_brightness} / {(int)BrightnessMaximum}";

    public string ContrastText => $"{(int)_contrast} / {(int)ContrastMaximum}";

    /// <summary>
    /// Value last known to be on the panel. A slider raises ValueChanged when
    /// its template is first realized, which must not be echoed back to the
    /// monitor; comparing against this suppresses exactly those events.
    /// </summary>
    internal uint AppliedBrightness { get; set; }

    internal uint AppliedContrast { get; set; }

    /// <summary>
    /// Suppresses the selection-changed handler while the view model is being
    /// populated, so that loading state does not write to the monitor.
    /// </summary>
    internal bool IsPopulating { get; set; }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
