#if WINDOWS
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Threading;
using FluentIcons.Common;
using NAudio.Wave;

namespace Softphone
{
    public partial class CallDetailsPane
    {
        private static readonly double[] PlaybackRates = { 1, 1.25, 1.5, 2, 0.75 };
        // Streamed media has no sample data available to the player. These bars form its seek scale.
        private static readonly byte[] SeekScaleHeights =
        {
            4, 8, 6, 12, 9, 21, 14, 8, 5, 10, 7, 16, 23, 18,
            11, 6, 14, 10, 7, 15, 20, 13, 9, 17, 12, 6, 11, 15,
            23, 16, 9, 13, 6, 10, 15, 22, 18, 12, 7, 11, 9, 16,
            21, 14, 8, 12, 6, 10, 17, 13, 20, 15
        };
        private DispatcherTimer? _playbackTimer;
        private bool _mediaReady;
        private bool _playing;
        private bool _updatingPlayback;
        private int _rateIndex;
        private double[]? _waveform;
        private string? _convertedRecording;
        private PbxRecordingPlayback? _pbxPlayback;

        private void ConfigureRecording()
        {
            bool canSearchPbx = _host.GetMikoPbxCdrService() != null
                && !string.IsNullOrWhiteSpace(_host.GetPbxCdrExtensionForCall(_callItem))
                && _callItem.Status is not (CallStatus.Calling or CallStatus.Connected);
            bool localFile = IsUsableRecordingFile(_callItem.RecordingFilePath) ||
                IsUsableRecordingFile(CallWindowHelpers.ResolveLocalClientRecordingPath(_callItem));
            PlayRecordingButton.IsEnabled = canSearchPbx || localFile;
            WaveformTrack.Visibility = PlayRecordingButton.IsEnabled ? Visibility.Visible : Visibility.Hidden;
            ShowRecordingMessage(canSearchPbx ? "Play to stream the recording from the PBX."
                : localFile ? "Local recording available." : "No recording available.");
        }

        private async void PlayRecording_Click(object sender, RoutedEventArgs e)
        {
            if (_disposed || _recordingLoading)
                return;
            if (_mediaReady)
            {
                if (_playing)
                {
                    RecordingMedia.Pause();
                    SetPlaying(false);
                }
                else
                {
                    RecordingMedia.Play();
                    SetPlaying(true);
                }
                return;
            }

            await OpenRecordingAsync(tryPbx: true);
        }

        private async Task OpenRecordingAsync(bool tryPbx)
        {
            _recordingRequested = true;
            _recordingLoading = true;
            _waveform = null;
            DrawWaveform();
            PlaybackPosition.Value = 0;
            UpdateWaveformProgress();
            PlaybackTime.Text = "0:00";
            RecordingDuration.Text = "—";
            PlayRecordingButton.IsEnabled = false;
            ShowRecordingMessage("Loading recording…");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                bool gatewayFailed = false;
                if (tryPbx && _callItem.Status is not (CallStatus.Calling or CallStatus.Connected))
                {
                    try
                    {
                        var (gateway, linkedId) = await _host.FindPbxRecordingForPlaybackAsync(_callItem, timeout.Token);
                        if (!_disposed && gateway != null && linkedId != null)
                        {
                            var playback = await PbxRecordingPlayback.OpenAsync(gateway, linkedId, timeout.Token);
                            if (_disposed)
                            {
                                playback?.Dispose();
                                return;
                            }
                            if (playback != null)
                            {
                                _pbxPlayback = playback;
                                RecordingSource.Text = "PBX recording";
                                RecordingMedia.Source = playback.Uri;
                                RecordingMedia.Play();
                                return;
                            }
                        }
                    }
                    catch (OperationCanceledException) when (!_disposed) { }
                    catch (System.Net.Http.HttpRequestException ex)
                    {
                        gatewayFailed = true;
                        MainWindow.Log($"[CallDetails playback] Gateway rejected playback: {ex.StatusCode}");
                    }
                }

                if (_disposed)
                    return;
                string? path = FindLocalPlaybackPath();
                if (path == null)
                {
                    ShowRecordingMessage(timeout.IsCancellationRequested
                        ? "PBX Gateway did not respond. Press play to try again."
                        : gatewayFailed ? "Could not open the PBX recording. Press play to try again."
                        : "No recording found. Press play to check again.");
                    _recordingLoading = false;
                    PlayRecordingButton.IsEnabled = true;
                    return;
                }

                RecordingSource.Text = CallWindowHelpers.IsPbxDownloadedRecordingPath(path) ? "PBX recording" : "Local recording";
                string playbackPath = path;
                if (Path.GetExtension(playbackPath).ToLowerInvariant() is ".webm" or ".ogg" && FfmpegHelper.FindFfmpegPath() is string ffmpeg)
                {
                    string converted = Path.Combine(Path.GetTempPath(), $"callspire-play-{Guid.NewGuid():N}.wav");
                    bool ready = await FfmpegHelper.ConvertAsync(ffmpeg, $"-nostdin -y -i \"{path}\" -vn -acodec pcm_s16le \"{converted}\"",
                        converted, "[CallDetails playback]", path);
                    if (_disposed || !ready)
                        DeleteConvertedRecording(converted);
                    else
                    {
                        _convertedRecording = converted;
                        playbackPath = converted;
                    }
                }
                if (_disposed)
                    return;

                var source = new Uri(Path.GetFullPath(playbackPath));
                RecordingMedia.Source = source;
                RecordingMedia.Play();
                _ = LoadWaveformAsync(source, _lifetime.Token);
            }
            catch (OperationCanceledException) when (_disposed) { }
            catch (Exception ex)
            {
                MainWindow.Log($"[CallDetails] Playback could not start: {ex.Message}");
                if (!_disposed)
                    ShowMediaError();
            }
        }

        private string? FindLocalPlaybackPath()
        {
            var path = CallWindowHelpers.ResolveLocalClientRecordingPath(_callItem);
            if (IsUsableRecordingFile(path))
                return path;
            return IsUsableRecordingFile(_callItem.RecordingFilePath) ? _callItem.RecordingFilePath : null;
        }

        private void RecordingMedia_Opened(object sender, RoutedEventArgs e)
        {
            if (_disposed || !_recordingLoading)
                return;
            _recordingLoading = false;
            _mediaReady = true;
            PlayRecordingButton.IsEnabled = true;
            PlaybackSpeed.IsEnabled = true;
            RecordingMedia.SpeedRatio = PlaybackRates[_rateIndex];
            PlaybackPosition.Maximum = RecordingMedia.NaturalDuration.HasTimeSpan
                ? Math.Max(0.01, RecordingMedia.NaturalDuration.TimeSpan.TotalSeconds) : 1;
            PlaybackPosition.IsEnabled = RecordingMedia.NaturalDuration.HasTimeSpan;
            RecordingDuration.Text = RecordingMedia.NaturalDuration.HasTimeSpan
                ? FormatDuration(RecordingMedia.NaturalDuration.TimeSpan) : "—";
            ShowRecordingMessage(null);
            SetPlaying(true);
        }

        private void RecordingMedia_Ended(object sender, RoutedEventArgs e)
        {
            if (!_mediaReady || _disposed)
                return;
            RecordingMedia.Pause();
            RecordingMedia.Position = TimeSpan.Zero;
            SetPlaying(false);
            UpdatePlaybackPosition();
        }

        private async void RecordingMedia_Failed(object sender, ExceptionRoutedEventArgs e)
        {
            if (_disposed)
                return;
            MainWindow.Log($"[CallDetails] Media playback failed: {e.ErrorException.Message}");
            bool tryLocal = _pbxPlayback != null && FindLocalPlaybackPath() != null;
            ShowMediaError();
            if (tryLocal)
                await OpenRecordingAsync(tryPbx: false);
        }

        private void ShowMediaError()
        {
            _recordingLoading = false;
            _mediaReady = false;
            SetPlaying(false);
            RecordingMedia.Close();
            RecordingMedia.Source = null;
            _pbxPlayback?.Dispose();
            _pbxPlayback = null;
            DeleteConvertedRecording(_convertedRecording);
            _convertedRecording = null;
            PlaybackPosition.IsEnabled = false;
            PlaybackPosition.Value = 0;
            PlaybackTime.Text = "0:00";
            RecordingDuration.Text = "—";
            UpdateWaveformProgress();
            PlaybackSpeed.IsEnabled = false;
            PlayRecordingButton.IsEnabled = true;
            ShowRecordingMessage("This recording could not be played. Press play to try again.");
        }

        private void SetPlaying(bool playing)
        {
            _playing = playing;
            PlayIcon.Symbol = playing ? Symbol.Pause : Symbol.Play;
            PlayRecordingButton.ToolTip = playing ? "Pause recording" : "Play recording";
            AutomationProperties.SetName(PlayRecordingButton, (string)PlayRecordingButton.ToolTip);
            if (!playing)
            {
                _playbackTimer?.Stop();
                return;
            }

            _playbackTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Background,
                (_, _) => UpdatePlaybackPosition(), Dispatcher);
            _playbackTimer.Start();
        }

        private void UpdatePlaybackPosition()
        {
            if (!_mediaReady)
                return;
            _updatingPlayback = true;
            PlaybackPosition.Value = RecordingMedia.Position.TotalSeconds;
            PlaybackTime.Text = FormatDuration(RecordingMedia.Position);
            _updatingPlayback = false;
        }

        private void PlaybackPosition_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_mediaReady)
                return;
            if (!_updatingPlayback)
            {
                RecordingMedia.Position = TimeSpan.FromSeconds(e.NewValue);
                PlaybackTime.Text = FormatDuration(RecordingMedia.Position);
            }
            UpdateWaveformProgress();
        }

        private void PlaybackSpeed_Click(object sender, RoutedEventArgs e)
        {
            _rateIndex = (_rateIndex + 1) % PlaybackRates.Length;
            RecordingMedia.SpeedRatio = PlaybackRates[_rateIndex];
            PlaybackSpeed.Content = $"{RecordingMedia.SpeedRatio:0.##}×";
            AutomationProperties.SetName(PlaybackSpeed, $"Playback speed {PlaybackSpeed.Content}");
        }

        private void ShowRecordingMessage(string? text)
        {
            RecordingMessage.Text = text ?? "";
            RecordingMessage.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private async Task LoadWaveformAsync(Uri source, CancellationToken token)
        {
            try
            {
                var peaks = await Task.Run(() => ReadWaveform(source.LocalPath, token), token);
                if (_disposed || RecordingMedia.Source != source)
                    return;
                _waveform = peaks;
                DrawWaveform();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { MainWindow.Log($"[CallDetails] Waveform unavailable: {ex.Message}"); }
        }

        private static double[] ReadWaveform(string path, CancellationToken token)
        {
            using var reader = new AudioFileReader(path);
            var peaks = new double[SeekScaleHeights.Length];
            var samples = new float[8192];
            long total = Math.Max(1, reader.Length / sizeof(float));
            long position = 0;
            int read;
            while ((read = reader.Read(samples, 0, samples.Length)) > 0)
            {
                token.ThrowIfCancellationRequested();
                for (int i = 0; i < read; i++, position++)
                {
                    int bucket = (int)Math.Min(peaks.Length - 1, position * peaks.Length / total);
                    peaks[bucket] = Math.Max(peaks[bucket], Math.Abs(samples[i]));
                }
            }
            return peaks;
        }

        private void WaveformTrack_SizeChanged(object sender, SizeChangedEventArgs e) => DrawWaveform();

        private void DrawWaveform()
        {
            double width = WaveformTrack.ActualWidth;
            if (width <= 0)
                return;

            double center = WaveformTrack.ActualHeight / 2;
            int count = Math.Clamp((int)(width / 5), 1, SeekScaleHeights.Length);
            double step = width / count;
            double barWidth = Math.Min(3, step * 0.58);
            var bars = new GeometryGroup();
            var peaks = _waveform;
            double peakScale = peaks == null ? 1 : Math.Max(0.02, peaks.Max());
            for (int i = 0; i < count; i++)
            {
                int first = i * SeekScaleHeights.Length / count;
                int end = (i + 1) * SeekScaleHeights.Length / count;
                double height = SeekScaleHeights[first];
                if (peaks != null)
                {
                    double peak = 0;
                    for (int j = first; j < end; j++)
                        peak = Math.Max(peak, peaks[j]);
                    height = 4 + 19 * Math.Sqrt(Math.Clamp(peak / peakScale, 0, 1));
                }
                var bounds = new Rect(i * step + (step - barWidth) / 2, center - height / 2, barWidth, height);
                bars.Children.Add(new RectangleGeometry(bounds, barWidth / 2, barWidth / 2));
            }
            bars.Freeze();
            WaveformBars.Data = bars;
            UpdateWaveformProgress();
        }

        private void UpdateWaveformProgress()
        {
            double fraction = PlaybackPosition.Value / PlaybackPosition.Maximum;
            PlayedWaveformClip.Rect = new Rect(0, 0, WaveformTrack.ActualWidth * fraction, WaveformTrack.ActualHeight);
        }

        private static void DeleteConvertedRecording(string? path)
        {
            if (path == null)
                return;
            try { File.Delete(path); } catch (IOException) { }
        }

        private void DisposeRecording()
        {
            _playbackTimer?.Stop();
            RecordingMedia.Close();
            RecordingMedia.Source = null;
            _pbxPlayback?.Dispose();
            _pbxPlayback = null;
            DeleteConvertedRecording(_convertedRecording);
        }
    }
}
#endif
