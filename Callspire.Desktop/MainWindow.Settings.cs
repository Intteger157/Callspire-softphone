using System.Windows;
using System.Windows.Controls;

namespace Softphone;

public partial class MainWindow
{
    private SettingsPane? _settingsPane;
    private Grid? _viewBeforeSettings;

    internal bool IsCallInProgress => _inlineCall != null || OriginateCoordinator.IsPending ||
        CallHandlingHelpers.FindExistingCallWindow() != null || CallHandlingHelpers.IsWebRtcCallActive() ||
        _sipService?.IsInCall == true || _sipService2?.IsInCall == true;

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (SettingsWorkspace.Visibility == Visibility.Visible)
            CloseSettings();
        else
            OpenSettings();
    }

    private void OpenSettings(bool showAudio = false, bool showIntegrations = false, bool showConnections = false,
        bool showAbout = false)
    {
        if (SettingsWorkspace.Visibility != Visibility.Visible)
            _viewBeforeSettings = HistoryView.IsVisible ? HistoryView : StatisticsView.IsVisible ? StatisticsView : DialerView;

        if (_settingsPane == null)
        {
            _settingsPane = new SettingsPane(this);
            SettingsWorkspace.Children.Add(_settingsPane);
            if (_availableUpdate is { } update)
                _settingsPane.ShowAvailableUpdate(update.Info, update.CurrentVersion);
        }

        ShowView(SettingsWorkspace);
        _settingsPane.RefreshOnOpen();
        if (showAudio)
            _settingsPane.ShowAudioSettings();
        else if (showIntegrations)
            _settingsPane.ShowIntegrationsSettings();
        else if (showConnections)
            _settingsPane.ShowConnectionSettings();
        else if (showAbout)
            _settingsPane.ShowAboutSettings();
        _settingsPane.FocusSelectedSection();
    }

    internal void CloseSettings()
    {
        ShowView(_viewBeforeSettings ?? DialerView);
        SettingsButton.Focus();
    }
}
