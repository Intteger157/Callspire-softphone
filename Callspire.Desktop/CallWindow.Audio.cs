#if WINDOWS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Softphone
{
    public partial class CallWindow
    {
        private sealed record AudioChoice(string Name, object Device, bool Selected);
        private Task<(AudioChoice[] Microphones, AudioChoice[] Speakers)>? _callAudioLoad;
        private Task<bool>? _callAudioSwitch;
        private int _callAudioOpenVersion;
        private bool _updatingCallAudio;

        private async Task ToggleInlineAudioAsync()
        {
            if (CallAudioPopup.IsOpen)
            {
                CallAudioPopup.IsOpen = false;
                return;
            }
            if (IsClosing()) return;

            var version = ++_callAudioOpenVersion;
            CallAudioChoices.Visibility = Visibility.Collapsed;
            SetCallAudioStatus("Loading audio devices…");
            CallAudioPopup.IsOpen = true;
            CallAudioPanel.Focus();

            if (_callAudioSwitch is { } pendingSwitch)
                await pendingSwitch;
            if (!IsCallAudioOpen(version)) return;

            var load = _callAudioLoad ??= LoadInlineAudioDevicesAsync();
            try
            {
                var (microphones, speakers) = await load;
                if (!IsCallAudioOpen(version)) return;

                _updatingCallAudio = true;
                CallAudioMicrophones.ItemsSource = microphones;
                CallAudioMicrophones.SelectedItem = microphones.FirstOrDefault(choice => choice.Selected);
                CallAudioNoMicrophones.Visibility = microphones.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                CallAudioSpeakers.ItemsSource = speakers;
                CallAudioSpeakers.SelectedItem = speakers.FirstOrDefault(choice => choice.Selected);
                CallAudioNoSpeakers.Visibility = speakers.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                CallAudioChoices.IsEnabled = true;
                CallAudioChoices.Visibility = Visibility.Visible;
                SetCallAudioStatus(_useWebRtc ? "" : "Changes apply on the next SIP call.");
            }
            catch (Exception ex)
            {
                MainWindow.Log($"[CallWindow] Could not load audio devices: {ex.Message}");
                if (IsCallAudioOpen(version))
                    SetCallAudioStatus("Couldn’t load audio devices.", isError: true);
            }
            finally
            {
                if (ReferenceEquals(_callAudioLoad, load))
                    _callAudioLoad = null;
                _updatingCallAudio = false;
            }
        }

        private async Task<(AudioChoice[] Microphones, AudioChoice[] Speakers)> LoadInlineAudioDevicesAsync()
        {
            if (_useWebRtc)
            {
                var devices = await (_webRtcService ?? WebRtcService.Main).EnumerateAudioDevicesAsync();
                return (WebRtcChoices(devices, "audioinput"), WebRtcChoices(devices, "audiooutput"));
            }

            return await Task.Run(() =>
            {
                var settings = AppDataHelper.LoadSettingsOrNew();
                return (SipChoices(AudioDeviceHelper.GetMicrophones(), settings.MicrophoneDeviceGuid, settings.MicrophoneDeviceNumber),
                    SipChoices(AudioDeviceHelper.GetSpeakers(), settings.SpeakerDeviceGuid, settings.SpeakerDeviceNumber));
            });
        }

        private static AudioChoice[] WebRtcChoices(IEnumerable<WebRtcAudioDevice> devices, string kind) =>
            devices.Where(device => device.Kind == kind && !string.IsNullOrEmpty(device.DeviceId))
                .Select(device => new AudioChoice(device.Label, device, device.IsCurrent))
                .ToArray();

        private static AudioChoice[] SipChoices(List<AudioDeviceInfo> devices, string? savedGuid, int? savedNumber)
        {
            if (devices.Count == 0) return Array.Empty<AudioChoice>();

            var selected = devices.FirstOrDefault(device => device.Guid == savedGuid && device.DeviceNumber == savedNumber)
                ?? devices.FirstOrDefault(device => device.Guid == savedGuid)
                ?? devices.FirstOrDefault(device => device.DeviceNumber == savedNumber);
            var systemDefault = new AudioDeviceInfo { Name = "System default", DeviceNumber = -1 };
            devices.Insert(0, systemDefault);
            return devices.Select(device => new AudioChoice(device.Name, device, device == (selected ?? systemDefault))).ToArray();
        }

        private async void CallAudioDevice_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingCallAudio || _callAudioSwitch != null || !CallAudioPopup.IsOpen || IsClosing() ||
                sender is not ListBox { SelectedItem: AudioChoice choice } list)
                return;

            var previous = e.RemovedItems.OfType<AudioChoice>().FirstOrDefault();
            var version = _callAudioOpenVersion;
            bool switched = false;
            try
            {
                if (choice.Device is WebRtcAudioDevice device)
                {
                    CallAudioChoices.IsEnabled = false;
                    SetCallAudioStatus("Switching audio device…");
                    bool microphone = list == CallAudioMicrophones;
                    _callAudioSwitch = (_webRtcService ?? WebRtcService.Main).SwitchAudioDeviceAsync(
                        microphone ? device.DeviceId : null, microphone ? null : device.DeviceId);
                    switched = await _callAudioSwitch;
                }
                else if (_sipService is { } sip)
                {
                    SaveSipAudioChoices(sip);
                    switched = true;
                }
            }
            catch (Exception ex)
            {
                MainWindow.Log($"[CallWindow] Could not switch audio devices: {ex.Message}");
            }
            finally
            {
                _callAudioSwitch = null;
                if (IsCallAudioOpen(version))
                {
                    CallAudioChoices.IsEnabled = true;
                    if (!switched)
                    {
                        _updatingCallAudio = true;
                        list.SelectedItem = previous;
                        _updatingCallAudio = false;
                        SetCallAudioStatus(_useWebRtc ? "Couldn’t switch audio devices. Try again."
                            : "Couldn’t save audio devices. Try again.", isError: true);
                    }
                    else
                    {
                        SetCallAudioStatus(_useWebRtc ? "" : "Changes apply on the next SIP call.");
                    }
                }
            }
        }

        private void SaveSipAudioChoices(SipService sip)
        {
            var microphone = (CallAudioMicrophones.SelectedItem as AudioChoice)?.Device as AudioDeviceInfo;
            var speaker = (CallAudioSpeakers.SelectedItem as AudioChoice)?.Device as AudioDeviceInfo;
            int? microphoneNumber = null;
            int? speakerNumber = null;
            AppDataHelper.UpdateSettings(settings =>
            {
                if (microphone != null)
                {
                    settings.MicrophoneDeviceGuid = microphone.DeviceNumber >= 0 ? microphone.Guid : null;
                    settings.MicrophoneDeviceNumber = microphone.DeviceNumber >= 0 ? microphone.DeviceNumber : null;
                }
                if (speaker != null)
                {
                    settings.SpeakerDeviceGuid = speaker.DeviceNumber >= 0 ? speaker.Guid : null;
                    settings.SpeakerDeviceNumber = speaker.DeviceNumber >= 0 ? speaker.DeviceNumber : null;
                }
                microphoneNumber = settings.MicrophoneDeviceNumber;
                speakerNumber = settings.SpeakerDeviceNumber;
            });
            sip.ChangeAudioDevices(microphoneNumber, speakerNumber);
        }

        private bool IsCallAudioOpen(int version) =>
            CallAudioPopup.IsOpen && !IsClosing() && version == _callAudioOpenVersion;

        private void SetCallAudioStatus(string status, bool isError = false)
        {
            CallAudioStatus.Text = status;
            CallAudioStatus.Visibility = status.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            CallAudioStatus.SetResourceReference(TextBlock.ForegroundProperty,
                isError ? "ConnectionAttentionBrush" : "TextSecondaryBrush");
        }

        private void CallAudioPanel_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            CallAudioPopup.IsOpen = false;
            SpeakerButton.Focus();
            e.Handled = true;
        }
    }
}
#endif
