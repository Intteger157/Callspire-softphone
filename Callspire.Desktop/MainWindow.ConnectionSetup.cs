using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Newtonsoft.Json;
using Softphone.Provisioning;

namespace Softphone
{
    public partial class MainWindow
    {
        private ConnectionSetupWindow? _connectionSetupWindow;
        private bool _provisionLinkReceived;

        private void TryShowConnectionSetupOnStartup()
        {
            if (_provisionLinkReceived || _browserCallRequested || Application.Current is App { HasPendingBrowserCall: true })
                return;

            try
            {
                var path = AppDataHelper.GetSettingsFilePath();
                var settings = File.Exists(path) ? JsonConvert.DeserializeObject<AppSettings>(File.ReadAllText(path)) : new AppSettings();
                if (settings != null && !settings.ConnectionSetupDismissed && !HasSavedPhoneConnection(settings))
                    ShowConnectionSetup();
            }
            catch (Exception ex)
            {
                Log($"[Connection setup] Could not read existing settings: {ex.GetType().Name}");
            }
        }

        private static bool HasSavedPhoneConnection(AppSettings settings) =>
            !string.IsNullOrWhiteSpace(settings.SipServer) ||
            !string.IsNullOrWhiteSpace(settings.SipUsername) ||
            !string.IsNullOrWhiteSpace(settings.SipServer2) ||
            !string.IsNullOrWhiteSpace(settings.SipUsername2) ||
            !string.IsNullOrWhiteSpace(settings.WebRtcUsername) ||
            !string.IsNullOrWhiteSpace(settings.WebRtcUsername2) ||
            AppSettings.HasMeaningfulWebRtcWsUri(settings.WebRtcWsUri) ||
            AppSettings.HasMeaningfulWebRtcWsUri(settings.WebRtcWsUri2);

        internal void HandleProvisionLink(string url)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(() => HandleProvisionLink(url));
                return;
            }

            _provisionLinkReceived = true;
            Dispatcher.BeginInvoke(() =>
            {
                WindowForegroundHelper.RequestUserAttention(this);
                ShowConnectionSetup(url);
            }, DispatcherPriority.ApplicationIdle);
        }

        internal void OpenProvisioning() => ShowConnectionSetup(fromSettings: true);

        private void ShowConnectionSetup(string? provisionLink = null, bool fromSettings = false)
        {
            if (_connectionSetupWindow is { } existing)
            {
                existing.Activate();
                if (provisionLink != null)
                    existing.AcceptProvisionLink(provisionLink);
                return;
            }

            CloseProfileMenu();
            var window = new ConnectionSetupWindow(this, provisionLink, fromSettings);
            _connectionSetupWindow = window;
            try
            {
                window.ShowDialog();
            }
            finally
            {
                _connectionSetupWindow = null;
            }

            if (window.OpenManualSettings)
                OpenSettings(showConnections: true);
        }

        private void ProfileSetupConnection_Click(object sender, RoutedEventArgs e) => ShowConnectionSetup();

        internal async Task ApplyProvisionedConnectionAsync(ProvisionRedeemService.Result result)
        {
            if (result.Settings is not { } settings) return;

            try
            {
                if (result.ConnectionSlot == CallConnectionSlot.Secondary)
                {
                    _settingsPane?.ReloadAfterProvisioning();
                    await ReconnectProvisionedAdditionalLineAsync();
                    return;
                }

                InitializeMikoPbxCdrService(settings);
                if (!result.KommoConfigured && result.GatewayAuthorized && _mikoPbxCdrService != null)
                {
                    try
                    {
                        var status = await _mikoPbxCdrService.GetKommoStatusAsync();
                        _cachedKommoGatewayStatus = status;
                        if (status is { Excluded: false } && (status.UploadEnabled || status.KommoUserId > 0))
                            AppDataHelper.UpdateSettings(saved => AppDataHelper.ApplyProvisionGatewayKommo(saved, status.Subdomain));
                    }
                    catch (Exception ex)
                    {
                        Log($"[Connection setup] Gateway Kommo status check failed: {ex.Message}");
                    }
                }

                using var gatewaySyncTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                await EnsureGatewayTurnSyncedBeforeConnectAsync(gatewaySyncTimeout.Token);
                _settingsPane?.ReloadAfterProvisioning();
                await ReconnectFromSettingsAsync();
            }
            catch (Exception ex)
            {
                Log($"[Connection setup] Could not reconnect after setup: {ex.Message}");
            }
        }

        private bool _additionalProvisionReconnectPending;

        private async Task ReconnectProvisionedAdditionalLineAsync()
        {
            if (_additionalProvisionReconnectPending)
                return;

            _additionalProvisionReconnectPending = true;
            try
            {
                while (_sipService2?.IsOccupiedForStackRefresh == true || CallHandlingHelpers.IsWebRtcCallActive(WebRtcService.Secondary))
                {
                    await Task.Delay(TimeSpan.FromSeconds(1));
                    if (Dispatcher.HasShutdownStarted)
                        return;
                }

                await InitializeSecondConnectionAsync(forceReconnect: true);
                UpdateCallButtonMode();
            }
            finally
            {
                _additionalProvisionReconnectPending = false;
            }
        }
    }
}
