#if WINDOWS
using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace Softphone
{
    public partial class CallWindow
    {
        private MainWindow? _inlineHost;
        private bool _hasClosed;

        private bool IsCallUiReady => !_hasClosed && (_inlineHost != null || IsLoaded);
        internal bool IsCallPresented => !_hasClosed && (_inlineHost != null || (IsLoaded && IsVisible));
        private Window DialogOwner => (Window?)_inlineHost ?? this;

        internal FrameworkElement AttachInline(MainWindow host)
        {
            // Share the call controls and keep the existing call and recording lifecycle.
            _inlineHost = host;
            ((Panel)CallContent.Parent).Children.Remove(CallContent);
            CallContent.Margin = new Thickness(0);
            CallContent.Focusable = true;
            CallContent.IsVisibleChanged += (_, e) =>
            {
                if (e.NewValue is false)
                    CallAudioPopup.IsOpen = false;
            };
            CallAudioPopup.PlacementTarget = SpeakerButton;
            CallAudioPopup.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
            CallAudioPopup.VerticalOffset = -8;

            InlineBar.Visibility = Visibility.Visible;
            MoveToDock(CallSummary, DockLayout, 1);
            MoveToDock(ControlButtonsPanel, DockLayout, 3);
            MoveToDock(HangupButton, DockLayout, 4);
            MoveToDock(CallTimerTextBlock, CallStatusRow, 2);
            MoveToDock(LinkQualityPanel, CallStatusRow, 3);

            CallerNameTextBlock.FontSize = 21;
            CallerNameTextBlock.FontWeight = FontWeights.SemiBold;
            CallerNameTextBlock.Margin = new Thickness(0, 0, 0, 4);
            CallerNameTextBlock.HorizontalAlignment = HorizontalAlignment.Stretch;
            CallerNameTextBlock.TextAlignment = TextAlignment.Left;
            CallerNameTextBlock.TextWrapping = TextWrapping.NoWrap;
            CallerNameTextBlock.TextTrimming = TextTrimming.CharacterEllipsis;
            CallerNameTextBlock.ToolTip = _phoneNumber;
            CallStatusPanel.Margin = new Thickness(0);
            CallStatusPanel.HorizontalAlignment = HorizontalAlignment.Left;
            CallStatusTextBlock.HorizontalAlignment = HorizontalAlignment.Left;
            CallStatusTextBlock.TextAlignment = TextAlignment.Left;
            CallStatusTextBlock.FontSize = 14;
            CallStatusTextBlock.MaxHeight = 42;
            CallStatusTextBlock.TextTrimming = TextTrimming.CharacterEllipsis;
            CallStatusTextBlock.SetBinding(ToolTipProperty, new Binding(nameof(TextBlock.Text)) { Source = CallStatusTextBlock });
            if (!IsInlineConnected && !_isFailureNotice)
                CallStatusTextBlock.SetResourceReference(TextBlock.ForegroundProperty, "DockCallingBrush");
            InlineCallStatusDot.SetBinding(Border.BackgroundProperty,
                new Binding(nameof(TextBlock.Foreground)) { Source = CallStatusTextBlock });
            InlineCallStatusDot.Visibility = Visibility.Visible;
            CallTimerTextBlock.Margin = new Thickness(10, 0, 0, 0);
            CallTimerTextBlock.FontSize = 14;
            CallTimerTextBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            LinkQualityPanel.Margin = new Thickness(12, 0, 0, 0);
            LinkQualityText.Visibility = LinkQualityDetail.Visibility = Visibility.Collapsed;

            var style = (Style)InlineBar.FindResource("DockButton");
            SpeakerButton.ToolTip = "Audio devices";
            foreach (var button in ControlButtonsPanel.Children.OfType<Button>())
            {
                button.Style = style;
                button.ClearValue(MarginProperty);
                button.SetBinding(AutomationProperties.NameProperty,
                    new Binding(nameof(ToolTip)) { Source = button });
            }
            HangupButton.Style = style;
            HangupButton.SetResourceReference(Control.BackgroundProperty, "AccentRedBrush");
            HangupButton.Width = 132;
            HangupButton.Margin = new Thickness(18, 0, 0, 0);
            HangupButton.ToolTip = "End call";
            AutomationProperties.SetName(HangupButton, "End call");
            HangupIcon.Width = HangupIcon.Height = 23;
            HangupLabel.Visibility = Visibility.Visible;

            _ = LoadInlineCallCrmAsync(host);
            return CallContent;
        }

        private static void MoveToDock(FrameworkElement element, Grid parent, int column)
        {
            ((Panel)element.Parent).Children.Remove(element);
            Grid.SetRow(element, 0);
            Grid.SetColumn(element, column);
            element.VerticalAlignment = VerticalAlignment.Center;
            element.Margin = new Thickness(0);
            parent.Children.Add(element);
        }

        private void DockLayout_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            bool compact = e.NewSize.Width < 860;
            DockBadge.Visibility = CrmIcon.Visibility = HangupLabel.Visibility =
                compact ? Visibility.Collapsed : Visibility.Visible;
            CallCrmPanel.Padding = compact ? new Thickness(10, 0, 6, 0) : new Thickness(22, 0, 14, 0);
            CallerNameTextBlock.FontSize = compact ? 18 : 21;
            HangupButton.Width = compact ? 54 : 132;
            HangupButton.Margin = new Thickness(compact ? 8 : 18, 0, 0, 0);
            foreach (var button in ControlButtonsPanel.Children.OfType<Button>())
                button.Margin = new Thickness(compact ? 3 : 6, 0, compact ? 3 : 6, 0);
        }

        internal bool IsInlineConnected => _callTimer != null && !IsClosing();
        internal bool CanSendInlineTones => IsInlineConnected && !_isOnHold;

        internal void UpdateInlineControls(bool toneMode)
        {
            HoldButton.IsEnabled = KeypadToggleButton.IsEnabled = IsInlineConnected;
            KeypadToggleButton.ToolTip = toneMode ? "Switch to number entry" : "Send tones";
            MuteButton.ToolTip = _isMuted ? "Unmute" : "Mute";
            HoldButton.ToolTip = _isOnHold ? "Resume" : "Hold";
            SetDockHighlight(MuteButton, _isMuted, "DockCallingBrush");
            SetDockHighlight(HoldButton, _isOnHold, "DockHoldBrush");
            SetDockHighlight(KeypadToggleButton, toneMode, "DockCallingBrush");
        }

        private static void SetDockHighlight(Button button, bool active, string color)
        {
            button.SetResourceReference(Control.BackgroundProperty, active ? color : "HoverBackgroundBrush");
            button.SetResourceReference(Control.ForegroundProperty, active ? "BackgroundDarkBrush" : "TextPrimaryBrush");
        }

        internal void FocusCall(bool requestAttention = false)
        {
            if (_inlineHost is MainWindow host)
            {
                host.FocusInlineCall();
                if (requestAttention && !host.Topmost)
                    WindowForegroundHelper.RequestUserAttention(host);
                CallContent.Focus();
            }
            else if (requestAttention)
            {
                WindowForegroundHelper.ShowAboveAll(this, Owner);
            }
            else
            {
                Activate();
                BringIntoView();
            }
        }

        private bool ShowCallAudioDialog(Window dialog)
        {
            dialog.Owner = DialogOwner;
            void CloseDialog(object? sender, EventArgs e)
            {
                if (dialog.IsVisible)
                    dialog.Close();
            }

            Closed += CloseDialog;
            try
            {
                return dialog.ShowDialog() == true && !IsClosing();
            }
            finally
            {
                Closed -= CloseDialog;
            }
        }

        private async Task LoadInlineCallCrmAsync(MainWindow host)
        {
            try
            {
                var settings = AppDataHelper.LoadSettingsOrNew();
                if (!settings.EnableAmoCrmIntegration)
                    return;

                var browserLeadId = GetAmoCrmBrowserLeadId();
                bool manualSelection = settings.EnableAmoCrmLeadSelection && !browserLeadId.HasValue;
                bool gatewayUpload = string.Equals(settings.AmoCrmRecordingUploadSource?.Trim(),
                    "gateway", StringComparison.OrdinalIgnoreCase);
                string pendingDeal = manualSelection ? "Choose a deal after the call" : "Deal determined after the call";
                CallCrmPanel.Visibility = Visibility.Visible;
                CallCrmDeal.Text = browserLeadId.HasValue ? $"Deal #{browserLeadId.Value}" : pendingDeal;

                var context = await host.LookupInlineCallCrmAsync(_phoneNumber, browserLeadId, !manualSelection, gatewayUpload);
                if (_hasClosed || _isClosing)
                    return;

                if (!string.IsNullOrWhiteSpace(context.ContactName))
                {
                    CallCrmContact.Text = context.ContactName;
                    CallCrmContact.Visibility = Visibility.Visible;
                }

                if (context.LeadId is long leadId)
                {
                    if (!browserLeadId.HasValue)
                        _foundAmoCrmLeadId = leadId;
                    CallCrmDeal.Text = string.IsNullOrWhiteSpace(context.LeadName)
                        ? $"Deal #{leadId}"
                        : context.LeadName;
                }
            }
            catch (Exception ex)
            {
                MainWindow.Log($"[CallWindow] Error loading amoCRM call context: {ex.Message}");
            }
        }
    }
}
#endif
