#if WINDOWS
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Softphone
{
    public partial class CallDetailsPane : UserControl, IDisposable
    {
        private readonly MainWindow _host;
        private readonly bool _crmEnabled;
        private readonly CancellationTokenSource _lifetime = new();
        private readonly DispatcherTimer _historyRefresh;
        private readonly (string Phone, DateTime Started) _key;
        private static readonly HashSet<(string, DateTime)> ActiveUploads = new();
        private const string UploadCallResultButtonDefaultCaption = "Send to amoCRM";
        private const string UploadCallResultButtonGatewayCaption = "Retry upload";

        private CallHistoryItem _callItem;
        private bool _disposed;
        private bool _recordingRequested;
        private bool _recordingLoading;
        private long? _amoCrmContactId;
        private KommoCallContext _crmContext;
        private long? _requestedLead;
        private bool _requestedCrm;
        private int _refreshCount;
        private string? _resolvedOutboundNumber;

        internal event Action? DismissRequested;

        internal CallDetailsPane(MainWindow host, CallHistoryItem call, bool crmEnabled)
        {
            _host = host;
            _key = (call.PhoneNumber, call.CallTime);
            _callItem = call;
            _crmEnabled = crmEnabled;

            InitializeComponent();
            _historyRefresh = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background,
                HistoryRefresh_Tick, Dispatcher);
            _historyRefresh.Stop();
            RefreshCallItemFromHistory();
            RefreshCallStatusDisplay();
            CrmSection.Visibility = crmEnabled ? Visibility.Visible : Visibility.Collapsed;
            RecordingHeading.Text = crmEnabled ? "Recording and amoCRM" : "Recording";
            UpdateAmoCrmUploadStatusDisplay();
            ConfigureRecording();
            if (crmEnabled)
                _ = LoadCrmContextAsync();
            if (!call.IsIncoming && string.IsNullOrWhiteSpace(_callItem.OutboundCallerId))
                _ = LoadOutboundNumberAsync();
            _historyRefresh.Start();
        }

        internal bool Matches(CallHistoryItem call) => _key == (call.PhoneNumber, call.CallTime);

        internal void SetCompact(bool compact)
        {
            BackButton.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
            DetailsFrame.BorderThickness = new Thickness(compact ? 0 : 1, 0, 0, 0);
        }

        internal void FocusHeading() => Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!_disposed)
                DismissButton.Focus();
        }));

        private void Dismiss_Click(object sender, RoutedEventArgs e) => DismissRequested?.Invoke();

        private void CallBack_Click(object sender, RoutedEventArgs e) => _host.ShowHistoryCallMenu(CallBackButton, _callItem.PhoneNumber);

        private void CopyPhoneNumberButton_Click(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(_callItem.PhoneNumber); }
            catch (Exception ex) { MainWindow.Log($"[CallDetails] Copy number failed: {ex.Message}"); }
        }

        private void RefreshCallItemFromHistory()
        {
            try
            {
                _callItem = new CallHistoryService().GetExactCall(_key.Phone, _key.Started) ?? _callItem;
            }
            catch (Exception ex) { MainWindow.Log($"[CallDetails] History refresh failed: {ex.Message}"); }
        }

        private void HistoryRefresh_Tick(object? sender, EventArgs e)
        {
            if (!_uploading)
                RefreshCallItemFromHistory();
            RefreshCallStatusDisplay();
            UpdateAmoCrmUploadStatusDisplay();
            if (DiagnosticsSection.IsExpanded)
                RefreshDiagnostics();
            if (!_recordingRequested)
                ConfigureRecording();
            if (_crmEnabled && _callItem.AmoCrmLeadId != _requestedLead)
                _ = LoadCrmContextAsync();
            if (++_refreshCount >= 25 && !ActiveUploads.Contains(_key))
                StopAmoCrmRefreshTimer();
        }

        private void StopAmoCrmRefreshTimer() => _historyRefresh.Stop();

        private static string ClockTime(DateTime? time) => time?.ToString("HH:mm:ss") ?? "—";

        private static string FormatDuration(TimeSpan time) => time.TotalHours >= 1
            ? $"{(int)time.TotalHours}:{time.Minutes:D2}:{time.Seconds:D2}"
            : $"{time.Minutes}:{time.Seconds:D2}";

        private void RefreshCallStatusDisplay()
        {
            ContactHeading.Text = _crmContext.ContactName ?? _callItem.PhoneNumber;
            PhoneNumberTextBlock.Text = _callItem.PhoneNumber;
            PhoneNumberLine.Visibility = _crmContext.ContactName != null ? Visibility.Visible : Visibility.Collapsed;
            CopyNumberInline.Visibility = _crmContext.ContactName == null ? Visibility.Visible : Visibility.Collapsed;
            DirectionTextBlock.Text = _callItem.IsIncoming ? "Incoming" : "Outgoing";
            CallTimeTextBlock.Text = _callItem.CallTime.ToString("MMM d, yyyy HH:mm", CultureInfo.InvariantCulture);
            var outboundNumber = _callItem.OutboundCallerId ?? _resolvedOutboundNumber;
            OutboundCallerIdTextBlock.Text = !_callItem.IsIncoming && !string.IsNullOrWhiteSpace(outboundNumber)
                ? $"From {outboundNumber}" : "";
            StatusTextBlock.Text = CallStatusPresentation.FormatSummary(_callItem);
            StatusTextBlock.Foreground = StatusMarker.Fill = CallStatusPresentation.GetForegroundBrush(_callItem);

            bool finished = _callItem.Status is not (CallStatus.Calling or CallStatus.Connected);
            bool answered = _callItem.WasAnswered || _callItem.AnswerTime.HasValue;
            var duration = _callItem.Duration;
            DurationTextBlock.Text = duration.HasValue && answered ? $"Talk time  {FormatDuration(duration.Value)}" : "";
            DateTime? ended = null;
            if (finished && _callItem.AnswerTime is DateTime answer && duration.HasValue && duration.Value >= TimeSpan.Zero)
                ended = answer + duration.Value;
            else if (finished && !answered)
                ended = _callItem.RingbackEndTime;

            StartedAt.Text = ClockTime(_callItem.CallTime);
            RingingAt.Text = ClockTime(_callItem.RingbackStartTime);
            AnsweredAt.Text = ClockTime(_callItem.AnswerTime);
            EndedAt.Text = ClockTime(ended);
            EndedAt.ToolTip = ended.HasValue && answered ? "Calculated from answer time and talk time" : null;
            RingingMarker.Opacity = _callItem.RingbackStartTime.HasValue ? 1 : 0.35;
            AnsweredMarker.Opacity = answered ? 1 : 0.35;
            EndedMarker.Opacity = finished ? 1 : 0.35;
            bool completedTalk = answered && finished;
            AnsweredMarker.SetResourceReference(StyleProperty, answered ? "TimelineConnectedMarker" : "TimelineMarker");
            EndedMarker.SetResourceReference(StyleProperty, completedTalk ? "TimelineConnectedMarker" : "TimelineMarker");
            TalkTimeSegment.SetResourceReference(StyleProperty, completedTalk ? "TimelineTalkSegment" : "TimelineSegment");
        }

        private async Task LoadOutboundNumberAsync()
        {
            if (_host.GetMikoPbxCdrService() is not MikoPbxCdrService gateway)
                return;
            _resolvedOutboundNumber = await gateway.GetCallCallerIdAsync(_key.Phone, _key.Started,
                _host.GetPbxCdrExtensionForCall(_callItem));
            if (!_disposed && !string.IsNullOrWhiteSpace(_resolvedOutboundNumber))
                RefreshCallStatusDisplay();
        }

        private async Task LoadCrmContextAsync()
        {
            var lead = _callItem.AmoCrmLeadId;
            if (_requestedCrm && lead == _requestedLead)
                return;
            _requestedCrm = true;
            _requestedLead = lead;
            try
            {
                var context = await KommoContactDirectory.LookupCallContextAsync(
                    _key.Phone, _host.GetAmoCrmService(), _host.GetMikoPbxCdrService(), lead, resolveAutomaticLead: false);
                if (_disposed || lead != _callItem.AmoCrmLeadId)
                    return;
                _crmContext = context;
                _amoCrmContactId = context.ContactId ?? _amoCrmContactId;
                RefreshCallStatusDisplay();
                UpdateAmoCrmUploadStatusDisplay();
            }
            catch (Exception ex) { MainWindow.Log($"[CallDetails] amoCRM lookup failed: {ex.Message}"); }
        }

        private bool _uploading;

        private static bool IsGatewayKommoRecordingUploadSource() =>
            string.Equals(AppDataHelper.LoadSettingsOrNew().AmoCrmRecordingUploadSource?.Trim(),
                "gateway", StringComparison.OrdinalIgnoreCase);

        private void UpdateAmoCrmUploadStatusDisplay()
        {
            if (!_crmEnabled)
                return;

            var lead = _callItem.AmoCrmLeadId;
            bool uploaded = _callItem.AmoCrmUploadStatus == AmoCrmUploadStatus.Uploaded;
            bool failed = _callItem.AmoCrmUploadStatus is AmoCrmUploadStatus.Failed or AmoCrmUploadStatus.Cancelled;
            var reason = _callItem.AmoCrmUploadReason;
            bool noteOnly = uploaded && _callItem.AmoCrmUploadedRecordingSource == AmoCrmUploadedRecordingSource.None;
            var (text, brush) = _callItem.AmoCrmUploadStatus switch
            {
                AmoCrmUploadStatus.Uploaded => (noteOnly ? "Call added to amoCRM" : "Recording uploaded", "CallStatusGreenBrush"),
                AmoCrmUploadStatus.Failed => ("Upload failed", "CallStatusRedBrush"),
                AmoCrmUploadStatus.Cancelled => ("Upload cancelled", "CallStatusRedBrush"),
                _ => ("Not uploaded", "TextSecondaryBrush")
            };
            AmoCrmUploadStatusTextBlock.Text = text;
            AmoCrmUploadStatusTextBlock.SetResourceReference(TextBlock.ForegroundProperty, brush);
            CrmUploadExplanation.Text = reason ?? "";
            CrmUploadExplanation.Visibility = string.IsNullOrWhiteSpace(reason) ? Visibility.Collapsed : Visibility.Visible;

            AmoCrmLeadTextBlock.Text = lead is long id
                ? (_crmContext.LeadId == lead ? _crmContext.LeadName : null) ?? $"Deal #{id}"
                : uploaded ? "Contact" : "No deal linked";
            OpenAmoCrmLeadButton.Visibility = lead.HasValue ? Visibility.Visible : Visibility.Collapsed;
            OpenAmoCrmContactButton.Visibility = !lead.HasValue && _amoCrmContactId.HasValue ? Visibility.Visible : Visibility.Collapsed;

            bool gateway = IsGatewayKommoRecordingUploadSource();
            bool busy = ActiveUploads.Contains(_key);
            bool canSend = AppDataHelper.LoadSettingsOrNew().EnableAmoCrmRecordingUpload || failed || CanAddMissedCallNoteWhenNoRecording();
            UploadCallResultButton.Visibility = busy || (!uploaded && canSend &&
                _callItem.Status is not (CallStatus.Calling or CallStatus.Connected))
                ? Visibility.Visible : Visibility.Collapsed;
            UploadCallResultButton.IsEnabled = !busy;
            if (!_uploading)
                UploadCallResultButton.Content = busy ? "Uploading…" : failed || gateway
                    ? UploadCallResultButtonGatewayCaption : UploadCallResultButtonDefaultCaption;
        }

        private async void UploadCallResultButton_Click(object sender, RoutedEventArgs e)
        {
            if (_disposed || !ActiveUploads.Add(_key))
                return;
            _uploading = true;
            UploadCallResultButton.IsEnabled = false;
            UploadCallResultButton.Content = "Uploading…";
            try
            {
                RefreshCallItemFromHistory();
                if (_callItem.AmoCrmUploadStatus == AmoCrmUploadStatus.Uploaded)
                    return;
                if (IsGatewayKommoRecordingUploadSource())
                {
                    if (_host.GetMikoPbxCdrService() is MikoPbxCdrService gateway)
                        await ManualUploadViaGatewayKommoAsync(gateway, _callItem.AmoCrmLeadId, _host);
                    else
                        CustomMessageBox.Show("Connect PBX Gateway in Settings and try again.",
                            "PBX Gateway not available", MessageBoxButton.OK, MessageBoxImage.Warning, _host);
                }
                else
                    await UploadLocalCallResultAsync();
            }
            catch (Exception ex)
            {
                MainWindow.Log($"[CallDetails] amoCRM upload failed: {ex.Message}");
                if (!_disposed)
                    CustomMessageBox.Show("Could not send this call to amoCRM.", "Upload failed",
                        MessageBoxButton.OK, MessageBoxImage.Error, _host);
            }
            finally
            {
                ActiveUploads.Remove(_key);
                _uploading = false;
                if (!_disposed)
                {
                    RefreshCallItemFromHistory();
                    UpdateAmoCrmUploadStatusDisplay();
                    _ = LoadCrmContextAsync();
                }
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            StopAmoCrmRefreshTimer();
            _lifetime.Cancel();
            DisposeRecording();
            _lifetime.Dispose();
        }
    }
}
#endif
