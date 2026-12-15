using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using FluentIcons.Common;
using Softphone.Provisioning;

namespace Softphone
{
    public partial class ConnectionSetupWindow : Window
    {
        private readonly MainWindow _host;
        private readonly bool _fromSettings;
        private bool _busy;
        private bool _completed;

        internal bool OpenManualSettings { get; private set; }

        internal ConnectionSetupWindow(MainWindow host, string? initialLink, bool fromSettings)
        {
            _host = host;
            _fromSettings = fromSettings;
            InitializeComponent();
            ProvisionTarget.Visibility = fromSettings ? Visibility.Visible : Visibility.Collapsed;
            ProvisionBackButton.Visibility = fromSettings || initialLink != null ? Visibility.Collapsed : Visibility.Visible;
            Owner = host;
            NativeWindowAppearanceManager.Attach(this);
            if (fromSettings || initialLink != null)
                ShowProvisionForm();

            ContentRendered += (_, _) =>
            {
                if (initialLink != null)
                    AcceptProvisionLink(initialLink);
                else if (fromSettings)
                    ProvisionLinkInput.Focus();
                else
                    ManualSetupButton.Focus();
            };
        }

        internal void AcceptProvisionLink(string link)
        {
            if (_busy || _completed) return;

            ShowProvisionForm();
            ProvisionLinkInput.Text = link;
            if (!_fromSettings)
                _ = SubmitProvisionLinkAsync();
        }

        private void ManualSetup_Click(object sender, RoutedEventArgs e)
        {
            OpenManualSettings = true;
            Close();
        }

        private void ProvisionSetup_Click(object sender, RoutedEventArgs e) => ShowProvisionForm();

        private void ShowProvisionForm()
        {
            SetupIcon.Symbol = Symbol.Link;
            SetupTitle.Text = "Use a provisioning link";
            SetupDescription.Text = "Paste the setup link from your Callspire PBX Gateway administrator.";
            SetupOptions.Visibility = Visibility.Collapsed;
            ProvisionForm.Visibility = Visibility.Visible;
            ProvisionLinkInput.Focus();
        }

        private void Back_Click(object sender, RoutedEventArgs e)
        {
            SetupIcon.Symbol = Symbol.PlugConnected;
            SetupTitle.Text = "Set up your connection";
            SetupDescription.Text = "Choose how to connect Callspire to your phone system.";
            ProvisionForm.Visibility = Visibility.Collapsed;
            ProvisionError.Visibility = Visibility.Collapsed;
            SetupOptions.Visibility = Visibility.Visible;
            ProvisionSetupButton.Focus();
        }

        private void Later_Click(object sender, RoutedEventArgs e)
        {
            try { AppDataHelper.UpdateSettings(settings => settings.ConnectionSetupDismissed = true); }
            catch (Exception ex) { MainWindow.Log($"[Connection setup] Could not save dismissal: {ex.GetType().Name}"); }
            Close();
        }

        private void Done_Click(object sender, RoutedEventArgs e) => Close();

        private void SetupWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            if (!_busy) Close();
        }

        private async void ProvisionApply_Click(object sender, RoutedEventArgs e) => await SubmitProvisionLinkAsync();

        private async void ProvisionLinkInput_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            await SubmitProvisionLinkAsync();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (_busy) e.Cancel = true;
        }

        private async Task SubmitProvisionLinkAsync()
        {
            if (_busy || _completed) return;
            if (!ProvisionRedeemService.TryParseLink(ProvisionLinkInput.Text, out var tokenId, out var proxy))
            {
                ShowProvisionError("Paste the full provisioning link from Callspire PBX Gateway.");
                return;
            }

            var slot = _fromSettings && ProvisionTargetPicker.SelectedIndex == 1
                ? CallConnectionSlot.Secondary : CallConnectionSlot.Main;
            SetBusy(true);
            var result = await ProvisionRedeemService.RedeemAsync(tokenId, proxy, slot).ConfigureAwait(false);
            await Dispatcher.InvokeAsync(() => ShowProvisionResult(result));
        }

        private void ShowProvisionResult(ProvisionRedeemService.Result result)
        {
            SetBusy(false);

            if (!result.Success || result.Settings == null)
            {
                ShowProvisionError(result.UserMessage ?? "Callspire couldn’t complete the setup. Try again.");
                return;
            }

            _completed = true;
            ProvisionLinkInput.Clear();
            ProvisionForm.Visibility = Visibility.Collapsed;
            SetupIcon.Symbol = Symbol.CheckmarkCircle;
            SetupIcon.SetResourceReference(FluentIcons.Wpf.SymbolIcon.ForegroundProperty, "CallStatusGreenBrush");
            SetupIconSurface.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "BackgroundLightBrush");
            SetupTitle.Text = _fromSettings
                ? (result.ConnectionSlot == CallConnectionSlot.Secondary ? "Additional line settings saved" : "Primary line settings saved")
                : "Connection settings saved";
            SetupDescription.Text = result.UserMessage ?? "Callspire saved the connection settings.";
            DoneButton.Visibility = Visibility.Visible;
            DoneButton.Focus();
            Dispatcher.BeginInvoke(() => _ = _host.ApplyProvisionedConnectionAsync(result), DispatcherPriority.Background);
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            ProvisionLinkInput.IsReadOnly = busy;
            ProvisionTargetPicker.IsEnabled = !busy;
            ProvisionActions.IsEnabled = !busy;
            SetupCloseButton.IsEnabled = !busy;
            ProvisionProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            ProvisionApplyButton.Content = busy ? "Checking link…" : "Set up connection";
            if (busy) ProvisionError.Visibility = Visibility.Collapsed;
        }

        private void ShowProvisionError(string message)
        {
            ProvisionErrorText.Text = message;
            ProvisionError.Visibility = Visibility.Visible;
            ProvisionLinkInput.Focus();
        }
    }
}
