#if WINDOWS
using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Softphone
{
    public partial class MainWindow
    {
        private CallWindow? _inlineCall;
        private TaskCompletionSource? _callFinished;
        private bool _toneMode;

        private void ShowInlineCall(CallWindow call)
        {
            if (ReferenceEquals(_inlineCall, call) || call.IsClosing())
                return;

            ShowView(DialerView);
            if (call.OpenedAsOutgoingCall)
            {
                CancelBrowserCallerIdPicker();
                HideBrowserCallStatus();
            }
            else
            {
                // A pending browser dial must not replace the incoming call when the line becomes ready.
                CancelBrowserCall();
            }
            OpenCallDock(call);
            if (!call.OpenedAsOutgoingCall || WindowForegroundHelper.IsElevatedForegroundActive)
                WindowForegroundHelper.RequestUserAttention(this);
            call.FocusCall();
        }

        private void OpenCallDock(CallWindow call)
        {
            _inlineCall = call;
            call.Closed += InlineCall_Closed;
            // Modal pickers disable the main window, including the call controls.
            foreach (var dialog in Application.Current.Windows.OfType<Window>().Where(w => w.IsVisible).ToArray())
            {
                if (dialog is ConnectionSelectionWindow) dialog.Close();
                if (dialog is LeadSelectionWindow lead) lead.SuspendForCall();
            }
            InlineCallHost.Content = call.AttachInline(this);
            InlineCallHost.Visibility = Visibility.Visible;
            SetToneMode(call.IsInlineConnected);
            if (SystemParameters.ClientAreaAnimation && DialerWorkspace.IsVisible)
            {
                DialerWorkspace.UpdateLayout();
                var duration = TimeSpan.FromMilliseconds(250);
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                CallDockSlide.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(InlineCallHost.ActualHeight + InlineCallHost.Margin.Bottom, 0, duration)
                    { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
                InlineCallHost.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(0, 1, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
            }
        }

        private void InlineCall_Closed(object? sender, EventArgs e)
        {
            if (sender is not CallWindow call || !ReferenceEquals(_inlineCall, call))
                return;

            call.Closed -= InlineCall_Closed;
            _inlineCall = null;
            InlineCallHost.Visibility = Visibility.Collapsed;
            InlineCallHost.Content = null;
            SetToneMode(false);
            _callFinished?.TrySetResult();
            _callFinished = null;
        }

        internal async Task WaitForCallEndAsync()
        {
            while (_inlineCall != null)
            {
                _callFinished ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                await _callFinished.Task;
            }
        }

        internal void DisableInlineTones(CallWindow call)
        {
            if (ReferenceEquals(call, _inlineCall))
                SetToneMode(false);
        }

        internal void EnableInlineTones(CallWindow call)
        {
            if (ReferenceEquals(call, _inlineCall))
                SetToneMode(true);
        }

        internal void ToggleInlineTones(CallWindow call)
        {
            if (ReferenceEquals(call, _inlineCall) && call.IsInlineConnected)
                SetToneMode(!_toneMode);
        }

        private void SetToneMode(bool enabled)
        {
            bool moveFocus = enabled && NumberEntry.IsKeyboardFocusWithin;
            _toneMode = enabled;
            NumberEntry.Visibility = CallerIdHost.Visibility = DialerCallButtons.Visibility =
                enabled ? Visibility.Collapsed : Visibility.Visible;
            ToneHeader.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            DialerCallButtons.IsEnabled = CallerIdHost.IsEnabled = _inlineCall == null;
            if (_inlineCall == null)
                DialerKeys.IsEnabled = true;
            else
                RefreshInlineControls(_inlineCall);
            if (moveFocus)
                _inlineCall?.CallContent.Focus();
        }

        internal void RefreshInlineControls(CallWindow call)
        {
            if (!ReferenceEquals(call, _inlineCall))
                return;

            DialerKeys.IsEnabled = !_toneMode || call.CanSendInlineTones;
            ToneHint.Text = DialerKeys.IsEnabled ? "Send tones to the active call" : "Call on hold";
            call.UpdateInlineControls(_toneMode);
        }

        private void DialerWorkspace_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_toneMode && _inlineCall != null)
                _inlineCall.HandleToneKey(e);
        }

        private void SetInlineCallLayout(bool open)
        {
            var oldCenter = DialerView.TranslatePoint(new Point(DialerView.ActualWidth / 2, 0), DialerWorkspace).X;
            DialerSlide.BeginAnimation(TranslateTransform.XProperty, null);
            InlineCallColumn.Width = open ? new GridLength(1.25, GridUnitType.Star) : new GridLength(0);

            if (!SystemParameters.ClientAreaAnimation || !DialerWorkspace.IsVisible)
                return;

            DialerWorkspace.UpdateLayout();
            var newCenter = DialerView.TranslatePoint(new Point(DialerView.ActualWidth / 2, 0), DialerWorkspace).X;
            var duration = TimeSpan.FromMilliseconds(240);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            DialerSlide.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(oldCenter - newCenter, 0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });

            if (open)
            {
                InlineCallSlide.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(14, 0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
                InlineCallCard.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(0, 1, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
            }
        }

        internal void FocusInlineCall()
        {
            ShowView(DialerView);
            if (!IsVisible)
                Show();
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
            Activate();
        }

        internal Task<KommoCallContext> LookupInlineCallCrmAsync(
            string phone, long? browserLeadId, bool resolveAutomaticLead, bool gatewayUpload,
            Action<string> contactFound)
        {
            return KommoContactDirectory.LookupCallContextAsync(
                phone, gatewayUpload ? null : _amoCrmService, _mikoPbxCdrService, browserLeadId, resolveAutomaticLead,
                contactFound: contactFound);
        }
    }
}
#endif
