#if WINDOWS
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Softphone
{
    public partial class MainWindow
    {
        private TaskCompletionSource<OutgoingCallRoute?>? _browserCallerIdChoice;
        private DispatcherTimer? _browserCallerIdWheelTimer;
        private double _browserCallerIdWheelTarget;
        private CancellationTokenSource? _browserCallCancellation;
        private (string Number, long? LeadId)? _browserCallTarget;
        private (string Number, long? LeadId, bool NeedsSettings)? _browserCallFailure;
        private bool _browserCallRequested;

        public async void InitiateCallFromBrowser(string number, long? leadId = null)
        {
            _browserCallRequested = true;
            if (CallHandlingHelpers.FindExistingCallWindow() is CallWindow activeCall)
            {
                activeCall.FocusCall(requestAttention: true);
                return;
            }

            var target = (NormalizePhoneForDial(number), leadId);
            if (_browserCallCancellation != null && _browserCallTarget == target)
            {
                WindowForegroundHelper.RequestUserAttention(this);
                return;
            }

            CancelBrowserCall();
            using var attempt = new CancellationTokenSource();
            _browserCallCancellation = attempt;
            _browserCallTarget = target;
            WindowForegroundHelper.RequestUserAttention(this);
            try
            {
                var settings = AppDataHelper.LoadSettingsOrNew();
                bool mainConfigured = ShouldUseWebRtcForConnection(secondary: false)
                    ? AppSettings.HasMeaningfulWebRtcWsUri(settings.WebRtcWsUri) &&
                      !string.IsNullOrEmpty(AppSettings.EffectiveMainWebRtcUsername(settings))
                    : !string.IsNullOrWhiteSpace(settings.SipServer) && !string.IsNullOrWhiteSpace(settings.SipUsername);
                bool secondaryConfigured = IsSecondaryConfiguredInSettings(settings);
                if (!mainConfigured && !secondaryConfigured && !IsMainConnectionReady() && !IsSecondConnectionConnected())
                {
                    ShowBrowserCallFailure(number, leadId, "No phone line is configured. Open Settings to add a SIP or WebRTC connection.",
                        needsSettings: true);
                    return;
                }

                if (!BrowserCallConnectionsReady(mainConfigured, secondaryConfigured, allowOneLine: false))
                    ShowBrowserCallStatus(number, "Connecting to the PBX",
                        "The call will continue when a phone line is ready.");

                if (!await WaitForBrowserCallConnectionsAsync(mainConfigured, secondaryConfigured, attempt.Token))
                {
                    bool lineAvailable = IsMainConnectionReady() || IsSecondConnectionConnected();
                    ShowBrowserCallFailure(number, leadId, lineAvailable
                        ? "The outgoing numbers could not be loaded from PBX Gateway. Try again."
                        : "The softphone couldn't connect a phone line. Check your connection or try again.");
                    return;
                }

                attempt.Token.ThrowIfCancellationRequested();
                if (CallHandlingHelpers.FindExistingCallWindow() is CallWindow existingCall)
                {
                    HideBrowserCallStatus();
                    existingCall.FocusCall();
                    return;
                }

                await PerformBrowserCallAsync(number, leadId, GetOutgoingCallRoutes());
            }
            catch (OperationCanceledException) when (attempt.IsCancellationRequested)
            {
                Log("[Browser call] Request cancelled.");
            }
            catch (Exception ex)
            {
                Log($"[Browser call] Could not start: {ex.Message}");
                if (ReferenceEquals(_browserCallCancellation, attempt))
                    ShowBrowserCallFailure(number, leadId, "The call couldn't start. Try again.");
            }
            finally
            {
                if (ReferenceEquals(_browserCallCancellation, attempt))
                {
                    _browserCallCancellation = null;
                    _browserCallTarget = null;
                }
            }
        }

        private bool BrowserCallConnectionsReady(bool mainConfigured, bool secondaryConfigured, bool allowOneLine)
        {
            bool mainReady = IsMainConnectionReady();
            bool secondaryReady = IsSecondConnectionConnected();
            bool waitingForCallerIds = mainReady && _initialCallerIdLoad is { IsCompleted: false } && _allowedCallerIds.Count == 0;
            return (mainReady || secondaryReady) && !waitingForCallerIds &&
                (allowOneLine || ((!mainConfigured || mainReady) && (!secondaryConfigured || secondaryReady)));
        }

        private async Task<bool> WaitForBrowserCallConnectionsAsync(
            bool mainConfigured, bool secondaryConfigured, CancellationToken cancellationToken)
        {
            var elapsed = Stopwatch.StartNew();
            TimeSpan? firstReady = null;
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsMainConnectionReady() || IsSecondConnectionConnected())
                    firstReady ??= elapsed.Elapsed;
                else
                    firstReady = null;

                bool graceElapsed = firstReady is TimeSpan readyAt &&
                    elapsed.Elapsed - readyAt >= TimeSpan.FromSeconds(SecondaryReadyGraceSeconds);
                if (BrowserCallConnectionsReady(mainConfigured, secondaryConfigured, allowOneLine: graceElapsed))
                    return true;

                await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
            } while (elapsed.Elapsed < TimeSpan.FromSeconds(ConnectionReadyWaitSeconds));
            cancellationToken.ThrowIfCancellationRequested();
            return BrowserCallConnectionsReady(mainConfigured, secondaryConfigured, allowOneLine: true);
        }

        private async Task PerformBrowserCallAsync(string number, long? leadId, List<OutgoingCallRoute> routes)
        {
            if (routes.Count == 0)
            {
                ShowBrowserCallFailure(number, leadId, "The phone line disconnected before the call could start.");
                return;
            }

            if (routes.Count == 1)
            {
                await PerformCallWithConnection(number, leadId, routes[0].Connection, routes[0].CallerId);
                if (_browserCallFailure == null)
                    HideBrowserCallStatus();
                return;
            }

            var choice = ShowBrowserCallerIdPicker(number, routes);
            try
            {
                var route = await choice.Task;
                if (route != null && ReferenceEquals(choice, _browserCallerIdChoice))
                    await PerformCallWithConnection(number, leadId, route.Connection, route.CallerId);
            }
            finally
            {
                if (ReferenceEquals(choice, _browserCallerIdChoice))
                    CancelBrowserCallerIdPicker();
            }
        }

        private TaskCompletionSource<OutgoingCallRoute?> ShowBrowserCallerIdPicker(
            string number, List<OutgoingCallRoute> routes)
        {
            CancelBrowserCallerIdPicker();
            ShowView(DialerView);
            BrowserCallStatus.Visibility = Visibility.Collapsed;
            bool open = InlineCallCard.Visibility == Visibility.Visible;
            var choice = new TaskCompletionSource<OutgoingCallRoute?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _browserCallerIdChoice = choice;
            BrowserCallDestination.Text = number;
            BrowserCallerIdError.Visibility = Visibility.Collapsed;
            BrowserCallerIdList.IsEnabled = true;
            BrowserCallerIdCancel.IsEnabled = true;
            SetBrowserCallerIdRoutes(routes, (CallerIdComboBox.SelectedItem as CallerIdItem)?.Number);
            DialerView.IsEnabled = false;
            BrowserCallerIdPicker.Visibility = Visibility.Visible;
            InlineCallCard.Visibility = Visibility.Visible;
            if (!open)
                SetInlineCallLayout(open: true);
            BrowserCallerIdList.UpdateLayout();
            if (BrowserCallerIdList.ItemContainerGenerator.ContainerFromItem(BrowserCallerIdList.SelectedItem)
                is ListBoxItem selected)
                selected.Focus();
            else
                BrowserCallerIdList.Focus();

            if (IsAmoCrmIntegrationEnabled())
                _ = UpdateBrowserCallContactAsync(choice, number);
            return choice;
        }

        private void SetBrowserCallerIdRoutes(List<OutgoingCallRoute> routes, string? preferredCallerId)
        {
            StopBrowserCallerIdWheelScroll();
            BrowserCallerIdList.ItemsSource = routes;
            BrowserCallerIdList.SelectedItem = routes.FirstOrDefault(route =>
                preferredCallerId != null && route.CallerId == preferredCallerId) ?? routes.FirstOrDefault();
            if (BrowserCallerIdList.SelectedItem is OutgoingCallRoute selected)
                BrowserCallerIdList.ScrollIntoView(selected);
        }

        private async Task UpdateBrowserCallContactAsync(TaskCompletionSource<OutgoingCallRoute?> choice, string number)
        {
            try
            {
                var (name, _, _) = await KommoContactDirectory.LookupAsync(number, _amoCrmService, _mikoPbxCdrService);
                if (ReferenceEquals(_browserCallerIdChoice, choice) && !string.IsNullOrWhiteSpace(name))
                    BrowserCallDestination.Text = $"{name} · {number}";
            }
            catch (Exception ex)
            {
                Log($"[Browser call] Could not resolve contact name: {ex.Message}");
            }
        }

        private void CancelBrowserCallerIdPicker()
        {
            if (_browserCallerIdChoice is not { } choice)
                return;

            _browserCallerIdChoice = null;
            StopBrowserCallerIdWheelScroll();
            BrowserCallerIdPicker.Visibility = Visibility.Collapsed;
            BrowserCallerIdList.ItemsSource = null;
            DialerView.IsEnabled = true;
            CloseUnusedBrowserCallCard();
            choice.TrySetResult(null);
        }

        private void ShowBrowserCallStatus(string number, string title, string detail)
        {
            ShowView(DialerView);
            BrowserCallStatusTitle.Text = title;
            BrowserCallStatusNumber.Text = number;
            BrowserCallStatusDetail.Text = detail;
            bool failed = _browserCallFailure != null;
            BrowserCallStatusIcon.Symbol = failed ? FluentIcons.Common.Symbol.Warning : FluentIcons.Common.Symbol.Call;
            BrowserCallStatusIcon.SetResourceReference(FluentIcons.Wpf.SymbolIcon.ForegroundProperty,
                failed ? "ConnectionAttentionBrush" : "AccentTextBrush");
            BrowserCallStatusDismiss.Content = failed ? "Dismiss" : "Cancel";
            BrowserCallStatusAction.Content = _browserCallFailure?.NeedsSettings == true ? "Settings" : "Try again";
            BrowserCallStatusAction.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
            BrowserCallStatus.Visibility = Visibility.Visible;
            DialerView.IsEnabled = false;
            if (InlineCallCard.Visibility != Visibility.Visible)
            {
                InlineCallCard.Visibility = Visibility.Visible;
                SetInlineCallLayout(open: true);
            }
            (BrowserCallStatusAction.IsVisible ? BrowserCallStatusAction : BrowserCallStatusDismiss).Focus();
        }

        private void ShowBrowserCallFailure(string number, long? leadId, string detail, bool needsSettings = false)
        {
            _browserCallFailure = (number, leadId, needsSettings);
            ShowBrowserCallStatus(number, "Call couldn't start", detail);
        }

        private void HideBrowserCallStatus()
        {
            if (BrowserCallStatus.Visibility != Visibility.Visible)
                return;

            BrowserCallStatus.Visibility = Visibility.Collapsed;
            DialerView.IsEnabled = true;
            CloseUnusedBrowserCallCard();
        }

        private void CloseUnusedBrowserCallCard()
        {
            if (_inlineCall != null || _browserCallerIdChoice != null || BrowserCallStatus.Visibility == Visibility.Visible)
                return;
            InlineCallCard.Visibility = Visibility.Collapsed;
            SetInlineCallLayout(open: false);
        }

        private void CancelBrowserCall()
        {
            _browserCallCancellation?.Cancel();
            _browserCallCancellation = null;
            _browserCallTarget = null;
            _browserCallFailure = null;
            CancelBrowserCallerIdPicker();
            HideBrowserCallStatus();
        }

        private void BrowserCallStatusDismiss_Click(object sender, RoutedEventArgs e)
        {
            CancelBrowserCall();
            DialerButton.Focus();
        }

        private void BrowserCallStatusAction_Click(object sender, RoutedEventArgs e)
        {
            if (_browserCallFailure is not { } failed)
                return;
            if (failed.NeedsSettings)
            {
                CancelBrowserCall();
                OpenSettingsWindow();
                return;
            }

            InitiateCallFromBrowser(failed.Number, failed.LeadId);
            var settings = AppDataHelper.LoadSettingsOrNew();
            if (_profileMainLineConfigured && !IsMainConnectionReady())
                _ = RefreshPhoneConnectionAsync(secondary: false);
            if (IsSecondaryConfiguredInSettings(settings) && !IsSecondConnectionConnected())
                _ = RefreshPhoneConnectionAsync(secondary: true);
        }

        private void BrowserCallerIdList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            BrowserCallerIdCall.IsEnabled = BrowserCallerIdList.SelectedItem is OutgoingCallRoute;
        }

        private void BrowserCallerIdList_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (BrowserCallerIdList.Template.FindName("CallerIdScrollHost", BrowserCallerIdList) is not ScrollViewer scroll ||
                scroll.ScrollableHeight <= 0 || SystemParameters.WheelScrollLines == 0 || e.Delta == 0)
                return;

            e.Handled = true;
            int lines = SystemParameters.WheelScrollLines;
            double pixelsPerNotch = lines < 0 ? scroll.ViewportHeight : lines * 12.0;
            double distance = -e.Delta * pixelsPerNotch / Mouse.MouseWheelDeltaForOneLine;
            double offset = scroll.VerticalOffset;
            double start = _browserCallerIdWheelTimer != null && Math.Sign(_browserCallerIdWheelTarget - offset) == Math.Sign(distance)
                ? _browserCallerIdWheelTarget : offset;
            _browserCallerIdWheelTarget = Math.Clamp(start + distance, 0, scroll.ScrollableHeight);

            if (!SystemParameters.ClientAreaAnimation)
            {
                StopBrowserCallerIdWheelScroll();
                scroll.ScrollToVerticalOffset(_browserCallerIdWheelTarget);
                return;
            }

            if (_browserCallerIdWheelTimer != null || _browserCallerIdWheelTarget == offset)
                return;

            _browserCallerIdWheelTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
            _browserCallerIdWheelTimer.Tick += (_, _) =>
            {
                double target = Math.Min(_browserCallerIdWheelTarget, scroll.ScrollableHeight);
                double remaining = target - scroll.VerticalOffset;
                if (Math.Abs(remaining) <= 1)
                {
                    scroll.ScrollToVerticalOffset(target);
                    StopBrowserCallerIdWheelScroll();
                }
                else
                {
                    scroll.ScrollToVerticalOffset(scroll.VerticalOffset + remaining * 0.3);
                }
            };
            _browserCallerIdWheelTimer.Start();
        }

        private void BrowserCallerIdList_StopWheelScroll(object sender, RoutedEventArgs e) => StopBrowserCallerIdWheelScroll();

        private void StopBrowserCallerIdWheelScroll()
        {
            _browserCallerIdWheelTimer?.Stop();
            _browserCallerIdWheelTimer = null;
        }

        private void BrowserCallerIdCancel_Click(object sender, RoutedEventArgs e)
        {
            CancelBrowserCall();
            DialerButton.Focus();
        }

        private void BrowserCallerIdCall_Click(object sender, RoutedEventArgs e) => ConfirmBrowserCallerId();

        private void ConfirmBrowserCallerId()
        {
            if (_browserCallerIdChoice is not { } choice || choice.Task.IsCompleted ||
                BrowserCallerIdList.SelectedItem is not OutgoingCallRoute route)
                return;

            if (!IsOutgoingCallRouteAvailable(route))
            {
                var routes = GetOutgoingCallRoutes();
                SetBrowserCallerIdRoutes(routes, preferredCallerId: null);
                BrowserCallerIdError.Text = routes.Count == 0 ? "No lines are available."
                    : "This option is no longer available. Choose another.";
                BrowserCallerIdError.Visibility = Visibility.Visible;
                return;
            }

            BrowserCallerIdError.Visibility = Visibility.Collapsed;
            BrowserCallerIdList.IsEnabled = false;
            BrowserCallerIdCall.IsEnabled = false;
            BrowserCallerIdCancel.IsEnabled = false;
            choice.TrySetResult(route);
        }

        private void BrowserCallerIdPicker_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                BrowserCallerIdCancel_Click(sender, e);
            }
            else if (e.Key == Key.Enter && BrowserCallerIdList.IsKeyboardFocusWithin)
            {
                e.Handled = true;
                ConfirmBrowserCallerId();
            }
        }
    }
}
#endif
