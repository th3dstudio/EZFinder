using System.Windows;
using EZFinder.Models;

namespace EZFinder.Views;

public sealed class ConfirmFlashRow
{
    public string DisplayName { get; init; } = string.Empty;
    public string IpAddress { get; init; } = string.Empty;
    public string ChipFamily { get; init; } = string.Empty;
    public string FirmwareVersion { get; init; } = string.Empty;
    public string DetectedModel { get; init; } = string.Empty;
    public string TargetFileName { get; init; } = string.Empty;
    public bool IsManuallyOverridden { get; init; }
    public Visibility OverrideVisibility => IsManuallyOverridden ? Visibility.Visible : Visibility.Collapsed;
}

public partial class ConfirmFlashDialog : Window
{
    public ConfirmFlashDialog(
        IReadOnlyList<DiscoveredDevice> devices,
        FirmwareReleaseInfo release,
        FlashOptions options)
    {
        InitializeComponent();

        var rows = devices.Select(d => new ConfirmFlashRow
        {
            DisplayName = d.DisplayName,
            IpAddress = d.IpAddress,
            ChipFamily = d.ChipFamily,
            FirmwareVersion = d.FirmwareVersion,
            DetectedModel = d.DetectedModel,
            TargetFileName = d.SelectedTarget.GetAssetFileName(),
            IsManuallyOverridden = d.IsManuallyOverridden
        }).ToList();

        ConfirmGrid.ItemsSource = rows;

        int overridden = rows.Count(r => r.IsManuallyOverridden);
        string wifiNote = options.ApplyWifiTuning ? "Yes (WifiPower 200, No-Sleep, ARP 30s, AP scan)" : "No";
        string powerOnNote = PowerOnStateHelper.FormatTargetName(options.PostFlashPowerOnState);
        SummaryText.Text =
            $"Devices: {rows.Count}  |  Source: {release.SummaryLabel}  |  Concurrency: {options.MaxConcurrency}  |  " +
            $"Wi-Fi Tuning: {wifiNote}  |  Power-On State: {powerOnNote}\nPre-flash config backups (.dmp) will be saved to: {options.BackupDirectory}";

        WarningCountText.Text = overridden > 0
            ? $"Note: {overridden} device(s) have a manually changed firmware target (highlighted above)."
            : string.Empty;
    }

    private void ConfirmCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        StartFlashButton.IsEnabled = ConfirmCheckBox.IsChecked == true;
    }

    private void StartFlashButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
