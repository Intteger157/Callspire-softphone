using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Softphone.Audio;

namespace Softphone.AppHost.ViewModels
{
    /// <summary>
    /// UI-agnostic state machine for one call (SIP or WebRTC), ported from the WPF <c>CallWindow</c>.
    /// The view binds to the observable properties and calls the public verbs
    /// (<see cref="AnswerAsync"/>, <see cref="HangupAsync"/>, <see cref="ToggleMuteAsync"/>, …).
    /// The view model reports completion through <see cref="Completed"/> and asks the host to close
    /// through <see cref="CloseRequested"/>. All property changes are marshalled to the UI thread.
    /// </summary>
    public sealed class CallViewModel : ObservableObject, IDisposable
    {
        private const int StandardConnectingTimeoutMs = 25000;
        private const int OriginateConnectingTimeoutMs = 90000;
        private const int WebRtcMediaConnectWatchdogMs = 12000;
        private const int CloseDelayMs = 800;

        private readonly DesktopAppController _controller;
        private readonly CallWindowRequest _request;
        private readonly SipService? _sip;
        private readonly WebRtcService? _webRtc;
        private readonly bool _useWebRtc;
        private readonly string _logPrefix;
        private readonly List<string> _technicalDetails = new();
        private readonly object _stateLock = new();

        private ITonePlayer? _ringback;
        private WebRtcRecordingSession? _recording;
        private Timer? _tickTimer;
        private CancellationTokenSource? _connectingTimeoutCts;
        private CancellationTokenSource? _mediaWatchdogCts;

        // Call facts
        private DateTime? _ringbackStart;
        private DateTime? _ringbackEnd;
        private DateTime? _answerTime;
        private bool _wasAnswered;
        private readonly bool _isIncoming;
        private readonly Lazy<Task<KommoCallContext>> _callContext;
        private CallEndedBy _endedBy = CallEndedBy.Unknown;
        private string? _webRtcSessionId;
        private string? _sipCallId;
        private string? _outboundCallerId;
        private string? _recordingPath;
        private bool _completed;
        private bool _closing;
        private bool _webRtcAcceptedPending;
        private bool _webRtcMediaReady;
        private bool _originateRemoteAnswered;
        private bool _originateRenegotiated;
        private bool _webRtcIceConnected;
        private bool _webRtcRemoteAudioStarted;
        private bool _webRtcTerminationHandled;
        private bool _isOriginate;

        // Bindable UI state
        private string _callerDisplay = "";
        private string _statusText = "";
        private string _timerText = "";
        private CallUiTone _statusTone = CallUiTone.Neutral;
        private bool _showIncomingButtons;
        private bool _incomingActionPending;
        private bool _showHangupButton = true;
        private bool _showControls;
        private bool _isMuted;
        private bool _isOnHold;
        private bool _isKeypadVisible;
        private bool _isRecordingIndicatorVisible;
        private bool _showLinkQuality;
        private string _linkQualityLabel = "";
        private string _linkQualityDetail = "";
        private string _linkQualityLevel = "unknown";
        private int _linkQualityBars;

        public event Action<CallEndedReport>? Completed;
        public event Action? CloseRequested;

        public CallViewModel(DesktopAppController controller, CallWindowRequest request)
        {
            _controller = controller ?? throw new ArgumentNullException(nameof(controller));
            _request = request ?? throw new ArgumentNullException(nameof(request));
            _sip = request.Sip;
            _webRtc = request.WebRtc;
            _useWebRtc = request.Transport == CallTransport.WebRtc;
            _isIncoming = request.IsIncoming;
            _callContext = new Lazy<Task<KommoCallContext>>(ResolveCallContextAsync);
            _isOriginate = request.IsOriginateCall;
            _webRtcSessionId = request.IncomingSessionId;
            _logPrefix = _useWebRtc ? "[WebRTC Call]" : "[SIP Call]";

            PhoneNumber = request.PhoneNumber;
            CallStartTime = request.CallStartTime;
            _callerDisplay = request.PhoneNumber;
            _outboundCallerId = request.Slot == ConnectionSlot.Main ? controller.ViewModel.SelectedCallerId?.Number : null;

            if (_isIncoming)
            {
                _statusText = "Incoming call";
                _statusTone = CallUiTone.Good;
                _showIncomingButtons = true;
                _showHangupButton = false;
                _showControls = false;
            }
            else
            {
                _statusText = _isOriginate ? "Connecting via PBX..." : "Calling...";
                _statusTone = CallUiTone.Good;
                _showIncomingButtons = false;
                _showHangupButton = true;
                _showControls = false;
            }

            AddDetail(_isIncoming
                ? $"Incoming {(_useWebRtc ? "WebRTC" : "SIP")} call from {request.PhoneNumber}"
                : $"Initiating {(_useWebRtc ? "WebRTC" : "SIP")} call to {request.PhoneNumber}");
        }

        // ───────────────────────── bindable ─────────────────────────

        public string PhoneNumber { get; }
        public DateTime CallStartTime { get; }
        /// <summary>The request this call was opened with (slot, originate flag) — for hosts that project state remotely.</summary>
        public CallWindowRequest Request => _request;
        public bool IsWebRtc => _useWebRtc;
        public bool IsIncoming => _isIncoming;
        public string TransportLabel => _useWebRtc ? "WebRTC" : "SIP";
        public string ConnectionLabel => _request.Slot == ConnectionSlot.Main
            ? _controller.ViewModel.Main.DisplayName
            : _controller.ViewModel.Secondary.DisplayName;
        public string WindowTitle => ShowIncomingButtons ? "Incoming call" : "Active call";

        public string CallerDisplay { get => _callerDisplay; private set => Set(ref _callerDisplay, value); }
        public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }
        public string TimerText { get => _timerText; private set => Set(ref _timerText, value); }
        public CallUiTone StatusTone
        {
            get => _statusTone;
            private set { if (Set(ref _statusTone, value)) { OnPropertyChanged(nameof(IsStatusGood)); OnPropertyChanged(nameof(IsStatusBad)); } }
        }
        public bool IsStatusGood => _statusTone == CallUiTone.Good;
        public bool IsStatusBad => _statusTone == CallUiTone.Bad;

        public bool ShowIncomingButtons { get => _showIncomingButtons; private set => Set(ref _showIncomingButtons, value); }
        public bool IncomingActionPending { get => _incomingActionPending; private set => Set(ref _incomingActionPending, value); }
        public bool ShowHangupButton { get => _showHangupButton; private set => Set(ref _showHangupButton, value); }
        public bool ShowControls { get => _showControls; private set => Set(ref _showControls, value); }
        public bool IsMuted { get => _isMuted; private set { if (Set(ref _isMuted, value)) OnPropertyChanged(nameof(IsNotMuted)); } }
        public bool IsNotMuted => !_isMuted;
        public bool IsOnHold { get => _isOnHold; private set { if (Set(ref _isOnHold, value)) OnPropertyChanged(nameof(IsNotOnHold)); } }
        public bool IsNotOnHold => !_isOnHold;
        public bool IsKeypadVisible { get => _isKeypadVisible; set => Set(ref _isKeypadVisible, value); }
        public bool IsRecordingIndicatorVisible { get => _isRecordingIndicatorVisible; private set => Set(ref _isRecordingIndicatorVisible, value); }
        public bool WasAnswered => _wasAnswered;

        /// <summary>Live PBX media-path quality, visible once the call is connected.</summary>
        public bool ShowLinkQuality { get => _showLinkQuality; private set => Set(ref _showLinkQuality, value); }
        public string LinkQualityLabel { get => _linkQualityLabel; private set => Set(ref _linkQualityLabel, value); }
        public string LinkQualityDetail { get => _linkQualityDetail; private set => Set(ref _linkQualityDetail, value); }
        /// <summary>"unknown" | "excellent" | "good" | "fair" | "poor"</summary>
        public string LinkQualityLevel { get => _linkQualityLevel; private set => Set(ref _linkQualityLevel, value); }
        public int LinkQualityBars { get => _linkQualityBars; private set => Set(ref _linkQualityBars, value); }

        // ───────────────────────── lifecycle ─────────────────────────

        /// <summary>Attach to service events and, for outgoing calls, dial.</summary>
        public async Task StartAsync()
        {
            if (_useWebRtc) HookWebRtc(); else HookSip();
            if (_controller.Settings.EnableAmoCrmIntegration)
                _ = GetCallContextAsync();

            if (_isIncoming)
            {
                PlatformRingtone.Configure(_controller.Settings);
                PlatformRingtone.Start();
                return;
            }

            StartConnectingTimeout(_isOriginate ? OriginateConnectingTimeoutMs : StandardConnectingTimeoutMs);

            try
            {
                if (_useWebRtc)
                {
                    if (_isOriginate) await StartOriginateAsync().ConfigureAwait(false);
                    else await StartWebRtcCallAsync().ConfigureAwait(false);
                }
                else
                {
                    if (_sip == null) throw new InvalidOperationException("SIP service is not available");
                    await _sip.CallAsync(PhoneNumber).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                Log($"dial failed: {ex.Message}");
                AddDetail($"ERROR: {ex.Message}");
                FailAndClose("Call failed", CallEndedBy.Unknown);
            }
        }

        private async Task StartWebRtcCallAsync()
        {
            if (_webRtc == null) throw new InvalidOperationException("WebRTC service is not available");
            if (!_webRtc.IsReadyForCalls) throw new InvalidOperationException("WebRTC service not ready");

            // MikoPBX WebRTC endpoints are addressed as <number>-WS.
            string target = PhoneNumber.EndsWith("-WS", StringComparison.OrdinalIgnoreCase) ? PhoneNumber : $"{PhoneNumber}-WS";
            AddDetail($"Calling target {target} (MikoPBX WebRTC endpoint)");
            await _webRtc.MakeCallAsync(target).ConfigureAwait(false);
        }

        private async Task StartOriginateAsync()
        {
            if (_webRtc == null) throw new InvalidOperationException("WebRTC service is not available");
            AddDetail("PBX originate requested");
            _ = _webRtc.NotifyOriginatePendingAsync(true);

            var result = await _controller.BeginOriginateAsync(PhoneNumber, sessionId =>
            {
                _webRtcSessionId = sessionId;
                AddDetail($"Originate callback attached (SessionId: {sessionId})");
                Ui(() =>
                {
                    if (!_closing && !_wasAnswered && !_webRtcAcceptedPending)
                        SetStatus("Calling...", CallUiTone.Good);
                });
            }).ConfigureAwait(false);

            if (result == null || !result.Success)
            {
                _ = _webRtc.NotifyOriginatePendingAsync(false);
                throw new InvalidOperationException(result?.Error ?? "PBX originate failed");
            }
            AddDetail("Originate accepted by PBX, waiting for callback");
        }

        // ───────────────────────── verbs ─────────────────────────

        public async Task AnswerAsync()
        {
            if (_closing || !ShowIncomingButtons || IncomingActionPending) return;
            IncomingActionPending = true;
            SetStatus("Connecting...", CallUiTone.Good);
            PlatformRingtone.Stop();
            AddDetail("Answering");
            try
            {
                if (_useWebRtc)
                {
                    if (_webRtc == null) throw new InvalidOperationException("WebRTC service is not available");
                    await _webRtc.AnswerAsync(_webRtcSessionId).ConfigureAwait(false);
                }
                else
                {
                    if (_sip == null) throw new InvalidOperationException("SIP service is not available");
                    bool ok = await _sip.AnswerIncomingCallAsync().ConfigureAwait(false);
                    if (!ok) { RestoreIncomingActions(); return; }
                    // SIP: "Call connected"/"Call answered" status confirms; be optimistic for the UI.
                    Ui(() => MarkConnected());
                }
            }
            catch (Exception ex)
            {
                Log($"answer failed: {ex.Message}");
                RestoreIncomingActions();
            }
        }

        private void RestoreIncomingActions() => Ui(() =>
        {
            if (_closing || !ShowIncomingButtons) return;
            IncomingActionPending = false;
            SetStatus("Answer failed", CallUiTone.Bad);
            PlatformRingtone.Start();
        });

        public async Task RejectAsync()
        {
            if (_closing || !ShowIncomingButtons || IncomingActionPending) return;
            IncomingActionPending = true;
            SetStatus("Call rejected", CallUiTone.Neutral);
            _endedBy = CallEndedBy.LocalUser;
            PlatformRingtone.Stop();
            AddDetail("Rejected by user");
            try
            {
                if (_useWebRtc)
                {
                    await HangupWebRtcAsync(operatorRequested: true).ConfigureAwait(false);
                }
                else if (_sip != null)
                {
                    var sipCallId = _sip.GetSipCallId(incoming: true);
                    await _sip.RejectIncomingCallAsync().ConfigureAwait(false);
                    ReportOperatorHangup(sipCallId);
                }
            }
            catch (Exception ex) { Log($"reject failed: {ex.Message}"); }
            FinishAndClose("Call rejected", CallUiTone.Neutral, immediate: true);
        }

        private void ReportOperatorHangup(string? sipCallId)
        {
            if (_controller.Gateway is { } gateway)
                _ = gateway.ReportOperatorHangupAsync(sipCallId);
        }

        private async Task HangupWebRtcAsync(bool operatorRequested)
        {
            if (_webRtc == null)
                return;
            var sessionId = _webRtcSessionId;
            bool canHangUp = _webRtc.CurrentCallState is WebRtcCallState.Ringing or WebRtcCallState.Calling or WebRtcCallState.Connected;
            await _webRtc.HangupAsync(sessionId).ConfigureAwait(false);
            if (operatorRequested && canHangUp && _controller.Gateway is { } gateway)
                _ = gateway.ReportWebRtcOperatorHangupAsync(sessionId);
        }

        public async Task HangupAsync(bool operatorRequested = true)
        {
            if (_endedBy == CallEndedBy.Unknown) _endedBy = CallEndedBy.LocalUser;
            AddDetail("Hangup by user");
            StopRingback();
            PlatformRingtone.Stop();
            try
            {
                if (_useWebRtc)
                {
                    if (_isOriginate && string.IsNullOrEmpty(_webRtcSessionId))
                    {
                        // Callback never arrived — nothing to hang up on the WebRTC side.
                        _controller.ClearOriginate();
                        if (_webRtc != null) _ = _webRtc.NotifyOriginatePendingAsync(false);
                    }
                    else if (_webRtc != null)
                    {
                        await HangupWebRtcAsync(operatorRequested).ConfigureAwait(false);
                    }
                }
                else
                {
                    var sipCallId = _sip?.GetSipCallId(_request.IsIncoming);
                    _sip?.Hangup();
                    if (operatorRequested)
                        ReportOperatorHangup(sipCallId);
                }
            }
            catch (Exception ex) { Log($"hangup failed: {ex.Message}"); }

            // SIP raises OnCallEnded; WebRTC raises call_ended. Both close the window.
            // Fallback: if the service never confirms, close anyway.
            _ = Task.Delay(3000).ContinueWith(_ => { if (!_completed) FinishAndClose("Call ended", CallUiTone.Neutral, immediate: true); }, TaskScheduler.Default);
        }

        public async Task ToggleMuteAsync()
        {
            bool mute = !_isMuted;
            try
            {
                if (_useWebRtc) { if (_webRtc != null) await _webRtc.SetMuteAsync(mute).ConfigureAwait(false); }
                else _sip?.SetMute(mute);
                Ui(() => IsMuted = mute);
                AddDetail(mute ? "Microphone muted" : "Microphone unmuted");
            }
            catch (Exception ex) { Log($"mute failed: {ex.Message}"); }
        }

        public async Task ToggleHoldAsync()
        {
            if (!_wasAnswered) return;
            bool hold = !_isOnHold;
            try
            {
                if (_useWebRtc) { if (_webRtc != null) await _webRtc.SetHoldAsync(hold, _webRtcSessionId).ConfigureAwait(false); }
                else if (_sip != null) await _sip.HoldCallAsync(hold).ConfigureAwait(false);
                Ui(() =>
                {
                    IsOnHold = hold;
                    SetStatus(hold ? "On hold" : "Connected", CallUiTone.Good);
                });
                AddDetail(hold ? "Call on hold" : "Call resumed");
            }
            catch (Exception ex) { Log($"hold failed: {ex.Message}"); }
        }

        public async Task SendDtmfAsync(char digit)
        {
            if (_closing || !_wasAnswered || !ShowControls || IsOnHold || !"0123456789*#".Contains(digit))
                return;

            try
            {
                if (_useWebRtc) { if (_webRtc != null) await _webRtc.SendDTMFAsync(digit).ConfigureAwait(false); }
                else _sip?.SendDTMF(digit);
                AddDetail("DTMF sent");
            }
            catch (Exception ex) { Log($"DTMF failed: {ex.Message}"); }
        }

        public void ToggleKeypad()
        {
            if (!_closing && ShowControls)
                IsKeypadVisible = !IsKeypadVisible;
        }

        // ───────────────────────── audio devices (WPF "speaker" button) ─────────────────────────

        /// <summary>One selectable in-call audio device. WebRTC: browser deviceId; SIP: PortAudio index as string.</summary>
        public sealed record CallAudioDevice(string Id, string Label, bool IsInput);

        /// <summary>
        /// WPF <c>SpeakerButton_Click</c>: lists microphones/speakers for the running call. WebRTC calls ask the
        /// engine (<c>enumerateDevices</c>); SIP calls on macOS/Linux enumerate PortAudio devices (Windows SIP calls
        /// cannot switch mid-call with WASAPI — an empty list is returned).
        /// </summary>
        public async Task<IReadOnlyList<CallAudioDevice>> EnumerateAudioDevicesAsync()
        {
            var list = new List<CallAudioDevice>();
            try
            {
                if (_useWebRtc)
                {
                    if (_webRtc == null) return list;
                    var devices = await _webRtc.EnumerateAudioDevicesAsync().ConfigureAwait(false);
                    foreach (var d in devices)
                    {
                        bool input = string.Equals(d.Kind, "audioinput", StringComparison.OrdinalIgnoreCase);
                        bool output = string.Equals(d.Kind, "audiooutput", StringComparison.OrdinalIgnoreCase);
                        if (!input && !output) continue;
                        string label = string.IsNullOrWhiteSpace(d.Label) ? (input ? "Microphone" : "Speaker") + $" {d.DeviceId[..Math.Min(6, d.DeviceId.Length)]}" : d.Label;
                        list.Add(new CallAudioDevice(d.DeviceId, label, input));
                    }
                }
                else if (!OperatingSystem.IsWindows() && PortAudioRuntime.IsAvailable)
                {
                    list.Add(new CallAudioDevice("-1", "System default", true));
                    list.Add(new CallAudioDevice("-1", "System default", false));
                    foreach (var d in PortAudioRuntime.EnumerateDevices())
                    {
                        if (d.IsInput) list.Add(new CallAudioDevice(d.Index.ToString(), d.IsDefaultInput ? $"{d.Name} (default)" : d.Name, true));
                        if (d.IsOutput) list.Add(new CallAudioDevice(d.Index.ToString(), d.IsDefaultOutput ? $"{d.Name} (default)" : d.Name, false));
                    }
                }
            }
            catch (Exception ex) { Log($"enumerate audio devices failed: {ex.Message}"); }
            return list;
        }

        /// <summary>Apply the devices chosen in the in-call picker. <c>null</c> keeps the current device.</summary>
        public async Task SwitchAudioDevicesAsync(string? inputId, string? outputId)
        {
            try
            {
                if (_useWebRtc)
                {
                    if (_webRtc != null) await _webRtc.SwitchAudioDeviceAsync(inputId, outputId).ConfigureAwait(false);
                }
                else if (_sip != null)
                {
                    int? mic = int.TryParse(inputId, out var m) && m >= 0 ? m : null;
                    int? spk = int.TryParse(outputId, out var s) && s >= 0 ? s : null;
                    _sip.ChangeAudioDevices(mic, spk);
                }
                AddDetail($"Audio devices switched (input={inputId ?? "keep"}, output={outputId ?? "keep"})");
            }
            catch (Exception ex) { Log($"switch audio devices failed: {ex.Message}"); throw; }
        }

        /// <summary>Called by the view when the window is closed by the OS / user without pressing hang up.</summary>
        public void OnViewClosed()
        {
            if (!_completed)
            {
                if (_endedBy == CallEndedBy.Unknown) _endedBy = CallEndedBy.LocalUser;
                _ = HangupAsync(operatorRequested: false);
                Complete();
            }
            Dispose();
        }

        // ───────────────────────── SIP events ─────────────────────────

        private void HookSip()
        {
            if (_sip == null) return;
            _sip.OnStatusChanged += OnSipStatus;
            _sip.OnCallEnded += OnSipCallEnded;
            _sip.OnRecordingFinalized += OnSipRecordingFinalized;
            _sip.OnOutboundCallerIdReceived += OnSipOutboundCallerId;
            _sip.OnLinkQualityChanged += OnLinkQualityChanged;
        }

        private void UnhookSip()
        {
            if (_sip == null) return;
            _sip.OnStatusChanged -= OnSipStatus;
            _sip.OnCallEnded -= OnSipCallEnded;
            _sip.OnRecordingFinalized -= OnSipRecordingFinalized;
            _sip.OnOutboundCallerIdReceived -= OnSipOutboundCallerId;
            _sip.OnLinkQualityChanged -= OnLinkQualityChanged;
        }

        private void OnSipOutboundCallerId(string callerId)
        {
            if (!string.IsNullOrWhiteSpace(callerId)) _outboundCallerId = callerId;
        }

        private void OnSipRecordingFinalized(string path)
        {
            if (!string.IsNullOrEmpty(path)) _recordingPath = path;
        }

        private void OnSipStatus(string status)
        {
            if (string.IsNullOrEmpty(status)) return;
            if (IsCallRelated(status)) AddDetail(status);

            Ui(() =>
            {
                if (_closing) return;

                if (status.Contains("100 Trying"))
                {
                    if (!_isIncoming && !_wasAnswered) SetStatus("Connecting...", CallUiTone.Good);
                }
                else if (status.Contains("180 Ringing") || status.Contains("183 Session Progress"))
                {
                    if (_isIncoming || _wasAnswered) return;
                    _ringbackStart ??= DateTime.Now;
                    SetStatus("Ringing...", CallUiTone.Good);
                }
                else if (status.Contains("Call connected") || status.Contains("Call answered") || status.Contains("Call progress: 200 OK"))
                {
                    MarkConnected();
                }
                else if (status.Contains("Call ended by remote party"))
                {
                    _endedBy = CallEndedBy.RemoteParty;
                }
                else if (IsSipRemoteFailure(status))
                {
                    _endedBy = CallEndedBy.RemoteParty;
                    if (!_wasAnswered) SetStatus(FriendlySipFailure(status), CallUiTone.Bad);
                }
                else if (status.Contains("Call failed") || status.Contains("No answer (timeout)", StringComparison.OrdinalIgnoreCase)
                         || status.Contains("Call cancelled", StringComparison.OrdinalIgnoreCase))
                {
                    if (!_wasAnswered) SetStatus(FriendlySipFailure(status), CallUiTone.Bad);
                }
                else if (status.Contains("Call on hold")) { IsOnHold = true; }
                else if (status.Contains("Call resumed")) { IsOnHold = false; }
            });
        }

        private void OnSipCallEnded()
        {
            Ui(() =>
            {
                _recordingPath ??= _sip?.CurrentRecordingFilePath;
                string text = _wasAnswered ? "Call ended"
                    : _statusTone == CallUiTone.Bad ? _statusText
                    : _isIncoming ? "Missed call"
                    : "Call ended";
                FinishAndClose(text, _statusTone == CallUiTone.Bad ? CallUiTone.Bad : CallUiTone.Neutral);
            });
        }

        private static bool IsSipRemoteFailure(string s) =>
            s.Contains("Busy Here", StringComparison.OrdinalIgnoreCase) || s.Contains("Line busy", StringComparison.OrdinalIgnoreCase)
            || s.Contains("Decline", StringComparison.OrdinalIgnoreCase) || s.Contains("Call declined", StringComparison.OrdinalIgnoreCase)
            || s.Contains("Temporarily Unavailable", StringComparison.OrdinalIgnoreCase) || s.Contains("Subscriber unavailable", StringComparison.OrdinalIgnoreCase)
            || s.Contains("cause=480", StringComparison.OrdinalIgnoreCase);

        private static string FriendlySipFailure(string s)
        {
            if (s.Contains("Line busy", StringComparison.OrdinalIgnoreCase) || s.Contains("Busy Here", StringComparison.OrdinalIgnoreCase)) return "Line busy";
            if (s.Contains("declined", StringComparison.OrdinalIgnoreCase) || s.Contains("Decline", StringComparison.OrdinalIgnoreCase)) return "Call declined";
            if (s.Contains("unavailable", StringComparison.OrdinalIgnoreCase) || s.Contains("cause=480", StringComparison.OrdinalIgnoreCase)) return "Subscriber unavailable";
            if (s.Contains("Call cancelled", StringComparison.OrdinalIgnoreCase)) return "Call cancelled";
            if (s.Contains("Number not found", StringComparison.OrdinalIgnoreCase) || s.Contains("404")) return "Number not found";
            if (s.Contains("No answer", StringComparison.OrdinalIgnoreCase)) return "No answer";
            if (s.Contains("Cannot reach SIP server", StringComparison.OrdinalIgnoreCase) || s.Contains("unreachable", StringComparison.OrdinalIgnoreCase)) return "Call failed: server unreachable";
            if (s.Contains("timeout", StringComparison.OrdinalIgnoreCase)) return "Call failed: timeout";
            return "Call failed";
        }

        private static bool IsCallRelated(string s) =>
            s.Contains("Call") || s.Contains("INVITE") || s.Contains("SIP Response") || s.Contains("Ringing") || s.Contains("Trying")
            || s.Contains("Session Progress") || s.Contains("200 OK") || s.Contains("BYE") || s.Contains("CANCEL") || s.Contains("Busy")
            || s.Contains("Failed") || s.Contains("Hanging up");

        // ───────────────────────── WebRTC events ─────────────────────────

        private void HookWebRtc()
        {
            if (_webRtc == null) return;
            _webRtc.Event += OnWebRtcEvent;
            _webRtc.OnLinkQualityChanged += OnLinkQualityChanged;
        }

        private void UnhookWebRtc()
        {
            if (_webRtc == null) return;
            _webRtc.Event -= OnWebRtcEvent;
            _webRtc.OnLinkQualityChanged -= OnLinkQualityChanged;
        }

        private void OnWebRtcEvent(WebRtcEventDto dto)
        {
            if (dto == null) return;

            if (WebRtcRecordingSession.IsRecordingEvent(dto.Type))
            {
                _recording?.HandleEvent(dto);
                return;
            }

            // Ignore events for other sessions once we are bound to one.
            if (!string.IsNullOrEmpty(_webRtcSessionId) && !string.IsNullOrEmpty(dto.SessionId)
                && dto.SessionId != _webRtcSessionId
                && dto.Type is not ("error" or "ua_disconnected" or "ua_registration_failed"))
                return;

            Ui(() => HandleWebRtcUiEvent(dto));
        }

        private void HandleWebRtcUiEvent(WebRtcEventDto dto)
        {
            if (_closing && dto.Type is not ("call_ended" or "call_failed")) return;

            switch (dto.Type)
            {
                case "makeCall_started":
                    if (_isIncoming || _wasAnswered || _webRtcAcceptedPending || _webRtcMediaReady) break;
                    CancelConnectingTimeout();
                    AddDetail($"Making call (WebRTC){(dto.SessionId != null ? $" (SessionId: {dto.SessionId})" : "")}");
                    SetStatus("Calling...", CallUiTone.Good);
                    StartConnectingTimeout(30000);
                    break;

                case "new_session":
                    CancelConnectingTimeout();
                    if (!string.IsNullOrEmpty(dto.SessionId)) _webRtcSessionId = dto.SessionId;
                    AddDetail($"New WebRTC session{(dto.SessionId != null ? $" (SessionId: {dto.SessionId})" : "")}");
                    break;

                case "call_progress":
                    if (_isIncoming || _wasAnswered || _webRtcAcceptedPending || _webRtcMediaReady) break;
                    AddDetail("Call in progress (WebRTC)");
                    SetStatus("Calling...", CallUiTone.Good);
                    if (_isOriginate)
                    {
                        ShowWebRtcRingback();
                    }
                    break;

                case "ringing":
                    if (_isIncoming || _webRtcAcceptedPending || _webRtcMediaReady) break;
                    if (_wasAnswered) { StopRingback(); break; }
                    ShowWebRtcRingback();
                    AddDetail("Remote party ringing (WebRTC)");
                    break;

                case "call_accepted":
                case "call_confirmed":
                    if (_wasAnswered || _webRtcAcceptedPending || _webRtcMediaReady) break;
                    if (_isIncoming)
                    {
                        PlatformRingtone.Stop();
                        ShowIncomingButtons = false;
                        ShowHangupButton = true;
                        IncomingActionPending = false;
                    }
                    CancelConnectingTimeout();
                    AddDetail($"Call {dto.Type.Replace("call_", "")} (WebRTC)");
                    _webRtcAcceptedPending = true;
                    if (_webRtcRemoteAudioStarted || _webRtcIceConnected)
                    {
                        FinalizeWebRtcConnected();
                    }
                    else
                    {
                        // Keep ringback until media is actually flowing (ICE connected / remote audio).
                        SetStatus("Connecting media...", CallUiTone.Good);
                        StartMediaWatchdog();
                    }
                    break;

                case "ice_connection_state_change":
                    {
                        string? state = dto.Data is { ValueKind: JsonValueKind.String } data
                            ? data.GetString() : TryGetString(dto.Data, "state") ?? dto.Message;
                        if (state is "connected" or "completed")
                        {
                            _webRtcIceConnected = true;
                            AddDetail($"ICE {state}");
                            if (_webRtcAcceptedPending && !_wasAnswered) FinalizeWebRtcConnected();
                        }
                        else if (state is "failed")
                        {
                            AddDetail("ICE failed");
                        }
                        break;
                    }

                case "sdp_renegotiated":
                    if (_isOriginate && dto.Data is { ValueKind: JsonValueKind.Object } sdp &&
                        sdp.TryGetProperty("stableCount", out var count) && count.ValueKind == JsonValueKind.Number &&
                        count.TryGetInt32(out int stableCount) && stableCount >= 2)
                        _originateRenegotiated = true;
                    break;

                case "remote_audio_started":
                    // A callback without an originate ID may only signal the bridge through audio.
                    if (_originateRenegotiated && dto.Data is { ValueKind: JsonValueKind.Object } audio &&
                        ((audio.TryGetProperty("afterRenegotiation", out var reneg) && reneg.ValueKind == JsonValueKind.True) ||
                         (audio.TryGetProperty("waitedMs", out var waited) && waited.ValueKind == JsonValueKind.Number &&
                          waited.TryGetInt32(out int ms) && ms >= 1000)))
                        _originateRemoteAnswered = true;
                    _webRtcRemoteAudioStarted = true;
                    if (_webRtcAcceptedPending && !_wasAnswered) FinalizeWebRtcConnected();
                    else if (_webRtcMediaReady && _originateRemoteAnswered) MarkConnected();
                    break;

                case "remote_party_answered":
                    AddDetail("Remote party answered");
                    if (_isOriginate)
                    {
                        _originateRemoteAnswered = true;
                        if (_webRtcMediaReady) MarkConnected();
                    }
                    break;

                case "call_hold":
                    if (!_wasAnswered) break;
                    IsOnHold = true;
                    SetStatus("On hold", CallUiTone.Good);
                    break;

                case "call_unhold":
                    if (!_wasAnswered) break;
                    IsOnHold = false;
                    SetStatus("Connected", CallUiTone.Good);
                    break;

                case "recording_started":
                    IsRecordingIndicatorVisible = true;
                    break;

                case "recording_stopped":
                    IsRecordingIndicatorVisible = false;
                    break;

                case "call_failed":
                    if (_webRtcTerminationHandled) break;
                    _webRtcTerminationHandled = true;
                    CancelConnectingTimeout();
                    StopMediaWatchdog();
                    StopRingback();
                    _recording?.Stop();
                    if (_ringbackStart.HasValue && !_ringbackEnd.HasValue) _ringbackEnd = DateTime.Now;
                    AddDetail($"Call failed (WebRTC){(dto.Cause != null ? $" (Cause: {dto.Cause})" : "")}{(dto.Message != null ? $" ({dto.Message})" : "")}");
                    _endedBy = DetectEndedBy(dto) ?? (_wasAnswered ? CallEndedBy.RemoteParty : _endedBy);
                    if (_isOriginate) { _controller.ClearOriginate(); if (_webRtc != null) _ = _webRtc.NotifyOriginatePendingAsync(false); }
                    FinishAndClose(_wasAnswered ? "Call ended" : FriendlyWebRtcFailure(dto), _wasAnswered ? CallUiTone.Neutral : CallUiTone.Bad);
                    break;

                case "call_ended":
                    if (_webRtcTerminationHandled) break;
                    _webRtcTerminationHandled = true;
                    CancelConnectingTimeout();
                    StopMediaWatchdog();
                    StopRingback();
                    IsOnHold = false;
                    _recording?.Stop();
                    if (_ringbackStart.HasValue && !_ringbackEnd.HasValue) _ringbackEnd = DateTime.Now;
                    if (_endedBy == CallEndedBy.Unknown)
                        _endedBy = DetectEndedBy(dto) ?? (_wasAnswered ? CallEndedBy.RemoteParty : CallEndedBy.LocalUser);
                    AddDetail($"Call ended (WebRTC){(dto.Cause != null ? $" (Cause: {dto.Cause})" : "")}");
                    if (_isOriginate) { _controller.ClearOriginate(); if (_webRtc != null) _ = _webRtc.NotifyOriginatePendingAsync(false); }
                    FinishAndClose(_wasAnswered ? "Call ended" : (_isIncoming ? "Missed call" : "Call ended"), CallUiTone.Neutral);
                    break;

                case "error":
                    AddDetail($"WebRTC error: {dto.Name ?? ""} {dto.Message ?? ""} (phase={dto.Phase ?? "?"})");
                    if (!_wasAnswered && dto.Phase is "getUserMedia" or "ua.call")
                    {
                        _endedBy = CallEndedBy.Unknown;
                        FinishAndClose(dto.Name == "NotAllowedError" ? "Microphone access denied" : "Call failed", CallUiTone.Bad);
                    }
                    break;
            }
        }

        private void FinalizeWebRtcConnected()
        {
            if (_closing || _webRtcMediaReady) return;
            _webRtcMediaReady = true;
            _webRtcAcceptedPending = false;
            StopMediaWatchdog();
            StopRingback();
            // Connecting to the PBX callback does not mean the destination has answered.
            if (_isOriginate && !_originateRemoteAnswered) ShowWebRtcRingback();
            else MarkConnected();
            if (_isOriginate) _controller.ClearOriginate();

            if (IsCallRecordingEnabled() && _webRtc != null)
            {
                _recording ??= new WebRtcRecordingSession(_webRtc, _logPrefix + " recording");
                _recording.RecordingFinalized += p => _recordingPath = p;
                _recording.Start(PhoneNumber, CallStartTime);
                _recordingPath = _recording.RecordingFilePath;
            }
        }

        private static CallEndedBy? DetectEndedBy(WebRtcEventDto dto)
        {
            string? originator = TryGetString(dto.Data, "originator");
            if (string.IsNullOrEmpty(originator)) return null;
            return originator is "local" or "LocalUser" ? CallEndedBy.LocalUser : CallEndedBy.RemoteParty;
        }

        private static string FriendlyWebRtcFailure(WebRtcEventDto dto)
        {
            string cause = dto.Cause ?? "";
            if (cause.Contains("Busy", StringComparison.OrdinalIgnoreCase)) return "Line busy";
            if (cause.Contains("Rejected", StringComparison.OrdinalIgnoreCase)) return "Call declined";
            if (cause.Contains("Unavailable", StringComparison.OrdinalIgnoreCase)) return "Subscriber unavailable";
            if (cause.Contains("Not Found", StringComparison.OrdinalIgnoreCase)) return "Number not found";
            if (cause.Contains("Canceled", StringComparison.OrdinalIgnoreCase)) return "Call cancelled";
            if (cause.Contains("Timeout", StringComparison.OrdinalIgnoreCase) || cause.Contains("No Answer", StringComparison.OrdinalIgnoreCase)) return "No answer";
            if (cause.Contains("User Denied Media", StringComparison.OrdinalIgnoreCase)) return "Microphone access denied";
            return string.IsNullOrEmpty(cause) ? "Call failed" : $"Call failed: {cause}";
        }

        private static string? TryGetString(JsonElement? data, string name)
        {
            try
            {
                if (data is { ValueKind: JsonValueKind.Object } el && el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String)
                    return v.GetString();
            }
            catch { }
            return null;
        }

        // ───────────────────────── state transitions ─────────────────────────

        private void MarkConnected()
        {
            if (_closing || _wasAnswered) return;
            CancelConnectingTimeout();
            StopRingback();
            PlatformRingtone.Stop();
            if (_ringbackStart.HasValue && !_ringbackEnd.HasValue) _ringbackEnd = DateTime.Now;
            _answerTime = DateTime.Now;
            _wasAnswered = true;
            IncomingActionPending = false;

            ShowIncomingButtons = false;
            ShowHangupButton = true;
            ShowControls = true;
            IsKeypadVisible = true;
            SetStatus("Connected", CallUiTone.Good);
            ShowConnectedLinkQuality();
            StartTickTimer(_answerTime.Value);
            AddDetail("Connected");

            _controller.OnCallStatusChanged(PhoneNumber, CallStartTime, CallStatus.Connected);
        }

        private void FailAndClose(string text, CallEndedBy endedBy)
        {
            if (_endedBy == CallEndedBy.Unknown) _endedBy = endedBy;
            Ui(() => FinishAndClose(text, CallUiTone.Bad));
        }

        private void FinishAndClose(string text, CallUiTone tone, bool immediate = false)
        {
            if (_closing) return;
            _closing = true;
            StopTickTimer();
            CancelConnectingTimeout();
            StopMediaWatchdog();
            StopRingback();
            PlatformRingtone.Stop();
            ShowLinkQuality = false;
            SetStatus(text, tone);
            IncomingActionPending = false;
            ShowIncomingButtons = false;
            ShowHangupButton = false;
            ShowControls = false;
            IsKeypadVisible = false;

            Complete();

            if (immediate) { try { CloseRequested?.Invoke(); } catch { } }
            else _ = Task.Delay(CloseDelayMs).ContinueWith(_ => Ui(() => { try { CloseRequested?.Invoke(); } catch { } }), TaskScheduler.Default);
        }

        private void Complete()
        {
            lock (_stateLock)
            {
                if (_completed) return;
                _completed = true;
            }

            if (_ringbackStart.HasValue && !_ringbackEnd.HasValue) _ringbackEnd = DateTime.Now;
            TimeSpan? duration = _wasAnswered && _answerTime.HasValue ? DateTime.Now - _answerTime.Value : null;

            // SipService does not expose the SIP Call-ID; _sipCallId stays null (matches WPF behaviour).
            _recordingPath ??= _useWebRtc ? _recording?.RecordingFilePath : _sip?.CurrentRecordingFilePath;

            var report = new CallEndedReport
            {
                PhoneNumber = PhoneNumber,
                CallTime = CallStartTime,
                RingbackStart = _ringbackStart,
                RingbackEnd = _ringbackEnd,
                AnswerTime = _answerTime,
                WasAnswered = _wasAnswered,
                EndedBy = _endedBy == CallEndedBy.Unknown && _wasAnswered ? CallEndedBy.RemoteParty : _endedBy,
                TechnicalDetails = new List<string>(_technicalDetails),
                Duration = duration,
                RecordingFilePath = _recordingPath,
                Transport = _useWebRtc ? CallTransport.WebRtc : CallTransport.Sip,
                SipCallId = _sipCallId,
                WebRtcSessionId = _webRtcSessionId,
                OutboundCallerId = _outboundCallerId,
                Slot = _request.Slot,
                IsIncoming = _request.IsIncoming,
                LeadId = _request.AmoCrmLeadId,
                BrowserLeadId = _request.AmoCrmBrowserLeadId,
            };

            try { Completed?.Invoke(report); } catch (Exception ex) { Log($"Completed handler error: {ex.Message}"); }

            // If a late recording_complete lands after the report, patch the history entry.
            if (_recording != null)
            {
                _recording.RecordingFinalized += path =>
                {
                    try
                    {
                        _controller.History.UpdateCallDetails(
                            report.PhoneNumber, report.CallTime, report.RingbackStart, report.RingbackEnd, report.AnswerTime,
                            report.WasAnswered, report.EndedBy, report.TechnicalDetails, report.Duration, path,
                            report.Transport, report.SipCallId, report.WebRtcSessionId, report.OutboundCallerId,
                            report.Slot == ConnectionSlot.Main ? CallConnectionSlot.Main : CallConnectionSlot.Secondary, null);
                        _controller.RefreshHistory();
                    }
                    catch (Exception ex) { Log($"late recording update failed: {ex.Message}"); }
                };
            }
        }

        private void SetStatus(string text, CallUiTone tone)
        {
            StatusText = text;
            StatusTone = tone;
        }

        private void OnLinkQualityChanged(CallLinkQuality quality) => Ui(() => ApplyLinkQuality(quality));

        // The dialer may be recreated while changing tabs. Keep one lookup per session.
        public Task<KommoCallContext> GetCallContextAsync() => _callContext.Value;

        private async Task<KommoCallContext> ResolveCallContextAsync()
        {
            var settings = _controller.Settings;
            if (!settings.EnableAmoCrmIntegration) return default;
            var leadId = _request.AmoCrmLeadId ?? _request.AmoCrmBrowserLeadId;
            try
            {
                bool gatewayUpload = string.Equals(settings.AmoCrmRecordingUploadSource?.Trim(),
                    "gateway", StringComparison.OrdinalIgnoreCase);
                return await KommoContactDirectory.LookupCallContextAsync(
                    PhoneNumber, gatewayUpload ? null : _controller.LocalKommo, _controller.Gateway, leadId,
                    resolveAutomaticLead: !leadId.HasValue && !settings.EnableAmoCrmLeadSelection,
                    contactFound: name => Ui(() =>
                    {
                        if (!_closing) CallerDisplay = $"{name} ({PhoneNumber})";
                    })).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log($"call context lookup failed: {ex.Message}");
                return new KommoCallContext(null, leadId, null);
            }
        }

        private void ShowConnectedLinkQuality()
        {
            CallLinkQuality? last = _useWebRtc ? _webRtc?.LastLinkQuality : _sip?.LastLinkQuality;
            if (last != null && last.Level != CallLinkQualityLevel.Unknown)
                ApplyLinkQuality(last);
            else
                ApplyLinkQuality(CallLinkQuality.Measuring());
        }

        private void ApplyLinkQuality(CallLinkQuality quality)
        {
            if (_closing || !_wasAnswered || quality == null) return;
            ShowLinkQuality = true;
            LinkQualityLevel = quality.Level switch
            {
                CallLinkQualityLevel.Excellent => "excellent",
                CallLinkQualityLevel.Good => "good",
                CallLinkQualityLevel.Fair => "fair",
                CallLinkQualityLevel.Poor => "poor",
                _ => "unknown",
            };
            LinkQualityBars = quality.Bars;
            LinkQualityLabel = quality.Level == CallLinkQualityLevel.Unknown ? "PBX · Measuring…" : $"PBX · {quality.Label}";
            LinkQualityDetail = quality.Detail;
        }

        // ───────────────────────── timers & tones ─────────────────────────

        private void ShowWebRtcRingback()
        {
            _ringbackStart ??= DateTime.Now;
            if (_tickTimer == null) StartTickTimer(_ringbackStart.Value);
            SetStatus("Calling", CallUiTone.Good);
            StartRingback();
        }

        private void StartTickTimer(DateTime start)
        {
            StopTickTimer();
            TimerText = "00:00:00";
            _tickTimer = new Timer(_ => Ui(() =>
            {
                if (!_closing && (_answerTime ?? _ringbackStart) == start)
                    TimerText = (DateTime.Now - start).ToString(@"hh\:mm\:ss");
            }), null, 1000, 1000);
        }

        private void StopTickTimer()
        {
            try { _tickTimer?.Dispose(); } catch { }
            _tickTimer = null;
        }

        private void StartConnectingTimeout(int ms)
        {
            CancelConnectingTimeout();
            var cts = new CancellationTokenSource();
            _connectingTimeoutCts = cts;
            _ = Task.Delay(ms, cts.Token).ContinueWith(t =>
            {
                if (t.IsCanceled || _wasAnswered || _closing) return;
                Log($"connecting timeout after {ms} ms");
                AddDetail("Timeout: no answer");
                _ = HangupAsync(operatorRequested: false);
                Ui(() => FinishAndClose("No answer", CallUiTone.Bad));
            }, TaskScheduler.Default);
        }

        private void CancelConnectingTimeout()
        {
            try { _connectingTimeoutCts?.Cancel(); } catch { }
            _connectingTimeoutCts = null;
        }

        private void StartMediaWatchdog()
        {
            StopMediaWatchdog();
            var cts = new CancellationTokenSource();
            _mediaWatchdogCts = cts;
            _ = Task.Delay(WebRtcMediaConnectWatchdogMs, cts.Token).ContinueWith(t =>
            {
                if (t.IsCanceled || _wasAnswered || _closing) return;
                Ui(() =>
                {
                    if (_closing || !_webRtcAcceptedPending || cts.IsCancellationRequested) return;
                    StopRingback();
                    SetStatus("Media connection failed (ICE timeout)", CallUiTone.Bad);
                });
            }, TaskScheduler.Default);
        }

        private void StopMediaWatchdog()
        {
            try { _mediaWatchdogCts?.Cancel(); } catch { }
            _mediaWatchdogCts = null;
        }

        private void StartRingback()
        {
            try
            {
                _ringback ??= TonePlayerFactory.Create?.Invoke();
                _ringback?.PlayRingbackTone();
            }
            catch (Exception ex) { Log($"ringback start failed: {ex.Message}"); }
        }

        private void StopRingback()
        {
            try { _ringback?.Stop(); } catch { }
        }

        private bool IsCallRecordingEnabled()
        {
            try { return _controller.Settings.EnableCallRecording; } catch { return false; }
        }

        // ───────────────────────── util ─────────────────────────

        private void AddDetail(string text)
        {
            lock (_technicalDetails) _technicalDetails.Add($"[{DateTime.Now:HH:mm:ss.fff}] {text}");
        }

        private void Log(string text) => AppLog.Log($"{_logPrefix} {text}");

        private static void Ui(Action action) => UiThread.BeginInvoke(action);

        public void Dispose()
        {
            StopTickTimer();
            CancelConnectingTimeout();
            StopMediaWatchdog();
            StopRingback();
            PlatformRingtone.Stop();
            try { _ringback?.Dispose(); } catch { }
            _ringback = null;
            UnhookSip();

            if (_recording != null)
            {
                // Keep the WebRTC subscription + recorder alive briefly: phone.js sends
                // recording_complete after hangup (mirrors the 10 s grace in the WPF window).
                var rec = _recording;
                _ = Task.Delay(TimeSpan.FromSeconds(10)).ContinueWith(_ =>
                {
                    UnhookWebRtc();
                    rec.Dispose();
                }, TaskScheduler.Default);
            }
            else
            {
                UnhookWebRtc();
            }
        }
    }

    public enum CallUiTone { Neutral, Good, Bad }
}
