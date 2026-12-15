#if WINDOWS
using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Softphone
{
    public partial class MainWindow
    {
        private CallWindow? _inlineCall;

        private void ShowInlineCall(CallWindow call)
        {
            if (ReferenceEquals(_inlineCall, call) || call.IsClosing())
                return;

            ShowView(DialerView);
            _inlineCall = call;
            CancelBrowserCallerIdPicker();
            HideBrowserCallStatus();
            call.Closed += InlineCall_Closed;
            InlineCallHost.Content = call.AttachInline(this);
            InlineCallCard.Visibility = Visibility.Visible;
            SetInlineCallLayout(open: true);

            if (WindowForegroundHelper.IsElevatedForegroundActive)
                WindowForegroundHelper.RequestUserAttention(this);
            call.FocusCall();
        }

        private void InlineCall_Closed(object? sender, EventArgs e)
        {
            if (sender is not CallWindow call || !ReferenceEquals(_inlineCall, call))
                return;

            call.Closed -= InlineCall_Closed;
            _inlineCall = null;
            InlineCallHost.Content = null;
            InlineCallCard.Visibility = Visibility.Collapsed;
            SetInlineCallLayout(open: false);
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
            string phone, long? browserLeadId, bool resolveAutomaticLead, bool gatewayUpload)
        {
            return KommoContactDirectory.LookupCallContextAsync(
                phone, gatewayUpload ? null : _amoCrmService, _mikoPbxCdrService, browserLeadId, resolveAutomaticLead);
        }
    }
}
#endif
