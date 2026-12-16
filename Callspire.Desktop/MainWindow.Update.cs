using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;

namespace Softphone;

public partial class MainWindow
{
    private (UpdateCheckResult Release, string CurrentVersion)? _startupUpdate;

    private async Task CheckForUpdatesOnStartupAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            if (_isShuttingDown)
                return;

            var release = await UpdateService.CheckGitHubAsync();
            if (!_isShuttingDown)
                ShowStartupUpdateNotice(release, UpdateService.GetCurrentVersion());
        }
        catch (Exception ex)
        {
            Log($"[MainWindow] Startup update check failed: {ex.Message}");
        }
    }

    private void ShowStartupUpdateNotice(UpdateCheckResult release, string currentVersion)
    {
        if (release.NewestAvailable(currentVersion) is not { } update)
            return;

        _startupUpdate = (release, currentVersion);
        StartupUpdateNoticeTitle.Text = update.Mandatory ? "Update required" : "Update available";
        StartupUpdateNoticeVersion.Text = $"Version {update.Version.TrimStart('v', 'V')}";
        StartupUpdateDismissButton.Visibility = update.Mandatory ? Visibility.Collapsed : Visibility.Visible;
        StartupUpdateNotice.Visibility = Visibility.Visible;

        if (StartupUpdateNoticeTitle.IsVisible && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(StartupUpdateNoticeTitle)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void DismissStartupUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (StartupUpdateNotice.IsKeyboardFocusWithin)
            DialerButton.Focus();

        _startupUpdate = null;
        StartupUpdateNotice.Visibility = Visibility.Collapsed;
    }

    private void ViewStartupUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_startupUpdate is { } update)
            OpenUpdateWindow(update.Release, update.CurrentVersion);
    }

    internal void OpenUpdateWindow(UpdateCheckResult release, string currentVersion)
    {
        if (_isShuttingDown)
            return;

        var existing = Application.Current.Windows.OfType<UpdateAvailableWindow>().FirstOrDefault();
        if (existing != null)
        {
            if (existing.WindowState == WindowState.Minimized)
                existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }

        var updateWindow = new UpdateAvailableWindow(release, currentVersion);
        CenterNonOwnedWindowOverThis(updateWindow);
        updateWindow.Show();
    }
}
