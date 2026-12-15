#if WINDOWS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Softphone
{
    public partial class MainWindow
    {
        private string? _profileAccountAddress;
        private bool _profileMainLineConfigured;
        private bool _profileAmoCrmEnabled;
        private bool _profileAmoCrmReconnecting;
        private bool _profileGatewayChecking;
        private bool _profileGatewayConnected;
        private bool _profileGatewayEnabled;
        private DispatcherTimer? _profileGatewayTimer;

        private void ProfileButton_Click(object sender, RoutedEventArgs e)
        {
            if (ProfileMenu.IsVisible)
            {
                CloseProfileMenu(restoreFocus: true);
                return;
            }

            UpdateUserAccountInfo();
            UpdateConnectionStatus();
            ProfileCopyButton.Content = "Copy";
            ProfileSetupConnection.Visibility = HasSavedPhoneConnection(AppDataHelper.LoadSettingsOrNew())
                ? Visibility.Collapsed
                : Visibility.Visible;
            ProfileMenu.Visibility = Visibility.Visible;
            UpdateProfileReconnectButtons();

            if (SystemParameters.ClientAreaAnimation)
            {
                ProfileMenu.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(130)) { FillBehavior = FillBehavior.Stop });
            }

            PreviewMouseDown += ProfileWindow_PreviewMouseDown;
            PreviewKeyDown += ProfileWindow_PreviewKeyDown;
            Deactivated += ProfileWindow_Deactivated;
            (ProfileCopyButton.IsEnabled ? ProfileCopyButton : ProfileAudioButton).Focus();
        }

        private void CloseProfileMenu(bool restoreFocus = false)
        {
            if (ProfileMenu?.Visibility != Visibility.Visible)
                return;

            ProfileMenu.Visibility = Visibility.Collapsed;
            UpdateProfileConnectionNotice();
            PreviewMouseDown -= ProfileWindow_PreviewMouseDown;
            PreviewKeyDown -= ProfileWindow_PreviewKeyDown;
            Deactivated -= ProfileWindow_Deactivated;
            if (restoreFocus)
                ProfileButton.Focus();
        }

        private void ProfileWindow_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (!ProfileMenu.IsMouseOver && !ProfileButton.IsMouseOver)
                CloseProfileMenu();
        }

        private void ProfileWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape)
                return;

            e.Handled = true;
            CloseProfileMenu(restoreFocus: true);
        }

        private void ProfileWindow_Deactivated(object? sender, EventArgs e) => CloseProfileMenu();

        private void ProfileCopyButton_Click(object sender, RoutedEventArgs e)
        {
            if (_profileAccountAddress is not string address)
                return;

            try
            {
                Clipboard.SetText(address);
                ProfileCopyButton.Content = "Copied";
            }
            catch (ExternalException ex)
            {
                Log($"[Profile] Could not copy account address: {ex.Message}");
                ProfileCopyButton.Content = "Try again";
            }
        }

        private void ProfileAudioButton_Click(object sender, RoutedEventArgs e)
        {
            CloseProfileMenu();
            OpenSettings(showAudio: true);
        }

        private async void ProfileReconnectButton_Click(object sender, RoutedEventArgs e)
        {
            UpdateProfileReconnectButtons();
            if (sender is not Button { IsVisible: true, IsEnabled: true } button)
                return;

            if (button == ProfileReconnectGateway)
                await RefreshProfileGatewayStatusAsync(reconnect: true);
            else if (button == ProfileReconnectAmoCrm)
                await ReconnectProfileAmoCrmAsync();
            else
                await RefreshPhoneConnectionAsync(secondary: button == ProfileReconnectSecondary);
        }

        private void UpdateProfileReconnectButtons()
        {
            if (ProfileReconnectMain == null)
                return;

            var callActive = OriginateCoordinator.IsPending || CallHandlingHelpers.FindExistingCallWindow() != null ||
                             CallHandlingHelpers.IsWebRtcCallActive() ||
                             _sipService?.IsInCall == true || _sipService2?.IsInCall == true;
            ProfileReconnectMain.IsEnabled = _profileMainLineConfigured && !_profileMainReconnecting && !callActive;
            ProfileReconnectSecondary.IsEnabled = !_profileSecondaryReconnecting && !callActive;
            ProfileReconnectGateway.IsEnabled = _profileGatewayEnabled && !_profileGatewayChecking;
            ProfileReconnectAmoCrm.IsEnabled = _profileAmoCrmEnabled && !_profileAmoCrmReconnecting;
            ProfileReconnectMain.Content = _profileMainReconnecting ? "Reconnecting…" : "Reconnect";
            ProfileReconnectSecondary.Content = _profileSecondaryReconnecting ? "Reconnecting…" : "Reconnect";
            ProfileReconnectAmoCrm.Content = _profileAmoCrmReconnecting ? "Reconnecting…" : "Reconnect";
            UpdateProfileConnectionNotice();
        }

        private void UpdateProfileConnectionNotice()
        {
            if (ProfileConnectionNotice == null)
                return;

            var issues = new List<string>(4);
            bool mainDown = _profileMainLineConfigured && !IsMainConnectionReady();
            if (SipAuthFailureBanner.Visibility == Visibility.Visible)
                issues.Add($"{MainConnectionStatusLabelTextBlock.Text} · Recent SIP authentication failures");
            else if (_profileMainReconnecting || mainDown)
                issues.Add($"{MainConnectionStatusLabelTextBlock.Text} · {MainStatusTextBlock.Text}");

            if (SecondaryStatusPanel.Visibility == Visibility.Visible &&
                (_profileSecondaryReconnecting || !IsSecondConnectionConnected()))
                issues.Add($"{SecondaryConnectionStatusLabelTextBlock.Text} · {SecondaryStatusTextBlock.Text}");
            if (_profileGatewayEnabled && !_profileGatewayConnected)
                issues.Add($"PBX Gateway · {GatewayStatusTextBlock.Text}");
            if (_profileAmoCrmEnabled && (_profileAmoCrmReconnecting || AmoCrmStatusTextBlock.Text != "Connected"))
                issues.Add($"amoCRM · {AmoCrmStatusTextBlock.Text}");

            string brushKey = mainDown && !_profileMainReconnecting ? "AccentRedBrush"
                : issues.Count > 0 ? "ConnectionAttentionBrush"
                : _profileMainLineConfigured && IsMainConnectionReady() ? "AccentGreenBrush" : "TextSecondaryBrush";
            ProfileStatusDot.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, brushKey);
            ProfileConnectionNoticeText.Text = issues.FirstOrDefault() ?? "";
            ProfileConnectionNoticeMore.Text = issues.Count == 2 ? "1 more connection status" : $"{issues.Count - 1} more connection statuses";
            ProfileConnectionNoticeMore.Visibility = issues.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            ProfileConnectionNotice.Visibility = issues.Count > 0 && ProfileMenu.Visibility != Visibility.Visible
                && DialerWorkspace.Visibility == Visibility.Visible
                ? Visibility.Visible : Visibility.Collapsed;
            ProfileButton.ToolTip = issues.Count > 0 ? string.Join(Environment.NewLine, issues) : "Profile and connections";
        }

        private async Task ReconnectProfileAmoCrmAsync()
        {
            _profileAmoCrmReconnecting = true;
            UpdateAmoCrmConnectionStatus();
            UpdateProfileReconnectButtons();
            try
            {
                await InitializeAmoCrmServiceAsync(AppDataHelper.LoadSettingsOrNew());
            }
            finally
            {
                _profileAmoCrmReconnecting = false;
                UpdateConnectionStatus();
            }
        }

        private void StartProfileGatewayMonitor()
        {
            if (_profileGatewayTimer != null)
                return;

            _profileGatewayTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            _profileGatewayTimer.Tick += async (_, _) => await RefreshProfileGatewayStatusAsync();
            _profileGatewayTimer.Start();
            _ = RefreshProfileGatewayStatusAsync();
        }

        internal void RefreshProfileGatewayAfterSettingsChange()
        {
            Dispatcher.BeginInvoke(new Action(() => _ = RefreshProfileGatewayStatusAsync()));
        }

        private async Task RefreshProfileGatewayStatusAsync(bool reconnect = false)
        {
            if (_profileGatewayTimer == null || _profileGatewayChecking)
                return;

            var settings = AppDataHelper.LoadSettingsOrNew();
            _profileGatewayEnabled = settings.EnableMikoPbxCdr;
            var url = settings.MikoPbxCdrServiceUrl;
            var token = string.IsNullOrEmpty(settings.MikoPbxCdrTokenEncrypted)
                ? null : TokenEncryption.Decrypt(settings.MikoPbxCdrTokenEncrypted);
            if (!_profileGatewayEnabled)
            {
                SetProfileGatewayStatus("Disabled", false);
                return;
            }
            if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(settings.MikoPbxExtension) ||
                string.IsNullOrEmpty(token))
            {
                SetProfileGatewayStatus(string.IsNullOrEmpty(url) || string.IsNullOrWhiteSpace(settings.MikoPbxExtension)
                    ? "Not configured" : "Not authorized", false);
                if (reconnect)
                    OpenSettings(showIntegrations: true);
                return;
            }

            _profileGatewayChecking = true;
            if (reconnect || GatewayStatusTextBlock.Text == "Disabled")
                SetProfileGatewayStatus(reconnect ? "Reconnecting…" : "Checking connection…", false);
            else
                ProfileReconnectGateway.IsEnabled = false;

            try
            {
                var (message, connected) = await MikoPbxCdrService.ProbeGatewayAsync(url, token);
                if (_profileGatewayTimer == null)
                    return;

                var current = AppDataHelper.LoadSettingsOrNew();
                if (!current.EnableMikoPbxCdr || current.MikoPbxCdrServiceUrl != url ||
                    current.MikoPbxExtension != settings.MikoPbxExtension ||
                    current.MikoPbxCdrTokenEncrypted != settings.MikoPbxCdrTokenEncrypted)
                {
                    RefreshProfileGatewayAfterSettingsChange();
                    return;
                }

                SetProfileGatewayStatus(message, connected);
                if (reconnect && connected)
                {
                    if (_mikoPbxCdrService == null)
                        InitializeMikoPbxCdrService(settings);
                    else
                        _ = LoadCallerIdsAsync(settings);
                }
                else if (reconnect && message == "Session expired")
                    OpenSettings(showIntegrations: true);
            }
            catch (Exception ex)
            {
                Log($"[Profile] PBX Gateway check failed: {ex.Message}");
                SetProfileGatewayStatus("Connection check failed", false);
            }
            finally
            {
                _profileGatewayChecking = false;
                UpdateProfileReconnectButtons();
            }
        }

        private void SetProfileGatewayStatus(string status, bool connected)
        {
            _profileGatewayConnected = connected;
            GatewayStatusTextBlock.Text = status;
            GatewayStatusIndicator.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty,
                connected ? "AccentGreenBrush" : _profileGatewayEnabled ? "ConnectionAttentionBrush" : "TextSecondaryBrush");
            UpdateProfileReconnectButtons();
        }

        private void UpdateProfileAccount(string username, string server, AppSettings? settings = null)
        {
            _profileMainLineConfigured = username.Length > 0 && server.Length > 0;
            var address = username.Length == 0 ? null : server.Length == 0 ? username : $"{username}@{server}";
            if (!string.Equals(_profileAccountAddress, address, StringComparison.Ordinal))
                ProfileCopyButton.Content = "Copy";
            _profileAccountAddress = address;
            ProfileAccountAddress.Text = address ?? "No account configured";
            ProfileCopyButton.IsEnabled = address != null;

            var accountExtension = username.Split('@', 2)[0].Trim();
            string? name = null;
            if (settings is { EnableMikoPbxCdr: true, MikoPbxExtension: { Length: > 0 } gatewayExtension } &&
                _mikoPbxCdrService?.UserIdentity is { } identity &&
                ExtensionsLooselyMatch(accountExtension, identity.Extension) &&
                ExtensionsLooselyMatch(gatewayExtension, identity.Extension))
                name = identity.DisplayName;

            ProfileAccountName.Text = name ?? "Account";
            ProfileInitials.Text = name == null ? "S" : string.Concat(Regex.Matches(name, @"(?<![\p{L}\p{M}])\p{L}\p{M}*")
                .Take(2).Select(match => match.Value.ToUpperInvariant()));
            UpdateProfileReconnectButtons();
        }
    }
}
#endif
