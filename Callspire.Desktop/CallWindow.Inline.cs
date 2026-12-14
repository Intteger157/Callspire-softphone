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
            CallContent.MinHeight = 130;
            CallContent.Focusable = true;
            CallContent.KeyDown += CallWindow_KeyDown;
            CallContent.IsVisibleChanged += (_, e) =>
            {
                if (e.NewValue is false)
                    CallAudioPopup.IsOpen = false;
            };
            SpeakerButton.ToolTip = "Audio devices";
            CallContent.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(2, GridUnitType.Star),
                MinWidth = 150,
                MaxWidth = 210
            });
            CallContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });

            Grid.SetColumn(CallSummary, 1);
            Grid.SetRowSpan(CallSummary, 5);
            CallSummary.Margin = new Thickness(18, 0, 0, 0);
            CallerNameTextBlock.FontSize = 21;
            CallerNameTextBlock.FontWeight = FontWeights.SemiBold;
            CallerNameTextBlock.Margin = new Thickness(0, 0, 0, 4);
            CallerNameTextBlock.HorizontalAlignment = HorizontalAlignment.Left;
            CallerNameTextBlock.TextAlignment = TextAlignment.Left;
            CallStatusPanel.Margin = new Thickness(0, 0, 0, 12);
            CallStatusPanel.HorizontalAlignment = HorizontalAlignment.Left;
            CallStatusTextBlock.HorizontalAlignment = HorizontalAlignment.Left;
            CallStatusTextBlock.TextAlignment = TextAlignment.Left;
            InlineCallStatusDot.SetBinding(Border.BackgroundProperty,
                new Binding(nameof(TextBlock.Foreground)) { Source = CallStatusTextBlock });
            InlineCallStatusDot.Visibility = Visibility.Visible;
            LinkQualityHeading.HorizontalAlignment = HorizontalAlignment.Left;
            LinkQualityDetail.HorizontalAlignment = HorizontalAlignment.Left;
            LinkQualityDetail.TextAlignment = TextAlignment.Left;
            foreach (var element in CallStatusPanel.Children.OfType<FrameworkElement>())
                element.HorizontalAlignment = HorizontalAlignment.Left;

            const double buttonSize = 46;
            Grid.SetRow(KeypadGrid, 0);
            KeypadGrid.HorizontalAlignment = HorizontalAlignment.Stretch;
            KeypadGrid.Margin = new Thickness(0, 0, 0, 12);
            KeypadGrid.Opacity = 1;
            KeypadTranslate.Y = 0;
            KeypadGrid.Visibility = Visibility.Visible;
            foreach (var column in KeypadGrid.ColumnDefinitions)
                column.Width = new GridLength(1, GridUnitType.Star);
            foreach (var button in KeypadGrid.Children.OfType<Button>())
            {
                button.Width = buttonSize;
                button.Height = buttonSize;
                button.Margin = new Thickness(2);
            }

            Grid.SetRow(ControlButtonsPanel, 1);
            ControlButtonsPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
            ControlButtonsPanel.Margin = new Thickness(0, 0, 0, 12);
            KeypadToggleButton.Visibility = Visibility.Collapsed;
            foreach (var button in ControlButtonsPanel.Children.OfType<Button>())
            {
                button.Width = buttonSize;
                button.Height = buttonSize;
                button.Margin = new Thickness(2, 0, 2, 0);
                if (button.ToolTip is string label)
                    AutomationProperties.SetName(button, label);
            }

            Grid.SetRow(HangupButton, 2);
            HangupButton.Width = 56;
            HangupButton.Height = 56;
            HangupButton.Margin = new Thickness(0);
            HangupButton.ToolTip = "End call";
            AutomationProperties.SetName(HangupButton, "End call");

            _ = LoadInlineCallCrmAsync(host);
            return CallContent;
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
