using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using EZFinder.Models;
using EZFinder.Services;
using EZFinder.Views;
using Microsoft.Win32;

namespace EZFinder;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<DiscoveredDevice> _allDevices = new();
    private readonly ICollectionView _devicesView;
    private readonly SubnetScannerService _scanner = new();
    private readonly GitHubFirmwareService _firmwareService = new();
    private readonly AppUpdaterService _appUpdater = new();
    private readonly TasmotaFlasherService _flasher;

    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _queueCancelCts;
    private FirmwareReleaseInfo? _currentRelease;
    private AppUpdateInfo? _availableAppUpdate;
    private string _localFolder = string.Empty;
    private string _activeFilter = "All";
    private bool _isFlashingBatch;
    private bool _isUpdatingApp;
    private bool _initializing = true;

    public MainWindow()
    {
        InitializeComponent();
        AppUpdaterService.CleanupStaleUpdateFiles();
        _flasher = new TasmotaFlasherService(_firmwareService);

        _devicesView = CollectionViewSource.GetDefaultView(_allDevices);
        _devicesView.Filter = DeviceMatchesFilter;
        DevicesGrid.ItemsSource = _devicesView;

        LoadLocalSubnets();
        Directory.CreateDirectory(TasmotaFlasherService.GetDefaultBackupDirectory());
        Log($"TH3D EZFinder V1.0.1 ready. Backups folder: {TasmotaFlasherService.GetDefaultBackupDirectory()}");

        _initializing = false;
        Loaded += async (_, _) =>
        {
            await Task.WhenAll(
                RefreshFirmwareReleaseAsync(),
                CheckForAppUpdateAsync(silent: true));
        };
    }

    private void LoadLocalSubnets()
    {
        var subnets = SubnetHelper.GetLocalSubnets();
        SubnetComboBox.ItemsSource = subnets;
        SubnetComboBox.DisplayMemberPath = nameof(SubnetInterfaceInfo.Label);
        if (subnets.Count > 0)
        {
            SubnetComboBox.SelectedIndex = 0;
            SubnetTextBox.Text = subnets[0].Cidr;
        }
        else
        {
            SubnetTextBox.Text = "192.168.1.0/24";
        }
    }

    private bool DeviceMatchesFilter(object obj)
    {
        if (obj is not DiscoveredDevice d) return false;
        if (d.Category == DeviceCategory.OtherTasmota && ShowOtherTasmotaCheck.IsChecked != true)
            return false;

        return _activeFilter switch
        {
            "EZHome" => d.Category == DeviceCategory.EzHome,
            "OctoPrint" => d.Category == DeviceCategory.OctoPrint,
            "Klipper" => d.Category == DeviceCategory.Klipper,
            _ => true
        };
    }

    private void UpdateCountsAndButtons()
    {
        bool showOther = ShowOtherTasmotaCheck.IsChecked == true;
        int ezCount = _allDevices.Count(d => d.Category == DeviceCategory.EzHome);
        int octoCount = _allDevices.Count(d => d.Category == DeviceCategory.OctoPrint);
        int klipperCount = _allDevices.Count(d => d.Category == DeviceCategory.Klipper);
        int totalVisible = _allDevices.Count(d => showOther || d.Category != DeviceCategory.OtherTasmota);
        int selectedCount = _allDevices.Count(d => d.IsSelected && d.CanFlash && d.SelectedTarget != EzHomeTarget.None);

        FilterAllButton.Content = $"All ({totalVisible})";
        FilterEzHomeButton.Content = $"EZHome ({ezCount})";
        FilterOctoButton.Content = $"OctoPrint ({octoCount})";
        FilterKlipperButton.Content = $"Klipper ({klipperCount})";
        FlashSelectedButton.Content = $"Update Selected ({selectedCount})";
        FlashSelectedButton.IsEnabled = !_isFlashingBatch && selectedCount > 0 && _currentRelease != null;

        EmptyStatePanel.Visibility = totalVisible == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private FirmwareChannel GetSelectedChannel()
    {
        if (ChannelComboBox.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            return tag switch
            {
                "Beta" => FirmwareChannel.GitHubBeta,
                "Local" => FirmwareChannel.LocalFolder,
                _ => FirmwareChannel.GitHubStable
            };
        }
        return FirmwareChannel.GitHubStable;
    }

    private async Task RefreshFirmwareReleaseAsync()
    {
        var channel = GetSelectedChannel();
        BrowseFolderButton.Visibility = channel == FirmwareChannel.LocalFolder ? Visibility.Visible : Visibility.Collapsed;

        if (channel == FirmwareChannel.LocalFolder && string.IsNullOrWhiteSpace(_localFolder))
        {
            _currentRelease = null;
            ReleaseBadgeText.Text = "Choose a folder";
            UpdateCountsAndButtons();
            return;
        }

        try
        {
            ReleaseBadgeText.Text = "Loading...";
            RefreshReleaseButton.IsEnabled = false;
            var release = await _firmwareService.ResolveReleaseAsync(channel, _localFolder, CancellationToken.None);
            _currentRelease = release;
            ReleaseBadgeText.Text = release.SummaryLabel;
            ReleaseSummaryFooter.Text = $"Target: {release.SummaryLabel}";
            foreach (var d in _allDevices.Where(x => x.Category == DeviceCategory.EzHome))
                d.ApplyTargetReleaseVersion(release.ResolvedVersion);
            Log($"Firmware source loaded: {release.SummaryLabel} ({release.Assets.Count} files).");
        }
        catch (Exception ex)
        {
            _currentRelease = null;
            ReleaseBadgeText.Text = "Load failed";
            Log($"ERROR loading firmware source: {ex.Message}");
        }
        finally
        {
            RefreshReleaseButton.IsEnabled = true;
            UpdateCountsAndButtons();
        }
    }

    private async void ScanButton_Click(object sender, RoutedEventArgs e)
    {
        if (!SubnetHelper.TryParseTargetHosts(SubnetTextBox.Text, out var hosts, out var err))
        {
            MessageBox.Show(this, err, "Invalid Subnet", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _scanCts?.Cancel();
        _scanCts = new CancellationTokenSource();
        var ct = _scanCts.Token;

        _allDevices.Clear();
        UpdateCountsAndButtons();
        ScanButton.IsEnabled = false;
        StopScanButton.Visibility = Visibility.Visible;
        StopScanButton.IsEnabled = true;
        OverallProgressBar.Value = 0;
        OverallStatusText.Text = $"Scanning {hosts.Count} host(s)...";
        Log($"Starting scan of {SubnetTextBox.Text.Trim()} ({hosts.Count} hosts)...");

        var options = new ScanOptions
        {
            SubnetInput = SubnetTextBox.Text.Trim(),
            WebPassword = WebPasswordBox.Password
        };

        try
        {
            await _scanner.ScanAsync(
                hosts,
                options,
                device => Dispatcher.BeginInvoke(() =>
                {
                    if (_currentRelease != null)
                        device.ApplyTargetReleaseVersion(_currentRelease.ResolvedVersion);
                    _allDevices.Add(device);
                    _devicesView.Refresh();
                    UpdateCountsAndButtons();
                    Log($"Found [{device.CategoryLabel}] {device.DetectedModel} at {device.IpAddress} ({device.FirmwareVersion}){(device.IsUpToDate ? " [up to date]" : "")}");
                }),
                (done, total) => Dispatcher.BeginInvoke(() =>
                {
                    double pct = total > 0 ? (double)done / total * 100.0 : 0;
                    OverallProgressBar.Value = pct;
                    OverallStatusText.Text = $"Scanning {done} / {total} ({_allDevices.Count} found)...";
                }),
                ct);

            OverallStatusText.Text = $"Scan complete: {_allDevices.Count} device(s) found.";
            Log($"Scan complete. Found {_allDevices.Count} device(s).");
        }
        catch (OperationCanceledException)
        {
            OverallStatusText.Text = $"Scan stopped ({_allDevices.Count} found).";
            Log("Scan cancelled.");
        }
        finally
        {
            ScanButton.IsEnabled = true;
            StopScanButton.IsEnabled = false;
            StopScanButton.Visibility = Visibility.Collapsed;
            UpdateCountsAndButtons();
        }
    }

    private void StopScanButton_Click(object sender, RoutedEventArgs e)
    {
        _scanCts?.Cancel();
    }

    private void CancelFlashButton_Click(object sender, RoutedEventArgs e)
    {
        if (_queueCancelCts == null || _queueCancelCts.IsCancellationRequested)
            return;

        _queueCancelCts.Cancel();
        CancelFlashButton.IsEnabled = false;
        CancelFlashButton.Content = "Finishing Active...";
        OverallStatusText.Text = "Cancelling: skipping queued devices, finishing active flash(es)...";
        Log("Cancel Remaining requested. Queued devices will be skipped; active flash(es) will finish safely.");
    }

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        if (_isFlashingBatch)
        {
            e.Cancel = true;
            MessageBox.Show(
                this,
                "A firmware update is currently in progress. Please wait for active device(s) to finish flashing before closing EZFinder.\n\nTip: Click 'Cancel Remaining' to skip any queued devices that have not started yet.",
                "Firmware Update In Progress",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private async void FlashSelectedButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentRelease == null)
        {
            MessageBox.Show(this, "Please select and load a firmware source first.", "No Firmware Source", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var selected = _allDevices
            .Where(d => d.IsSelected && d.CanFlash && d.SelectedTarget != EzHomeTarget.None)
            .ToList();

        if (selected.Count == 0)
        {
            MessageBox.Show(this, "Select at least one flashable EZHome device with a target firmware.", "Nothing Selected", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // Pre-flight architecture safety check
        var mismatch = selected.FirstOrDefault(d => !d.SelectedTarget.MatchesArchitecture(d.ChipFamily));
        if (mismatch != null)
        {
            MessageBox.Show(
                this,
                $"Architecture mismatch on {mismatch.IpAddress}: cannot flash {mismatch.SelectedTarget.GetDisplayName()} onto {mismatch.ChipFamily}.",
                "Safety Block",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return;
        }

        int concurrency = 4;
        if (ConcurrencyComboBox.SelectedItem is ComboBoxItem ci && ci.Tag is string cs && int.TryParse(cs, out int parsed))
            concurrency = Math.Clamp(parsed, 1, 8);

        var options = new FlashOptions
        {
            ApplyWifiTuning = WifiTuningCheck.IsChecked == true,
            PostFlashPowerOnState = GetSelectedPostFlashPowerOnState(),
            MaxConcurrency = concurrency,
            WebPassword = WebPasswordBox.Password,
            BackupDirectory = TasmotaFlasherService.GetDefaultBackupDirectory()
        };

        var dlg = new ConfirmFlashDialog(selected, _currentRelease, options) { Owner = this };
        if (dlg.ShowDialog() != true)
            return;

        _queueCancelCts?.Dispose();
        _queueCancelCts = new CancellationTokenSource();
        var queueCt = _queueCancelCts.Token;

        _isFlashingBatch = true;
        ScanButton.IsEnabled = false;
        FlashSelectedButton.IsEnabled = false;
        PowerOnStateButton.IsEnabled = false;
        ChannelComboBox.IsEnabled = false;
        ConcurrencyComboBox.IsEnabled = false;
        CancelFlashButton.Content = "Cancel Remaining";
        CancelFlashButton.IsEnabled = true;
        CancelFlashButton.Visibility = Visibility.Visible;
        OverallProgressBar.Value = 0;

        Log($"Starting bulk update of {selected.Count} device(s) from {_currentRelease.SummaryLabel} (parallel={options.MaxConcurrency}).");

        // Pre-download all unique firmware files once before fanning out parallel workers
        var neededFiles = selected
            .Select(d => d.SelectedTarget.GetAssetFileName())
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (selected.Any(d => d.SelectedTarget.IsEsp8266()) && _currentRelease.Assets.ContainsKey(GitHubFirmwareService.MinimalAssetName))
            neededFiles.Add(GitHubFirmwareService.MinimalAssetName);

        try
        {
            OverallStatusText.Text = "Downloading firmware files...";
            await _firmwareService.PreDownloadAssetsAsync(_currentRelease, neededFiles, msg => Log(msg), queueCt);
        }
        catch (OperationCanceledException)
        {
            _isFlashingBatch = false;
            ScanButton.IsEnabled = true;
            PowerOnStateButton.IsEnabled = true;
            ChannelComboBox.IsEnabled = true;
            ConcurrencyComboBox.IsEnabled = true;
            CancelFlashButton.Visibility = Visibility.Collapsed;
            OverallStatusText.Text = "Update cancelled before flashing started.";
            UpdateCountsAndButtons();
            return;
        }
        catch (Exception ex)
        {
            _isFlashingBatch = false;
            ScanButton.IsEnabled = true;
            PowerOnStateButton.IsEnabled = true;
            ChannelComboBox.IsEnabled = true;
            ConcurrencyComboBox.IsEnabled = true;
            CancelFlashButton.Visibility = Visibility.Collapsed;
            OverallStatusText.Text = $"Firmware download failed: {ex.Message}";
            Log($"ERROR downloading firmware: {ex.Message}");
            MessageBox.Show(this, $"Could not download firmware files: {ex.Message}", "Download Error", MessageBoxButton.OK, MessageBoxImage.Error);
            UpdateCountsAndButtons();
            return;
        }

        var result = await BulkFlashCoordinator.RunBatchAsync(
            selected,
            options.MaxConcurrency,
            device => _flasher.FlashDeviceAsync(device, _currentRelease, options, msg => Log(msg), CancellationToken.None),
            (done, total, okCount, skippedCount) => Dispatcher.BeginInvoke(() =>
            {
                OverallProgressBar.Value = total > 0 ? (double)done / total * 100.0 : 0;
                OverallStatusText.Text = skippedCount > 0
                    ? $"Updating {done} / {total} ({okCount} succeeded, {skippedCount} skipped)..."
                    : $"Updating {done} / {total} ({okCount} succeeded)...";
                UpdateCountsAndButtons();
            }),
            queueCt);

        _isFlashingBatch = false;
        ScanButton.IsEnabled = true;
        PowerOnStateButton.IsEnabled = true;
        ChannelComboBox.IsEnabled = true;
        ConcurrencyComboBox.IsEnabled = true;
        CancelFlashButton.Visibility = Visibility.Collapsed;
        CancelFlashButton.Content = "Cancel Remaining";
        CancelFlashButton.IsEnabled = true;

        string summary = result.WasCancelled
            ? $"Bulk update cancelled: {result.Succeeded} succeeded, {result.Skipped} skipped, {result.Failed} failed."
            : $"Bulk update finished: {result.Succeeded} / {result.Total} succeeded.";
        OverallStatusText.Text = summary;
        Log(summary);
        UpdateCountsAndButtons();
    }

    private void SubnetComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initializing && SubnetComboBox.SelectedItem is SubnetInterfaceInfo info)
            SubnetTextBox.Text = info.Cidr;
    }

    private async void ChannelComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        if (GetSelectedChannel() == FirmwareChannel.LocalFolder && string.IsNullOrWhiteSpace(_localFolder))
        {
            BrowseFolderButton.Visibility = Visibility.Visible;
            PromptLocalFolder();
            return;
        }
        await RefreshFirmwareReleaseAsync();
    }

    private void BrowseFolderButton_Click(object sender, RoutedEventArgs e) => PromptLocalFolder();

    private async void PromptLocalFolder()
    {
        var dlg = new OpenFolderDialog { Title = "Select Folder Containing EZHome Firmware Binaries" };
        if (dlg.ShowDialog(this) == true)
        {
            _localFolder = dlg.FolderName;
            await RefreshFirmwareReleaseAsync();
        }
    }

    private async void RefreshReleaseButton_Click(object sender, RoutedEventArgs e) => await RefreshFirmwareReleaseAsync();

    private void FilterButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender == FilterAllButton) _activeFilter = "All";
        else if (sender == FilterEzHomeButton) _activeFilter = "EZHome";
        else if (sender == FilterOctoButton) _activeFilter = "OctoPrint";
        else if (sender == FilterKlipperButton) _activeFilter = "Klipper";

        FilterAllButton.IsChecked = _activeFilter == "All";
        FilterEzHomeButton.IsChecked = _activeFilter == "EZHome";
        FilterOctoButton.IsChecked = _activeFilter == "OctoPrint";
        FilterKlipperButton.IsChecked = _activeFilter == "Klipper";
        _devicesView.Refresh();
    }

    private void ShowOtherTasmotaCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _devicesView.Refresh();
        UpdateCountsAndButtons();
    }

    private void SelectAllEzHomeButton_Click(object sender, RoutedEventArgs e)
    {
        var candidates = _allDevices
            .Where(x => x.Category == DeviceCategory.EzHome && x.CanFlash && x.SelectedTarget != EzHomeTarget.None && !x.IsUpToDate)
            .ToList();
        foreach (var d in candidates)
            d.IsSelected = true;
        if (candidates.Count == 0 && _allDevices.Any(x => x.Category == DeviceCategory.EzHome && x.IsUpToDate))
            Log("All discovered EZHome devices are already up to date. Check individual boxes to force a re-flash.");
        UpdateCountsAndButtons();
    }

    private void ClearSelectionButton_Click(object sender, RoutedEventArgs e)
    {
        foreach (var d in _allDevices)
            d.IsSelected = false;
        UpdateCountsAndButtons();
    }

    private void DeviceCheckBox_Click(object sender, RoutedEventArgs e) => UpdateCountsAndButtons();
    private void TargetComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateCountsAndButtons();

    private void OpenWebUiButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DiscoveredDevice d })
            OpenUrl(d.WebUrl);
    }

    private void DevicesGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DevicesGrid.SelectedItem is DiscoveredDevice d)
            OpenUrl(d.WebUrl);
    }

    private void CopyIpButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DiscoveredDevice d })
        {
            Clipboard.SetText(d.IpAddress);
            Log($"Copied IP address: {d.IpAddress}");
        }
    }

    private void OpenSshButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DiscoveredDevice d })
        {
            try
            {
                Process.Start(new ProcessStartInfo("cmd.exe", $"/k ssh pi@{d.IpAddress}") { UseShellExecute = true });
                Log($"Launched SSH session to pi@{d.IpAddress}");
            }
            catch (Exception ex)
            {
                Log($"ERROR launching SSH: {ex.Message}");
            }
        }
    }

    private void OpenBackupsButton_Click(object sender, RoutedEventArgs e)
    {
        var dir = TasmotaFlasherService.GetDefaultBackupDirectory();
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
    }

    private void OpenEzHomeRepoButton_Click(object sender, RoutedEventArgs e) => OpenUrl("https://github.com/th3dstudio/EZHome/releases");
    private void OpenSupportButton_Click(object sender, RoutedEventArgs e) => OpenUrl("https://th3dstudio.com/support/");

    private async void CheckUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        await CheckForAppUpdateAsync(silent: false);
    }

    private async Task CheckForAppUpdateAsync(bool silent)
    {
        if (_isUpdatingApp) return;
        CheckUpdateButton.IsEnabled = false;
        try
        {
            var info = await _appUpdater.CheckForUpdateAsync(CancellationToken.None);
            if (info != null)
            {
                _availableAppUpdate = info;
                AppUpdateText.Text = $"Update available: {info.ReleaseName} ({info.AssetSizeBytes / 1_048_576.0:F1} MB)";
                AppUpdateProgressBar.Visibility = Visibility.Collapsed;
                InstallAppUpdateButton.IsEnabled = true;
                InstallAppUpdateButton.Content = "Update & Restart";
                AppUpdateBanner.Visibility = Visibility.Visible;
                Log($"EZFinder update available: {info.TagName} ({info.HtmlUrl})");
            }
            else if (!silent)
            {
                Log($"TH3D EZFinder V{AppUpdaterService.CurrentVersion} is up to date.");
                MessageBox.Show(this, $"You are already running the latest version of TH3D EZFinder (V{AppUpdaterService.CurrentVersion}).", "Up to Date", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
        }
    }

    private async void InstallAppUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_availableAppUpdate == null || _isUpdatingApp) return;

        if (_isFlashingBatch)
        {
            MessageBox.Show(this, "Please wait for active device firmware updates to finish before updating EZFinder.", "Update In Progress", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _isUpdatingApp = true;
        InstallAppUpdateButton.IsEnabled = false;
        InstallAppUpdateButton.Content = "Updating...";
        CheckUpdateButton.IsEnabled = false;
        AppUpdateProgressBar.Visibility = Visibility.Visible;
        AppUpdateProgressBar.Value = 0;

        try
        {
            await _appUpdater.DownloadAndInstallUpdateAsync(
                _availableAppUpdate,
                (pct, msg) => Dispatcher.BeginInvoke(() =>
                {
                    AppUpdateProgressBar.Value = pct;
                    AppUpdateText.Text = msg;
                }),
                CancellationToken.None);

            Log($"Update {_availableAppUpdate.TagName} downloaded and verified. Restarting EZFinder...");
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            _isUpdatingApp = false;
            InstallAppUpdateButton.IsEnabled = true;
            InstallAppUpdateButton.Content = "Update & Restart";
            CheckUpdateButton.IsEnabled = true;
            AppUpdateProgressBar.Visibility = Visibility.Collapsed;
            AppUpdateText.Text = $"Update failed: {ex.Message}";
            Log($"ERROR updating EZFinder: {ex.Message}");
            MessageBox.Show(this, $"Could not install update: {ex.Message}\n\nYou can also download it manually from GitHub Releases.", "Update Failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void AppUpdateNotesButton_Click(object sender, RoutedEventArgs e)
    {
        if (_availableAppUpdate != null)
            OpenUrl(_availableAppUpdate.HtmlUrl);
    }

    private void DismissAppUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingApp) return;
        AppUpdateBanner.Visibility = Visibility.Collapsed;
    }

    private PowerOnStateMode GetSelectedPostFlashPowerOnState()
    {
        if (PostFlashPowerOnComboBox.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            return tag switch
            {
                "Off" => PowerOnStateMode.Off,
                "LastSaved" => PowerOnStateMode.LastSaved,
                "On" => PowerOnStateMode.On,
                _ => PowerOnStateMode.KeepCurrent
            };
        }
        return PowerOnStateMode.KeepCurrent;
    }

    private void PowerOnStateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isFlashingBatch) return;

        bool showOther = ShowOtherTasmotaCheck.IsChecked == true;
        var eligible = _allDevices
            .Where(d => d.CanConfigurePowerOn && (showOther || d.Category != DeviceCategory.OtherTasmota))
            .ToList();

        if (eligible.Count == 0)
        {
            MessageBox.Show(
                this,
                "No configurable EZHome devices found yet.\n\nClick Scan Network first, then use Power-On State to change them in bulk.",
                "No Devices Found",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var dlg = new PowerOnStateDialog(eligible, _flasher, WebPasswordBox.Password, msg => Log(msg))
        {
            Owner = this
        };
        dlg.ShowDialog();
    }

    private void AdvancedToggleButton_Click(object sender, RoutedEventArgs e)
    {
        AdvancedPanel.Visibility = AdvancedToggleButton.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ToggleLogButton_Click(object sender, RoutedEventArgs e)
    {
        LogPanel.Visibility = ToggleLogButton.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ToggleLogButton.Content = ToggleLogButton.IsChecked == true ? "Hide Log" : "Show Log";
    }

    private void CopyLogButton_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(LogTextBox.Text);
    }

    private void ClearLogButton_Click(object sender, RoutedEventArgs e)
    {
        LogTextBox.Clear();
    }

    private void Log(string message)
    {
        Dispatcher.BeginInvoke(() =>
        {
            LogTextBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
            LogTextBox.ScrollToEnd();
        });
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // Ignore browser launch failures
        }
    }
}
