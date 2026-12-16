using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;

namespace Softphone;

public partial class SettingsPane
{
    private UpdateInfo? _availableWindowsUpdate;
    private CancellationTokenSource? _updateDownload;
    private string? _downloadedInstallerPath;
    private bool _startingInstaller;

    private void AboutButton_Click(object sender, RoutedEventArgs e) => ShowAboutSettings();

    internal void ShowAboutSettings()
    {
        UpdateButtonSelection(AboutButton);
        ShowView(AboutSettingsView);
        VersionTextBlock.Text = $"Version: {UpdateService.GetCurrentVersion()}";
    }

    internal void ShowAvailableUpdate(UpdateInfo update, string currentVersion)
    {
        if (_availableWindowsUpdate is not { } previous || previous.Version != update.Version ||
            previous.PlatformUrl != update.PlatformUrl ||
            !string.Equals(previous.PlatformSha256, update.PlatformSha256, StringComparison.OrdinalIgnoreCase))
        {
            _availableWindowsUpdate = update;
            _updateDownload?.Cancel();
            _downloadedInstallerPath = null;
            UpdateDownloadProgress.Visibility = Visibility.Collapsed;
            ShowInstallerStatus(null);
        }

        AvailableUpdateTitle.Text = update.Mandatory ? "Update required" : "Update available";
        CurrentUpdateVersion.Text = currentVersion.TrimStart('v', 'V');
        AvailableUpdateVersion.Text = update.Version.TrimStart('v', 'V');
        UpdateCheckPanel.Visibility = Visibility.Collapsed;
        AvailableUpdatePanel.Visibility = Visibility.Visible;
        ViewUpdateReleaseButton.Visibility = update.ReleasePageUri == null ? Visibility.Collapsed : Visibility.Visible;
        RefreshInstallerActions();
    }

    private async void CheckForUpdatesButton_Click(object sender, RoutedEventArgs e)
    {
        CheckForUpdatesButton.IsEnabled = false;
        CheckForUpdatesButton.Content = "Checking…";
        try
        {
            var updateBundle = await UpdateService.CheckGitHubAsync(forceCheck: true);
            if (!_host.ShowAvailableUpdate(updateBundle, UpdateService.GetCurrentVersion()))
                UpdateCheckStatus.Text = "No newer version found.";
        }
        catch (Exception ex)
        {
            MainWindow.Log($"[SettingsPane] Error checking for updates: {ex.Message}");
            UpdateCheckStatus.Text = "Couldn't check for updates. Please try again.";
        }
        finally
        {
            CheckForUpdatesButton.IsEnabled = true;
            CheckForUpdatesButton.Content = "Check for updates";
        }
    }

    private void ViewUpdateReleaseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_availableWindowsUpdate?.ReleasePageUri is not { } releasePage)
            return;

        try
        {
            Process.Start(new ProcessStartInfo(releasePage.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            MainWindow.Log($"[SettingsPane] Could not open GitHub release: {ex.Message}");
            ShowInstallerStatus("Couldn't open the GitHub release page in your browser.", isError: true);
        }
    }

    private async void UpdateInstallerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_availableWindowsUpdate is not { } update || _startingInstaller)
            return;

        if (_updateDownload is { } download)
        {
            download.Cancel();
            RefreshInstallerActions();
            return;
        }

        if (_downloadedInstallerPath is { } installer)
            await StartInstallerAsync(update, installer);
        else
            await DownloadInstallerAsync(update);
    }

    private async Task DownloadInstallerAsync(UpdateInfo update)
    {
        using var download = new CancellationTokenSource();
        _updateDownload = download;
        RefreshInstallerActions();

        string? temporaryPath = null;
        try
        {
            string fileName = Path.GetFileName(new Uri(update.PlatformUrl).LocalPath);
            if (Path.GetExtension(fileName).ToLowerInvariant() is not (".exe" or ".msi"))
                throw new InvalidDataException("The update asset is not a Windows installer.");

            string targetDirectory = AppDataHelper.GetUpdatesDirectory();
            temporaryPath = Path.Combine(targetDirectory, Guid.NewGuid().ToString("N") + ".download");
            string installerPath = Path.Combine(targetDirectory, fileName);

            UpdateDownloadProgress.Value = 0;
            UpdateDownloadProgress.IsIndeterminate = true;
            UpdateDownloadProgress.Visibility = Visibility.Visible;
            ShowInstallerStatus("Downloading update…");

            await CopyInstallerAsync(update.PlatformUrl, temporaryPath, download.Token);
            download.Token.ThrowIfCancellationRequested();
            UpdateDownloadProgress.IsIndeterminate = true;
            ShowInstallerStatus("Verifying installer…");
            bool verified = await Task.Run(() => UpdateService.VerifyFileHash(temporaryPath, update.PlatformSha256), download.Token);
            download.Token.ThrowIfCancellationRequested();
            if (!verified)
            {
                ShowInstallerStatus("The downloaded file failed verification. Download the update again.", isError: true);
                return;
            }

            File.Move(temporaryPath, installerPath, overwrite: true);
            temporaryPath = null;
            _downloadedInstallerPath = installerPath;
            ShowInstallerStatus("Download complete. Start the installer to finish updating Callspire.");
        }
        catch (OperationCanceledException) when (download.IsCancellationRequested)
        {
            if (_availableWindowsUpdate == update)
                ShowInstallerStatus("Download canceled.");
        }
        catch (Exception ex)
        {
            MainWindow.Log($"[SettingsPane] Update download failed: {ex.Message}");
            if (_availableWindowsUpdate == update)
                ShowInstallerStatus("Couldn't download the update. Try again or open the release on GitHub.", isError: true);
        }
        finally
        {
            if (temporaryPath != null)
            {
                try { File.Delete(temporaryPath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    MainWindow.Log($"[SettingsPane] Update download cleanup failed: {ex.Message}");
                }
            }

            _updateDownload = null;
            UpdateDownloadProgress.Visibility = Visibility.Collapsed;
            RefreshInstallerActions();
        }
    }

    private async Task CopyInstallerAsync(string url, string destination, CancellationToken cancellationToken)
    {
        using var response = await GitHubUpdateService.OpenInstallerDownloadAsync(url, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        long totalBytes = response.Content.Headers.ContentLength.GetValueOrDefault();
        UpdateDownloadProgress.IsIndeterminate = totalBytes <= 0;

        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        var buffer = new byte[81920];
        long bytesRead = 0;
        int read;
        while ((read = await input.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            bytesRead += read;
            if (totalBytes <= 0)
                continue;

            int percent = (int)Math.Min(100, 100.0 * bytesRead / totalBytes);
            if (percent > UpdateDownloadProgress.Value)
            {
                UpdateDownloadProgress.Value = percent;
                UpdateInstallerStatus.Text = $"Downloading update… {percent}%";
            }
        }
    }

    private async Task StartInstallerAsync(UpdateInfo update, string installerPath)
    {
        _startingInstaller = true;
        RefreshInstallerActions();
        try
        {
            ShowInstallerStatus("Verifying installer…");
            bool verified = await Task.Run(() => File.Exists(installerPath) &&
                UpdateService.VerifyFileHash(installerPath, update.PlatformSha256));
            if (_availableWindowsUpdate != update)
                return;

            if (!verified)
            {
                _downloadedInstallerPath = null;
                ShowInstallerStatus("The installer is missing or failed verification. Download the update again.", isError: true);
                return;
            }

            if (_host.IsCallInProgress)
            {
                ShowInstallerStatus("End the active call before starting the installer.", isError: true);
                return;
            }

            using var installer = Process.Start(new ProcessStartInfo(installerPath) { UseShellExecute = true });
            if (installer == null)
                throw new InvalidOperationException("Windows did not start the installer.");

            Application.Current.Shutdown();
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            ShowInstallerStatus("Installation canceled. You can start the installer again.");
        }
        catch (Exception ex)
        {
            MainWindow.Log($"[SettingsPane] Could not start installer: {ex.Message}");
            ShowInstallerStatus("Couldn't start the installer. Try again or open the release on GitHub.", isError: true);
        }
        finally
        {
            _startingInstaller = false;
            RefreshInstallerActions();
        }
    }

    private void RefreshInstallerActions()
    {
        UpdateInstallerButton.Content = _updateDownload != null ? "Cancel download" :
            _downloadedInstallerPath != null ? "Start installer" : "Download update";
        UpdateInstallerButton.IsEnabled = !_startingInstaller && _updateDownload?.IsCancellationRequested != true;
        ViewUpdateReleaseButton.IsEnabled = !_startingInstaller && _updateDownload == null;
    }

    private void ShowInstallerStatus(string? message, bool isError = false)
    {
        UpdateInstallerStatus.Text = message;
        UpdateInstallerStatus.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
        UpdateInstallerStatus.SetResourceReference(ForegroundProperty, isError ? "CallStatusRedBrush" : "TextSecondaryBrush");
        if (UpdateInstallerStatus.IsVisible && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(UpdateInstallerStatus)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
