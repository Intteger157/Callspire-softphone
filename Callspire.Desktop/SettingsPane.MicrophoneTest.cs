using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Softphone;

public partial class SettingsPane
{
    private const string MicrophoneTestHint = "Start a test and speak normally.";
    private const string NoMicrophoneSignal = "No signal detected. Check mute and input volume.";
    private const string MicrophoneSignalDetected = "Microphone signal detected.";
    private CancellationTokenSource? _microphoneTestCancellation;

    private async void MicrophoneTestButton_Click(object sender, RoutedEventArgs e)
    {
        if (_microphoneTestCancellation != null)
        {
            MicrophoneTestButton.IsEnabled = false;
            _microphoneTestCancellation.Cancel();
            return;
        }

        if (MicrophoneComboBox.SelectedItem is not AudioDeviceInfo microphone)
            return;

        if (_host.IsCallInProgress)
        {
            SetMicrophoneTestStatus("End the call before testing the microphone.");
            return;
        }

        StopRingtonePreview();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        _microphoneTestCancellation = cancellation;
        MicrophoneTestButton.Content = "Stop test";
        SetMicrophoneTestStatus("Speak into the microphone.");

        var test = new MicrophoneTest();
        var elapsed = Stopwatch.StartNew();
        var signalDetected = false;
        var result = MicrophoneTestHint;
        var isError = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        timer.Tick += (_, _) =>
        {
            if (_host.IsCallInProgress || _host.WindowState == WindowState.Minimized)
            {
                cancellation.Cancel();
                return;
            }

            var decibels = 20 * Math.Log10(Math.Max(test.ReadPeak(), 0.001f));
            var level = Math.Clamp((decibels + 60) / 60, 0, 1);
            MicrophoneLevel.Value = Math.Max(level, MicrophoneLevel.Value - 0.12);
            signalDetected |= decibels >= -45;
            if (signalDetected)
                SetMicrophoneTestStatus(MicrophoneSignalDetected);
            else if (elapsed.Elapsed >= TimeSpan.FromSeconds(4))
                SetMicrophoneTestStatus(NoMicrophoneSignal);
        };
        timer.Start();

        try
        {
            await test.ListenAsync(microphone, cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (signalDetected)
                result = MicrophoneSignalDetected;
            else if (elapsed.Elapsed >= TimeSpan.FromSeconds(4))
                result = NoMicrophoneSignal;
        }
        catch (Exception ex)
        {
            MainWindow.Log($"[SettingsPane] Microphone test failed: {ex.GetBaseException().Message}");
            result = ex.GetBaseException().HResult == unchecked((int)0x80070005)
                ? "Microphone access denied. Check Windows privacy settings."
                : "Couldn’t open the microphone. Check its connection or select another device.";
            isError = true;
        }
        finally
        {
            timer.Stop();
            _microphoneTestCancellation = null;
            MicrophoneLevel.Value = 0;
            MicrophoneTestButton.Content = "Test microphone";
            UpdateMicrophoneTestAvailability();
            if (AudioSettingsView.IsVisible && ReferenceEquals(MicrophoneComboBox.SelectedItem, microphone))
                SetMicrophoneTestStatus(result, isError);
            else
                SetMicrophoneTestStatus(MicrophoneTestHint);
        }
    }

    private void AudioSettingsView_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false)
            _microphoneTestCancellation?.Cancel();
    }

    private void UpdateMicrophoneTestAvailability()
    {
        MicrophoneTestButton.IsEnabled = !_loadingAudioDevices &&
            _microphoneTestCancellation?.IsCancellationRequested != true && MicrophoneComboBox.SelectedItem is AudioDeviceInfo;
    }

    private void SetMicrophoneTestStatus(string message, bool isError = false)
    {
        if (MicrophoneTestStatus.Text == message)
            return;

        MicrophoneTestStatus.SetResourceReference(TextBlock.ForegroundProperty,
            isError ? "ConnectionAttentionBrush" : "TextSecondaryBrush");
        MicrophoneTestStatus.Text = message;
        UIElementAutomationPeer.FromElement(MicrophoneTestStatus)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
