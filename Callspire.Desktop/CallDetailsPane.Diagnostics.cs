#if WINDOWS
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;

namespace Softphone
{
    public partial class CallDetailsPane
    {
        private const string SavedMetric = @"(?<metric>RTT [0-9]{1,4} ms|jitter [0-9]{1,4} ms|loss [0-9]{1,3}(?:[.,][0-9])?%)";
        private static readonly Regex SavedQuality = new(
            @"\ACall media quality: (?<quality>Poor|Fair|Good|Excellent) \| " + SavedMetric + "(?: · " + SavedMetric + @"){0,2}\z");
        private static readonly Regex SavedCodec = new(@"\ACall audio codec: (PCMU|PCMA|G\.722|G\.729|Opus)\z");
        private const string NoMediaMetrics = "No media metrics were saved for this call.";
        private const string NoQualitySample = "No link quality sample was saved.";

        private sealed record DiagnosticField(string Label, string Value);

        private (List<DiagnosticField> Call, List<DiagnosticField> Media, string? MediaNote) BuildDiagnosticFields()
        {
            var call = _callItem;
            string line = call.ConnectionSlot switch
            {
                CallConnectionSlot.Main => "Main",
                CallConnectionSlot.Secondary => "Secondary",
                _ => "Not recorded"
            };
            var callFields = new List<DiagnosticField>
            {
                new("Result", call.Status == CallStatus.Failed ? "Failed" : CallStatusPresentation.FormatSummary(call)),
                new("Transport", call.Transport == CallTransport.WebRtc ? "WebRTC" : "SIP"),
                new("Line", line),
                new("Direction", call.IsIncoming ? "Incoming" : "Outgoing")
            };

            if (call.AnswerTime is DateTime answer && answer >= call.CallTime)
                callFields.Add(new("Time to answer", FormatDiagnosticInterval(answer - call.CallTime)));
            if (call.RingbackStartTime is DateTime ringStart &&
                (call.RingbackEndTime ?? call.AnswerTime) is DateTime ringEnd && ringEnd >= ringStart)
                callFields.Add(new("Ringing time", FormatDiagnosticInterval(ringEnd - ringStart)));
            if ((call.WasAnswered || call.AnswerTime.HasValue) && call.Duration is TimeSpan talkTime && talkTime >= TimeSpan.Zero)
                callFields.Add(new("Talk time", FormatDuration(talkTime)));

            var details = call.TechnicalDetails ?? new List<string>();
            var quality = details.Select(line => SavedQuality.Match(line ?? "")).LastOrDefault(match => match.Success);
            var codec = details.Select(line => SavedCodec.Match(line ?? "")).LastOrDefault(match => match.Success)?.Groups[1].Value;
            var mediaFields = new List<DiagnosticField>();
            if (codec != null)
                mediaFields.Add(new("Audio codec", codec));
            if (quality != null)
            {
                mediaFields.Add(new("Last link sample", quality.Groups["quality"].Value));
                foreach (Capture metric in quality.Groups["metric"].Captures)
                {
                    int space = metric.Value.IndexOf(' ');
                    string label = metric.Value[..space] switch
                    {
                        "RTT" => "Round-trip time",
                        "jitter" => "Jitter",
                        _ => "Packet loss"
                    };
                    mediaFields.Add(new(label, metric.Value[(space + 1)..].Replace(',', '.')));
                }
            }
            if (call.InboundRtpPackets >= 0)
                mediaFields.Add(new("Inbound RTP packets", call.InboundRtpPackets.ToString("N0", CultureInfo.InvariantCulture)));

            return (callFields, mediaFields, quality != null ? null : mediaFields.Count == 0 ? NoMediaMetrics : NoQualitySample);
        }

        private static string FormatDiagnosticInterval(TimeSpan interval) => interval.TotalMinutes >= 1
            ? FormatDuration(interval) : interval.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture) + " s";

        private void RefreshDiagnostics()
        {
            var (call, media, note) = BuildDiagnosticFields();
            if (DiagnosticCallRows.ItemsSource is not IEnumerable<DiagnosticField> previousCall || !previousCall.SequenceEqual(call))
                DiagnosticCallRows.ItemsSource = call;
            if (DiagnosticMediaRows.ItemsSource is not IEnumerable<DiagnosticField> previousMedia || !previousMedia.SequenceEqual(media))
                DiagnosticMediaRows.ItemsSource = media;
            DiagnosticMediaNote.Text = note ?? "";
            DiagnosticMediaNote.Visibility = note == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private void Diagnostics_Expanded(object sender, RoutedEventArgs e) => RefreshDiagnostics();

        private string BuildDiagnosticSummary()
        {
            var (call, media, note) = BuildDiagnosticFields();
            var report = new List<string> { "Call diagnostics" };
            report.AddRange(call.Select(field => $"{field.Label}: {field.Value}"));
            report.Add("");
            report.Add("PBX media");
            report.AddRange(media.Select(field => $"{field.Label}: {field.Value}"));
            if (note != null)
                report.Add(note);
            return string.Join(Environment.NewLine, report);
        }

        private void CopyDiagnostics_Click(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(BuildDiagnosticSummary()); }
            catch (Exception ex) { MainWindow.Log($"[CallDetails] Copy diagnostics failed: {ex.Message}"); }
        }
    }
}
#endif
