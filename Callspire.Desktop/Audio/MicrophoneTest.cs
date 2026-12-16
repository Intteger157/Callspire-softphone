using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Softphone;

internal sealed class MicrophoneTest
{
    private readonly object _levelLock = new();
    private float _peak;

    public float ReadPeak()
    {
        lock (_levelLock)
        {
            float peak = _peak;
            _peak = 0;
            return peak;
        }
    }

    public Task ListenAsync(AudioDeviceInfo microphone, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = GetCaptureDevice(enumerator, microphone);
            using var capture = new WasapiCapture(device, useEventSync: true, audioBufferMillisecondsLength: 50);

            var mixFormat = capture.WaveFormat;
            if (mixFormat.Encoding != WaveFormatEncoding.IeeeFloat || mixFormat.BitsPerSample != 32)
                capture.WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(mixFormat.SampleRate, mixFormat.Channels);
            capture.DataAvailable += OnDataAvailable;

            var stopped = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
            capture.RecordingStopped += (_, e) => stopped.TrySetResult(e.Exception);
            cancellationToken.ThrowIfCancellationRequested();
            capture.StartRecording();

            var error = await stopped.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException("The microphone stopped capturing.", error);
        }, cancellationToken);

    private static MMDevice GetCaptureDevice(MMDeviceEnumerator enumerator, AudioDeviceInfo microphone)
    {
        if (microphone.DeviceNumber < 0)
        {
            var role = enumerator.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Communications)
                ? Role.Communications : Role.Multimedia;
            return enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, role);
        }

        if (microphone.CaptureEndpointId == null)
            throw new InvalidOperationException("The selected microphone is unavailable.");

        return enumerator.GetDevice(microphone.CaptureEndpointId);
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        float peak = 0;
        foreach (float sample in MemoryMarshal.Cast<byte, float>(e.Buffer.AsSpan(0, e.BytesRecorded)))
        {
            if (float.IsFinite(sample))
                peak = Math.Max(peak, Math.Abs(sample));
        }

        lock (_levelLock)
            _peak = Math.Max(_peak, peak);
    }
}
