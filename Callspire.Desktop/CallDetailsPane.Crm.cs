#if WINDOWS
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Newtonsoft.Json;

namespace Softphone
{
    public partial class CallDetailsPane
    {

        private static bool IsUsableRecordingFile(string? path) =>
            CallWindowHelpers.IsRecordingUsableForUpload(path);

        /// <summary>
        /// Local upload mode: wait for client WAV, then download from Miko via PBX Gateway if needed.
        /// </summary>
        private async Task<string?> ResolveRecordingPathForManualUploadAsync(MainWindow? mainWindow)
        {
            string? recordingFile = CallWindowHelpers.ResolveLocalClientRecordingPath(_callItem);
            if (string.IsNullOrEmpty(recordingFile)
                && CallWindowHelpers.IsLocalClientRecordingPath(_callItem.RecordingFilePath))
                recordingFile = _callItem.RecordingFilePath;

            if (!string.IsNullOrEmpty(recordingFile) && !IsUsableRecordingFile(recordingFile))
            {
                for (int i = 0; i < 90; i++)
                {
                    await Task.Delay(1000).ConfigureAwait(true);
                    recordingFile = CallWindowHelpers.ResolveLocalClientRecordingPath(_callItem) ?? recordingFile;
                    if (IsUsableRecordingFile(recordingFile))
                        break;
                }
            }

            if (IsUsableRecordingFile(recordingFile))
                return recordingFile;

            if (mainWindow?.GetMikoPbxCdrService() == null)
                return recordingFile;

            MainWindow.Log("[CallDetails] Manual upload: no local WAV — downloading recording from Miko via PBX Gateway");
            try
            {
                var (pbxPath, _) = await mainWindow.DownloadPbxRecordingForCallAsync(_callItem).ConfigureAwait(true);
                if (IsUsableRecordingFile(pbxPath))
                {
                    MainWindow.Log($"[CallDetails] Manual upload: Miko recording ready: {pbxPath}");
                    return pbxPath;
                }
            }
            catch (Exception ex)
            {
                MainWindow.Log($"[CallDetails] Manual upload: Miko download failed: {ex.Message}");
            }

            return recordingFile;
        }

        /// <summary>
        /// Нет аудиофайла: можно добавить заметку недозвона, если абонент не ответил и звонок уже завершён.
        /// AnswerTime — надёжнее WasAnswered (флаг мог ошибочно выставиться на SIP 200 OK к CANCEL).
        /// Также допускаем недозвон, если AnswerTime выглядит ложным (нет записи, большой разрыв после гудков).
        /// </summary>
        private bool CanAddMissedCallNoteWhenNoRecording()
        {
            bool callFinished = _callItem.Status != CallStatus.Calling
                && _callItem.Status != CallStatus.Connected;
            if (!callFinished)
                return false;

            if (!_callItem.AnswerTime.HasValue)
                return true;

            if (_callItem.InboundRtpPackets == 0)
                return true;

            // Отменённый/неуспешный исходящий — не было разговора
            if (_callItem.Status == CallStatus.Cancelled || _callItem.Status == CallStatus.Failed)
                return true;

            if (LooksLikeFalseAnswerTime())
                return true;

            return false;
        }

        /// <summary>
        /// AnswerTime есть, но записи нет и тайминги не сходятся — типичный ложный «ответ» (SIP 200 OK не к INVITE,
        /// или данные второго звонка попали в строку первого).
        /// </summary>
        private bool LooksLikeFalseAnswerTime()
        {
            if (_callItem.InboundRtpPackets == 0)
                return true;

            if (!_callItem.AnswerTime.HasValue)
                return false;

            DateTime? ringEnd = _callItem.RingbackEndTime ?? _callItem.RingbackStartTime;
            if (ringEnd.HasValue)
            {
                double gapAfterRingSec = (_callItem.AnswerTime.Value - ringEnd.Value).TotalSeconds;
                if (gapAfterRingSec > 15)
                    return true;
            }
            else
            {
                double gapFromDialSec = (_callItem.AnswerTime.Value - _callItem.CallTime).TotalSeconds;
                if (gapFromDialSec > 45)
                    return true;
            }

            return false;
        }

        private async Task UploadLocalCallResultAsync()
        {
            Window msgOwner = _host;
            var amoCrmService = _host.GetAmoCrmService();
            if (amoCrmService?.IsInitialized != true)
            {
                CustomMessageBox.Show("Connect amoCRM in Settings and try again.",
                    "amoCRM not available", MessageBoxButton.OK, MessageBoxImage.Warning, msgOwner);
                return;
            }

            UploadCallResultButton.Content = "Preparing recording…";
            string? recordingFile = await ResolveRecordingPathForManualUploadAsync(_host);
            if (_disposed)
                return;
            bool hasRecording = IsUsableRecordingFile(recordingFile);
            if (!hasRecording && !CanAddMissedCallNoteWhenNoRecording())
            {
                CustomMessageBox.Show("The recording is unavailable. Try again when it is ready.",
                    "Recording unavailable", MessageBoxButton.OK, MessageBoxImage.Warning, msgOwner);
                return;
            }
            UploadCallResultButton.Content = hasRecording ? "Uploading..." : "Adding to AmoCRM...";

            bool attachToContact = false;
            long? selectedLeadId = null;
            long? selectedContactId = null;

            if (_callItem.AmoCrmLeadId.HasValue)
            {
                selectedLeadId = _callItem.AmoCrmLeadId.Value;
                MainWindow.Log($"[CallDetails] Manual Amo: using lead #{selectedLeadId.Value} from call history (browser/previous upload)");
            }
            else
            {
                // Сначала только открытые сделки; если API по контактам даст пустой ответ,
                // отдельным шагом ниже включим закрытые — иначе «Upload call» бессилен при одной закрытой сделке.
                var leads = await amoCrmService.GetLeadsByPhoneAsync(_callItem.PhoneNumber, openLeadsOnly: true, ownLeadsOnly: true);
                if (leads == null || leads.Count == 0)
                {
                    leads = await amoCrmService.GetLeadsByPhoneAsync(_callItem.PhoneNumber, openLeadsOnly: false, ownLeadsOnly: true);
                    if (leads.Count > 0)
                    {
                        MainWindow.Log($"[CallDetails] Manual Amo: no open deals; offering {leads.Count} lead(s) including closed");
                    }
                }

                if (leads == null || leads.Count == 0)
                {
                    var choice = CustomMessageBox.Show(
                        "There is no open deal for this contact.\n\nAttach the call result to the contact?",
                        "No open deal",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question,
                        msgOwner,
                        "Yes",
                        "No");

                    if (choice != MessageBoxResult.Yes)
                    {
                        return;
                    }

                    selectedContactId = await amoCrmService.FindContactByPhoneAsync(_callItem.PhoneNumber);
                    if (!selectedContactId.HasValue)
                    {
                        CustomMessageBox.Show(
                            "No contact with this phone number was found in AmoCRM.",
                            "Contact not found",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning,
                            msgOwner);
                        return;
                    }

                    attachToContact = true;
                    MainWindow.Log($"[CallDetails] Manual Amo: attach call result to contact {selectedContactId.Value} (no open leads)");
                }
                else
                {
                    string? subdomain = amoCrmService.KommoSubdomain;
                    if (string.IsNullOrWhiteSpace(subdomain))
                    {
                        try
                        {
                            string settingsPath = AppDataHelper.GetSettingsFilePath();
                            if (File.Exists(settingsPath))
                            {
                                string json = File.ReadAllText(settingsPath);
                                var settings = JsonConvert.DeserializeObject<AppSettings>(json);
                                subdomain = settings?.AmoCrmSubdomain;
                            }
                        }
                        catch (Exception ex)
                        {
                            MainWindow.Log($"[CallDetails] Error loading subdomain: {ex.Message}");
                        }
                    }

                    var selectionWindow = new LeadSelectionWindow(leads, subdomain);
                    if (IsLoaded && IsVisible)
                        selectionWindow.Owner = _host;

                    bool? selectionResult = selectionWindow.ShowDialog();
                    if (selectionResult == true && selectionWindow.SelectedLeadId.HasValue)
                    {
                        selectedLeadId = selectionWindow.SelectedLeadId.Value;
                        MainWindow.Log($"[CallDetails] User selected lead ID: {selectedLeadId} for manual Amo call result");
                    }
                    else
                    {
                        MainWindow.Log($"[CallDetails] User cancelled lead selection for manual Amo call result");

                        _callItem.AmoCrmUploadStatus = AmoCrmUploadStatus.Cancelled;
                        _callItem.AmoCrmUploadReason = "User cancelled lead selection";
                        var callHistoryService = new CallHistoryService();
                        callHistoryService.UpdateAmoCrmUploadStatus(_callItem.PhoneNumber, _callItem.CallTime, AmoCrmUploadStatus.Cancelled, "User cancelled lead selection");
                        UpdateAmoCrmUploadStatusDisplay();

                        return;
                    }

                    if (!selectedLeadId.HasValue)
                    {
                        CustomMessageBox.Show(
                            "No lead selected.\n\nCannot send this call to AmoCRM.",
                            "No Lead Selected",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning,
                            msgOwner);
                        return;
                    }
                }
            }


            bool isIncoming = _callItem.IsIncoming;
            string? callFromLabel = AmoCallFromLabelResolver.Resolve(_callItem);

            if (!hasRecording)
            {
                bool success;
                if (attachToContact)
                    success = await amoCrmService.ManuallyUploadMissedCallToContactAsync(
                        selectedContactId!.Value,
                        _callItem.PhoneNumber,
                        isIncoming,
                        _callItem.CallTime,
                        callFromLabel);
                else
                    success = await amoCrmService.ManuallyUploadMissedCallToLeadAsync(
                        selectedLeadId!.Value,
                        _callItem.PhoneNumber,
                        isIncoming,
                        _callItem.CallTime,
                        callFromLabel);

                if (success)
                {
                    var callHistoryService = new CallHistoryService();
                    if (attachToContact)
                    {
                        CustomMessageBox.Show(
                            "Missed-call note was added to the contact in AmoCRM.",
                            "Success",
                            MessageBoxButton.OK,
                            MessageBoxImage.Information,
                            msgOwner);

                        _callItem.AmoCrmLeadId = null;
                        callHistoryService.UpdateAmoCrmLeadId(_callItem.PhoneNumber, _callItem.CallTime, null);
                        AmoCrmLeadTextBlock.Text = "Contact";
                        OpenAmoCrmLeadButton.Visibility = Visibility.Collapsed;
                        _amoCrmContactId = selectedContactId;
                        OpenAmoCrmContactButton.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        CustomMessageBox.Show(
                            $"Missed-call note was added to AmoCRM lead {selectedLeadId!.Value}.",
                            "Success",
                            MessageBoxButton.OK,
                            MessageBoxImage.Information,
                            msgOwner);

                        _callItem.AmoCrmLeadId = selectedLeadId;
                        AmoCrmLeadTextBlock.Text = $"Lead #{selectedLeadId.Value}";
                        OpenAmoCrmLeadButton.Visibility = Visibility.Visible;
                        OpenAmoCrmContactButton.Visibility = Visibility.Collapsed;
                    }

                    _callItem.AmoCrmUploadStatus = AmoCrmUploadStatus.Uploaded;
                    _callItem.AmoCrmUploadReason = null;
                    callHistoryService.UpdateAmoCrmUploadStatus(_callItem.PhoneNumber, _callItem.CallTime, AmoCrmUploadStatus.Uploaded, null);
                    UpdateAmoCrmUploadStatusDisplay();
                }
                else
                {
                    CustomMessageBox.Show(
                        "Failed to add the missed-call note.\n\nPlease check the logs for details.",
                        "Failed",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error,
                        msgOwner);

                    _callItem.AmoCrmUploadStatus = AmoCrmUploadStatus.Failed;
                    _callItem.AmoCrmUploadReason = "Manual missed-call note failed";
                    var callHistoryService = new CallHistoryService();
                    callHistoryService.UpdateAmoCrmUploadStatus(_callItem.PhoneNumber, _callItem.CallTime, AmoCrmUploadStatus.Failed, "Manual missed-call note failed");
                    UpdateAmoCrmUploadStatusDisplay();
                }

                return;
            }

            int durationSeconds;
            if (_callItem.Duration.HasValue && _callItem.Duration.Value.TotalSeconds > 0.5)
            {
                durationSeconds = (int)Math.Round(_callItem.Duration.Value.TotalSeconds);
            }
            else
            {
                durationSeconds = CallWindowHelpers.EstimateWavDurationSeconds(recordingFile);
                if (durationSeconds <= 0)
                {
                    try
                    {
                        var fi = new FileInfo(recordingFile!);
                        double bytesPerSecond = 48000.0 * 2.0;
                        durationSeconds = (int)Math.Max(1, Math.Round(fi.Length / bytesPerSecond));
                        MainWindow.Log($"[CallDetails] Estimated call duration from local file size: {durationSeconds} s (length={fi.Length} bytes)");
                    }
                    catch (Exception ex)
                    {
                        MainWindow.Log($"[CallDetails] Error estimating duration from file: {ex.Message}");
                        durationSeconds = 0;
                    }
                }
            }

            bool wasAnswered = _callItem.WasAnswered;
            var chs = new CallHistoryService();

            bool uploadOk;
            if (attachToContact)
            {
                uploadOk = await amoCrmService.ManuallyUploadRecordingToContactAsync(
                    selectedContactId!.Value,
                    recordingFile!,
                    _callItem.PhoneNumber,
                    isIncoming,
                    durationSeconds,
                    wasAnswered,
                    callFromLabel);
            }
            else
            {
                uploadOk = await amoCrmService.ManuallyUploadRecordingToLeadAsync(
                    selectedLeadId!.Value,
                    recordingFile!,
                    _callItem.PhoneNumber,
                    isIncoming,
                    durationSeconds,
                    wasAnswered,
                    callFromLabel);
            }

            if (uploadOk)
            {
                if (attachToContact)
                {
                    CustomMessageBox.Show(
                        "Recording was uploaded and attached to the contact in AmoCRM.",
                        "Success",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information,
                        msgOwner);

                    _callItem.AmoCrmLeadId = null;
                    chs.UpdateAmoCrmLeadId(_callItem.PhoneNumber, _callItem.CallTime, null);
                    AmoCrmLeadTextBlock.Text = "Contact";
                    OpenAmoCrmLeadButton.Visibility = Visibility.Collapsed;
                    _amoCrmContactId = selectedContactId;
                    OpenAmoCrmContactButton.Visibility = Visibility.Visible;
                }
                else
                {
                    CustomMessageBox.Show(
                        $"Recording was uploaded to AmoCRM lead {selectedLeadId!.Value}.",
                        "Success",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information,
                        msgOwner);

                    _callItem.AmoCrmLeadId = selectedLeadId;
                    AmoCrmLeadTextBlock.Text = $"Lead #{selectedLeadId.Value}";
                    OpenAmoCrmLeadButton.Visibility = Visibility.Visible;
                    OpenAmoCrmContactButton.Visibility = Visibility.Collapsed;
                }


                _callItem.AmoCrmUploadStatus = AmoCrmUploadStatus.Uploaded;
                _callItem.AmoCrmUploadReason = null;
                var detectedSource = CallWindowHelpers.DetectRecordingUploadSource(recordingFile);
                _callItem.AmoCrmUploadedRecordingSource = detectedSource;
                chs.UpdateAmoCrmUploadStatus(
                    _callItem.PhoneNumber,
                    _callItem.CallTime,
                    AmoCrmUploadStatus.Uploaded,
                    null,
                    detectedSource != AmoCrmUploadedRecordingSource.None ? detectedSource : AmoCrmUploadedRecordingSource.Local);
                UpdateAmoCrmUploadStatusDisplay();
            }
            else
            {
                CustomMessageBox.Show(
                    "Failed to upload the recording.\n\nPlease check the logs for details.",
                    "Failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error,
                    msgOwner);

                _callItem.AmoCrmUploadStatus = AmoCrmUploadStatus.Failed;
                _callItem.AmoCrmUploadReason = "Manual upload failed";
                chs.UpdateAmoCrmUploadStatus(_callItem.PhoneNumber, _callItem.CallTime, AmoCrmUploadStatus.Failed, "Manual upload failed");
                UpdateAmoCrmUploadStatusDisplay();
            }
        }

        private async void OpenAmoCrmLeadButton_Click(object sender, RoutedEventArgs e)
        {
            if (_callItem.AmoCrmLeadId is long lead)
                await OpenAmoCrmEntityAsync("leads", lead);
        }

        private async void OpenAmoCrmContactButton_Click(object sender, RoutedEventArgs e)
        {
            if (_amoCrmContactId is long contact)
                await OpenAmoCrmEntityAsync("contacts", contact);
        }

        private async Task OpenAmoCrmEntityAsync(string entity, long id)
        {
            try
            {
                var baseUrl = _host.GetAmoCrmService()?.GetAccountWebBaseUrl();
                if (string.IsNullOrWhiteSpace(baseUrl) && _host.GetMikoPbxCdrService() is MikoPbxCdrService gateway)
                {
                    var (session, _) = await gateway.GetKommoSessionAsync();
                    baseUrl = AmoCrmAccountUrl.TryBuildWebBaseUrlFromReferer(session?.AccountBaseUrl)
                        ?? AmoCrmAccountUrl.TryBuildWebBaseUrl(session?.Subdomain);
                }
                baseUrl ??= AmoCrmAccountUrl.TryBuildWebBaseUrl(AppDataHelper.LoadSettingsOrNew().AmoCrmSubdomain);
                if (_disposed)
                    return;
                if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var account) ||
                    account.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(account.UserInfo))
                {
                    CustomMessageBox.Show("The amoCRM account address is unavailable. Check your connection in Settings.",
                        "amoCRM not available", MessageBoxButton.OK, MessageBoxImage.Warning, _host);
                    return;
                }

                var link = new Uri(account, $"/{entity}/detail/{id}");
                Process.Start(new ProcessStartInfo { FileName = link.AbsoluteUri, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MainWindow.Log($"[CallDetails] Could not open amoCRM: {ex.Message}");
                if (!_disposed)
                    CustomMessageBox.Show("Could not open this record in amoCRM.", "Could not open amoCRM",
                        MessageBoxButton.OK, MessageBoxImage.Error, _host);
            }
        }

        private async Task<bool> ManualUploadViaGatewayKommoAsync(
            MikoPbxCdrService pbxGateway,
            long? selectedLeadId,
            Window? msgOwner)
        {
            bool isIncoming = _callItem.IsIncoming;
            bool wasAnswered = _callItem.WasAnswered || _callItem.AnswerTime.HasValue;
            int durationSeconds = _callItem.Duration.HasValue
                ? (int)Math.Round(_callItem.Duration.Value.TotalSeconds)
                : 0;
            string? callFromLabel = AmoCallFromLabelResolver.Resolve(_callItem);
            var settings = AppDataHelper.LoadSettingsOrNew();
            bool enableRecordingUpload = settings.EnableAmoCrmRecordingUpload;

            string connectionSlot = _callItem.ConnectionSlot == CallConnectionSlot.Secondary
                ? "secondary"
                : "main";

            var request = new KommoProcessCallRetryRequest
            {
                Phone = _callItem.PhoneNumber,
                CallTime = CallWindowHelpers.FormatCallTimeUtcIso(_callItem.CallTime),
                IsIncoming = isIncoming,
                DurationSeconds = durationSeconds,
                WasAnswered = wasAnswered,
                LeadId = selectedLeadId,
                ClientRecordingEnabled = false,
                ConnectionSlot = connectionSlot,
                CallFromLabel = callFromLabel,
                EnableRecordingUpload = enableRecordingUpload,
                AnswerTime = _callItem.AnswerTime?.ToUniversalTime().ToString("o"),
                CallEndTime = CallWindowHelpers.FormatCallEndTimeIso(_callItem),
            };

            MainWindow.Log("[CallDetails] Gateway Kommo: manual retry/process-call (Miko PBX recording)");
            var (job, error) = await pbxGateway.RetryKommoProcessCallAsync(request).ConfigureAwait(true);
            if (job == null || string.IsNullOrWhiteSpace(job.Id))
            {
                CustomMessageBox.Show(
                    $"Gateway Kommo upload failed.\n\n{error ?? "Unknown error"}",
                    "Failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error,
                    msgOwner);
                _callItem.AmoCrmUploadStatus = AmoCrmUploadStatus.Failed;
                _callItem.AmoCrmUploadReason = error;
                new CallHistoryService().UpdateAmoCrmUploadStatus(
                    _callItem.PhoneNumber, _callItem.CallTime, AmoCrmUploadStatus.Failed, error);
                return false;
            }

            KommoProcessCallJobStatus? finalStatus = null;
            for (int i = 0; i < 90; i++)
            {
                await Task.Delay(2000).ConfigureAwait(true);
                finalStatus = await pbxGateway.GetKommoProcessCallStatusAsync(job.Id).ConfigureAwait(true);
                if (finalStatus == null)
                    continue;
                string st = finalStatus.Status?.ToLowerInvariant() ?? "";
                if (st is "uploaded" or "failed" or "skipped")
                    break;
            }

            if (finalStatus == null)
            {
                CustomMessageBox.Show(
                    "Gateway Kommo upload timed out waiting for status.",
                    "Failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning,
                    msgOwner);
                return false;
            }

            var uploadStatus = (finalStatus.Status ?? "").ToLowerInvariant() switch
            {
                "uploaded" => AmoCrmUploadStatus.Uploaded,
                "failed" => AmoCrmUploadStatus.Failed,
                _ => AmoCrmUploadStatus.NotUploaded,
            };

            AmoCrmUploadedRecordingSource? source = null;
            if (!string.IsNullOrEmpty(finalStatus.UploadSource))
            {
                if (finalStatus.UploadSource.Equals("miko_pbx", StringComparison.OrdinalIgnoreCase))
                    source = AmoCrmUploadedRecordingSource.MikoPbx;
                else if (finalStatus.UploadSource.Equals("local", StringComparison.OrdinalIgnoreCase)
                         || finalStatus.UploadSource.Equals("client", StringComparison.OrdinalIgnoreCase))
                    source = AmoCrmUploadedRecordingSource.Local;
            }

            _callItem.AmoCrmUploadStatus = uploadStatus;
            _callItem.AmoCrmUploadReason = finalStatus.Reason;
            if (source.HasValue)
                _callItem.AmoCrmUploadedRecordingSource = source.Value;
            if (finalStatus.LeadId.HasValue)
                _callItem.AmoCrmLeadId = finalStatus.LeadId;

            var chs = new CallHistoryService();
            chs.UpdateAmoCrmUploadStatus(
                _callItem.PhoneNumber,
                _callItem.CallTime,
                uploadStatus,
                finalStatus.Reason,
                source);
            if (finalStatus.LeadId.HasValue)
                chs.UpdateAmoCrmLeadId(_callItem.PhoneNumber, _callItem.CallTime, finalStatus.LeadId);

            string? sessionId = _callItem.Transport == CallTransport.WebRtc
                ? _callItem.WebRtcSessionId
                : _callItem.SipCallId;
            if (chs.ApplyPbxTruthFromGateway(
                    _callItem.PhoneNumber,
                    _callItem.CallTime,
                    finalStatus.PbxWasAnswered,
                    finalStatus.PbxDurationSeconds,
                    sessionId))
            {
                var refreshed = chs.GetCall(_callItem.PhoneNumber, _callItem.CallTime);
                if (refreshed != null)
                    _callItem = refreshed;
                RefreshCallStatusDisplay();
            }

            if (uploadStatus == AmoCrmUploadStatus.Uploaded)
            {
                CustomMessageBox.Show(
                    "Call was processed via PBX Gateway Kommo.",
                    "Success",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information,
                    msgOwner);
                return true;
            }

            CustomMessageBox.Show(
                $"Gateway Kommo upload failed.\n\n{finalStatus.Reason ?? finalStatus.Status}",
                "Failed",
                MessageBoxButton.OK,
                MessageBoxImage.Error,
                msgOwner);
            return false;
        }

    }
}
#endif