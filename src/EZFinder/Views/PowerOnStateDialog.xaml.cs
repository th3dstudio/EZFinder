using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using EZFinder.Models;
using EZFinder.Services;

namespace EZFinder.Views;

public sealed class PowerOnRow : INotifyPropertyChanged
{
    private bool _isSelected;
    private string _currentBadge = string.Empty;
    private string _currentCategory = "Other";
    private bool _hasCurrentState;
    private string _resultText = "Ready";
    private string _resultState = "Idle";

    public event PropertyChangedEventHandler? PropertyChanged;

    public DiscoveredDevice Device { get; }
    public string DisplayName => Device.DisplayName;
    public string IpAddress => Device.IpAddress;
    public string DetectedModel => Device.DetectedModel;
    public bool IsPlugModel => Device.IsPlugModel;
    public int? RawPowerOnState => Device.PowerOnState;

    public PowerOnRow(DiscoveredDevice device, bool isSelected)
    {
        Device = device;
        _isSelected = isSelected;
        SyncFromDevice();
    }

    public void SyncFromDevice()
    {
        HasCurrentState = Device.HasPowerOnState;
        CurrentBadge = Device.PowerOnStateBadge;
        CurrentCategory = Device.PowerOnStateCategory;
    }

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

    public bool HasCurrentState
    {
        get => _hasCurrentState;
        set
        {
            if (_hasCurrentState != value)
            {
                _hasCurrentState = value;
                OnPropertyChanged();
            }
        }
    }

    public string CurrentBadge
    {
        get => _currentBadge;
        set
        {
            if (_currentBadge != value)
            {
                _currentBadge = value;
                OnPropertyChanged();
            }
        }
    }

    public string CurrentCategory
    {
        get => _currentCategory;
        set
        {
            if (_currentCategory != value)
            {
                _currentCategory = value;
                OnPropertyChanged();
            }
        }
    }

    public string ResultText
    {
        get => _resultText;
        set
        {
            if (_resultText != value)
            {
                _resultText = value;
                OnPropertyChanged();
            }
        }
    }

    public string ResultState
    {
        get => _resultState;
        set
        {
            if (_resultState != value)
            {
                _resultState = value;
                OnPropertyChanged();
            }
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public partial class PowerOnStateDialog : Window
{
    private readonly ObservableCollection<PowerOnRow> _rows = new();
    private readonly TasmotaFlasherService _flasher;
    private readonly string _webPassword;
    private readonly Action<string> _log;
    private bool _isApplying;

    public PowerOnStateDialog(
        IReadOnlyList<DiscoveredDevice> devices,
        TasmotaFlasherService flasher,
        string webPassword,
        Action<string> log)
    {
        InitializeComponent();
        _flasher = flasher;
        _webPassword = webPassword;
        _log = log;

        bool anyCheckedInMain = devices.Any(d => d.IsSelected);
        bool anyEzHomeNotOff = devices.Any(d => d.Category == DeviceCategory.EzHome && d.PowerOnState != 0);

        foreach (var d in devices)
        {
            bool preselect = anyCheckedInMain
                ? d.IsSelected
                : (anyEzHomeNotOff
                    ? d.Category == DeviceCategory.EzHome && d.PowerOnState != 0
                    : d.Category == DeviceCategory.EzHome);
            _rows.Add(new PowerOnRow(d, preselect));
        }

        DevicesGrid.ItemsSource = _rows;
        UpdateSelectedCount();
    }

    private PowerOnStateMode GetSelectedMode()
    {
        if (TargetModeComboBox.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            return tag switch
            {
                "LastSaved" => PowerOnStateMode.LastSaved,
                "On" => PowerOnStateMode.On,
                _ => PowerOnStateMode.Off
            };
        }
        return PowerOnStateMode.Off;
    }

    private void UpdateSelectedCount()
    {
        int count = _rows.Count(r => r.IsSelected);
        SelectedCountText.Text = $"{count} selected";
        ApplyButton.Content = $"Apply to Selected ({count})";
        ApplyButton.IsEnabled = !_isApplying && count > 0;
    }

    private void RowCheckBox_Click(object sender, RoutedEventArgs e) => UpdateSelectedCount();

    private void SelectAllButton_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _rows) r.IsSelected = true;
        UpdateSelectedCount();
    }

    private void SelectOnlyOnButton_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _rows)
            r.IsSelected = r.Device.PowerOnState is 1 or 4;
        UpdateSelectedCount();
    }

    private void SelectPlugsOnlyButton_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _rows)
            r.IsSelected = r.IsPlugModel;
        UpdateSelectedCount();
    }

    private void ClearSelectionButton_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _rows) r.IsSelected = false;
        UpdateSelectedCount();
    }

    private async void ApplyButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = _rows.Where(r => r.IsSelected).ToList();
        if (selected.Count == 0 || _isApplying)
            return;

        var mode = GetSelectedMode();
        var modeName = PowerOnStateHelper.FormatTargetName(mode);

        _isApplying = true;
        SetControlsEnabled(false);
        ApplyProgressBar.Value = 0;
        StatusSummaryText.Text = $"Applying {modeName} to {selected.Count} device(s)...";
        _log($"Bulk Power-On State started: {modeName} on {selected.Count} device(s).");

        foreach (var row in selected)
        {
            row.ResultState = "Applying";
            row.ResultText = "Queued...";
        }

        int total = selected.Count;
        int completed = 0;
        int succeeded = 0;
        int failed = 0;

        using var gate = new SemaphoreSlim(8);
        var tasks = selected.Select(async row =>
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    row.ResultState = "Applying";
                    row.ResultText = "Applying...";
                });

                var res = await _flasher.SetPowerOnStateAsync(
                    row.Device,
                    mode,
                    _webPassword,
                    _log,
                    CancellationToken.None).ConfigureAwait(false);

                if (res.Success)
                    Interlocked.Increment(ref succeeded);
                else
                    Interlocked.Increment(ref failed);

                int done = Interlocked.Increment(ref completed);
                int okNow = Volatile.Read(ref succeeded);
                int failNow = Volatile.Read(ref failed);

                await Dispatcher.InvokeAsync(() =>
                {
                    if (res.Success)
                    {
                        row.SyncFromDevice();
                        row.ResultState = "Success";
                        row.ResultText = $"Updated to {res.Message}";
                    }
                    else
                    {
                        row.ResultState = "Failed";
                        row.ResultText = $"Failed: {res.Message}";
                    }

                    ApplyProgressBar.Value = total > 0 ? (double)done / total * 100.0 : 0;
                    StatusSummaryText.Text = failNow > 0
                        ? $"Applying {done} / {total} ({okNow} succeeded, {failNow} failed)..."
                        : $"Applying {done} / {total} ({okNow} succeeded)...";
                });
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(tasks);

        _isApplying = false;
        SetControlsEnabled(true);
        StatusSummaryText.Text = failed > 0
            ? $"Done: {succeeded} / {total} updated ({failed} failed)."
            : $"Done: {succeeded} / {total} updated to {modeName}.";
        _log($"Bulk Power-On State complete: {succeeded} / {total} succeeded, {failed} failed.");
        UpdateSelectedCount();
    }

    private void SetControlsEnabled(bool enabled)
    {
        TargetModeComboBox.IsEnabled = enabled;
        SelectAllButton.IsEnabled = enabled;
        SelectOnlyOnButton.IsEnabled = enabled;
        SelectPlugsOnlyButton.IsEnabled = enabled;
        ClearSelectionButton.IsEnabled = enabled;
        DevicesGrid.IsEnabled = enabled;
        CloseButton.IsEnabled = enabled;
        ApplyButton.IsEnabled = enabled && _rows.Any(r => r.IsSelected);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        if (_isApplying)
        {
            e.Cancel = true;
            MessageBox.Show(
                this,
                "Power-On State updates are still running. Please wait a few seconds for them to complete.",
                "Update In Progress",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
    }
}
