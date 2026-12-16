using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;

namespace Softphone;

public partial class MainWindow
{
    private (UpdateInfo Info, string CurrentVersion)? _availableUpdate;

    private async Task CheckForUpdatesOnStartupAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            if (_isShuttingDown)
                return;

            var release = await UpdateService.CheckGitHubAsync();
            ShowAvailableUpdate(release, UpdateService.GetCurrentVersion());
        }
        catch (Exception ex)
        {
            Log($"[MainWindow] Startup update check failed: {ex.Message}");
        }
    }

    internal bool ShowAvailableUpdate(UpdateCheckResult release, string currentVersion)
    {
        if (_isShuttingDown || release.NewestAvailable(currentVersion) is not { } update)
            return false;
        if (_availableUpdate is { } known && UpdateService.CompareVersions(update.Version, known.Info.Version) < 0)
            return true;

        _availableUpdate = (update, currentVersion);
        StartupUpdateNoticeTitle.Text = update.Mandatory ? "Update required" : "Update available";
        StartupUpdateNoticeVersion.Text = $"Version {update.Version.TrimStart('v', 'V')}";
        StartupUpdateNotice.Visibility = Visibility.Visible;
        _settingsPane?.ShowAvailableUpdate(update, currentVersion);

        if (StartupUpdateNoticeTitle.IsVisible && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(StartupUpdateNoticeTitle)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        return true;
    }

    private void ViewStartupUpdate_Click(object sender, RoutedEventArgs e) => OpenSettings(showAbout: true);
}
