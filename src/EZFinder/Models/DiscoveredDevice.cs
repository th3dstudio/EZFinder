using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace EZFinder.Models;

public sealed class DiscoveredDevice : INotifyPropertyChanged
{
    private bool _isSelected;
    private EzHomeTarget _selectedTarget = EzHomeTarget.None;
    private string _statusText = "Ready";
    private double _progressPercent;
    private bool _isFlashing;
    private bool _flashSucceeded;
    private bool _flashFailed;
    private bool _isUpToDate;
    private string _firmwareVersion = string.Empty;
    private string _ezHomeVersion = string.Empty;
    private int? _powerOnState;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string IpAddress { get; init; } = string.Empty;
    public int WebPort { get; init; } = 80;
    public string WebUrl { get; init; } = string.Empty;
    public DeviceCategory Category { get; init; }
    public string CategoryLabel => Category switch
    {
        DeviceCategory.EzHome => "EZHome",
        DeviceCategory.OctoPrint => "OctoPrint",
        DeviceCategory.Klipper => "Klipper",
        DeviceCategory.OtherTasmota => "Tasmota",
        _ => "Unknown"
    };

    public string DetectedModel { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string Hostname { get; init; } = string.Empty;
    public string ChipFamily { get; init; } = string.Empty;
    public string MacAddress { get; init; } = string.Empty;
    public string ModuleName { get; init; } = string.Empty;
    public string SignalOrState { get; init; } = string.Empty;
    public int? RssiDbm { get; init; }
    public int? FreeSpaceKb { get; init; }
    public int? ProgramSizeKb { get; init; }
    public bool NeedsAuth { get; init; }
    public bool IsMinimal { get; init; }
    public bool CanFlash => Category is DeviceCategory.EzHome or DeviceCategory.OtherTasmota && !NeedsAuth && IsKnownArchitecture;
    public bool CanConfigurePowerOn => Category is DeviceCategory.EzHome or DeviceCategory.OtherTasmota && !NeedsAuth && !IsMinimal;
    public bool IsPlugModel =>
        AutoDetectedTarget is EzHomeTarget.EZPlug or EzHomeTarget.EZPlugPlus or EzHomeTarget.EZPlugV2 ||
        (Category == DeviceCategory.EzHome && AutoDetectedTarget != EzHomeTarget.EZBulb);
    public bool CanSsh => Category is DeviceCategory.OctoPrint or DeviceCategory.Klipper;

    public bool IsKnownArchitecture
    {
        get
        {
            var upper = ChipFamily.ToUpperInvariant();
            return upper.Contains("ESP8266") || upper.Contains("ESP8285") || upper.Contains("ESP32");
        }
    }

    public EzHomeTarget AutoDetectedTarget { get; init; } = EzHomeTarget.None;

    public ObservableCollection<TargetOption> AvailableTargets { get; } = new();

    public bool IsManuallyOverridden =>
        SelectedTarget != EzHomeTarget.None && SelectedTarget != AutoDetectedTarget;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                OnPropertyChanged();
            }
        }
    }

    public string SubtitleText =>
        string.IsNullOrWhiteSpace(Hostname) || Hostname.Equals(IpAddress, StringComparison.OrdinalIgnoreCase)
            ? IpAddress
            : $"{IpAddress}  -  {Hostname}";

    public string TargetFileTooltip =>
        SelectedTarget == EzHomeTarget.None
            ? "This device will be skipped."
            : $"Will flash {SelectedTarget.GetAssetFileName()}";

    public bool ShowProgressBar => IsFlashing || FlashSucceeded || FlashFailed || ProgressPercent > 0;

    public EzHomeTarget SelectedTarget
    {
        get => _selectedTarget;
        set
        {
            if (_selectedTarget != value)
            {
                _selectedTarget = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsManuallyOverridden));
                OnPropertyChanged(nameof(TargetFileTooltip));
            }
        }
    }

    public string FirmwareVersion
    {
        get => _firmwareVersion;
        set
        {
            if (_firmwareVersion != value)
            {
                _firmwareVersion = value;
                OnPropertyChanged();
            }
        }
    }

    public string StatusText
    {
        get => _statusText;
        set
        {
            if (_statusText != value)
            {
                _statusText = value;
                OnPropertyChanged();
            }
        }
    }

    public double ProgressPercent
    {
        get => _progressPercent;
        set
        {
            if (Math.Abs(_progressPercent - value) > 0.01)
            {
                _progressPercent = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShowProgressBar));
            }
        }
    }

    public bool IsFlashing
    {
        get => _isFlashing;
        set
        {
            if (_isFlashing != value)
            {
                _isFlashing = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShowProgressBar));
            }
        }
    }

    public bool FlashSucceeded
    {
        get => _flashSucceeded;
        set
        {
            if (_flashSucceeded != value)
            {
                _flashSucceeded = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShowProgressBar));
            }
        }
    }

    public bool FlashFailed
    {
        get => _flashFailed;
        set
        {
            if (_flashFailed != value)
            {
                _flashFailed = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShowProgressBar));
            }
        }
    }

    public bool IsUpToDate
    {
        get => _isUpToDate;
        set
        {
            if (_isUpToDate != value)
            {
                _isUpToDate = value;
                OnPropertyChanged();
            }
        }
    }

    public string EzHomeVersion
    {
        get => _ezHomeVersion;
        set
        {
            if (_ezHomeVersion != value)
            {
                _ezHomeVersion = value;
                OnPropertyChanged();
            }
        }
    }

    public int? PowerOnState
    {
        get => _powerOnState;
        set
        {
            if (_powerOnState != value)
            {
                _powerOnState = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasPowerOnState));
                OnPropertyChanged(nameof(PowerOnStateBadge));
                OnPropertyChanged(nameof(PowerOnStateDisplay));
                OnPropertyChanged(nameof(PowerOnStateCategory));
            }
        }
    }

    public bool HasPowerOnState => PowerOnState.HasValue;
    public string PowerOnStateBadge => PowerOnStateHelper.FormatBadgeText(PowerOnState);
    public string PowerOnStateDisplay => PowerOnStateHelper.FormatShortLabel(PowerOnState);
    public string PowerOnStateCategory => PowerOnStateHelper.FormatCategory(PowerOnState);

    public void ApplyTargetReleaseVersion(string? releaseVersion)
    {
        if (Category != DeviceCategory.EzHome || NeedsAuth || IsMinimal || AutoDetectedTarget == EzHomeTarget.None)
            return;

        if (IsFlashing)
            return;

        string targetVer = (releaseVersion ?? string.Empty).Trim().TrimStart('v', 'V');
        string currentVer = (EzHomeVersion ?? string.Empty).Trim().TrimStart('v', 'V');

        if (!string.IsNullOrWhiteSpace(targetVer) &&
            !string.IsNullOrWhiteSpace(currentVer) &&
            currentVer.Equals(targetVer, StringComparison.OrdinalIgnoreCase))
        {
            IsUpToDate = true;
            IsSelected = false;
            StatusText = $"Up to date ({currentVer})";
        }
        else
        {
            IsUpToDate = false;
            IsSelected = !FlashSucceeded;
            if (!FlashSucceeded)
            {
                StatusText = string.IsNullOrWhiteSpace(targetVer)
                    ? "Ready"
                    : $"Update available -> {targetVer}";
            }
        }
    }

    public void PopulateAvailableTargets()
    {
        AvailableTargets.Clear();
        AvailableTargets.Add(new TargetOption(EzHomeTarget.None, EzHomeTarget.None.GetShortLabel()));

        var upper = ChipFamily.ToUpperInvariant();
        if (upper.Contains("ESP8266") || upper.Contains("ESP8285"))
        {
            AvailableTargets.Add(new TargetOption(EzHomeTarget.EZPlug, EzHomeTarget.EZPlug.GetShortLabel()));
            AvailableTargets.Add(new TargetOption(EzHomeTarget.EZPlugPlus, EzHomeTarget.EZPlugPlus.GetShortLabel()));
            AvailableTargets.Add(new TargetOption(EzHomeTarget.EZBulb, EzHomeTarget.EZBulb.GetShortLabel()));
        }
        else if (upper.Contains("ESP32"))
        {
            AvailableTargets.Add(new TargetOption(EzHomeTarget.EZPlugV2, EzHomeTarget.EZPlugV2.GetShortLabel()));
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
