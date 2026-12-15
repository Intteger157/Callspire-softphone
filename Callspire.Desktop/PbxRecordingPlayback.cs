#if WINDOWS
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Softphone
{
    // WPF's HTTP media reader cannot supply the Gateway authorization header.
    // This address is valid only on loopback and for the selected recording.
    internal sealed class PbxRecordingPlayback : IDisposable
    {
        private readonly MikoPbxCdrService _gateway;
        private readonly string _linkedId;
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly string _route;
        private bool _disposed;

        private PbxRecordingPlayback(MikoPbxCdrService gateway, string linkedId, string extension)
        {
            _gateway = gateway;
            _linkedId = linkedId;
            _route = $"/{Guid.NewGuid():N}{extension}";
            _listener.Start(4);
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Uri = new Uri($"http://127.0.0.1:{port}{_route}");
            _ = AcceptClientsAsync(_stop.Token);
        }

        public Uri Uri { get; }

        public static async Task<PbxRecordingPlayback?> OpenAsync(
            MikoPbxCdrService gateway, string linkedId, CancellationToken token)
        {
            using var response = await gateway.OpenRecordingStreamAsync(linkedId, new RangeHeaderValue(0, 0), token)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;
            response.EnsureSuccessStatusCode();

            var disposition = response.Content.Headers.ContentDisposition;
            var suffix = Path.GetExtension((disposition?.FileNameStar ?? disposition?.FileName)?.Trim('"'))?.ToLowerInvariant();
            string extension = (suffix, response.Content.Headers.ContentType?.MediaType) switch
            {
                (".wav", _) or (_, "audio/wav" or "audio/x-wav") => ".wav",
                (".m4a", _) or (_, "audio/mp4") => ".m4a",
                (".webm", _) or (_, "audio/webm" or "video/webm") => ".webm",
                (".ogg", _) or (_, "audio/ogg") => ".ogg",
                _ => ".mp3"
            };
            token.ThrowIfCancellationRequested();
            return new PbxRecordingPlayback(gateway, linkedId, extension);
        }

        private async Task AcceptClientsAsync(CancellationToken token)
        {
            var slots = new SemaphoreSlim(4);
            try
            {
                while (!token.IsCancellationRequested)
                {
                    var client = await _listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                    if (!slots.Wait(0))
                    {
                        client.Dispose();
                        continue;
                    }
                    _ = ServeClientAsync(client, slots, token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (SocketException) when (token.IsCancellationRequested) { }
            catch (ObjectDisposedException) when (token.IsCancellationRequested) { }
        }

        private async Task ServeClientAsync(TcpClient client, SemaphoreSlim slots, CancellationToken token)
        {
            using var socket = client;
            try
            {
                using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                headerTimeout.CancelAfter(TimeSpan.FromSeconds(15));
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                string[]? request = (await reader.ReadLineAsync(headerTimeout.Token).ConfigureAwait(false))?.Split(' ');
                if (request is not { Length: 3 } || request[0] is not ("GET" or "HEAD") || request[1] != _route)
                {
                    await WriteHeadersAsync(stream, "404 Not Found", "Content-Length: 0\r\n", token).ConfigureAwait(false);
                    return;
                }

                RangeHeaderValue? range = null;
                for (int i = 0; i < 32; i++)
                {
                    var header = await reader.ReadLineAsync(headerTimeout.Token).ConfigureAwait(false);
                    if (header == "")
                        break;
                    if (header == null || header.Length > 4096 || i == 31)
                        return;
                    if (header.StartsWith("Range:", StringComparison.OrdinalIgnoreCase) &&
                        (!RangeHeaderValue.TryParse(header[6..], out range) || range.Unit != "bytes" || range.Ranges.Count != 1))
                    {
                        await WriteHeadersAsync(stream, "400 Bad Request", "Content-Length: 0\r\n", token).ConfigureAwait(false);
                        return;
                    }
                }

                using var response = await _gateway.OpenRecordingStreamAsync(_linkedId, range, headerTimeout.Token)
                    .ConfigureAwait(false);
                await RelayResponseAsync(response, stream, range, request[0] == "HEAD", token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or HttpRequestException)
            {
                if (!token.IsCancellationRequested && ex is HttpRequestException httpError)
                    MainWindow.Log($"[CallDetails playback] Gateway stream interrupted: {httpError.HttpRequestError}");
            }
            finally
            {
                slots.Release();
            }
        }

        private async Task RelayResponseAsync(HttpResponseMessage response, NetworkStream target,
            RangeHeaderValue? range, bool head, CancellationToken token)
        {
            var headers = response.Content.Headers;
            if (!response.IsSuccessStatusCode)
            {
                string error = response.StatusCode switch
                {
                    HttpStatusCode.NotFound => "404 Not Found",
                    HttpStatusCode.RequestedRangeNotSatisfiable => "416 Range Not Satisfiable",
                    _ => "502 Bad Gateway"
                };
                string length = headers.ContentRange is {} contentRange ? $"Content-Range: {contentRange}\r\n" : "";
                await WriteHeadersAsync(target, error, length + "Content-Length: 0\r\n", token).ConfigureAwait(false);
                return;
            }

            long skip = 0;
            long? count = headers.ContentLength;
            string status = response.StatusCode == HttpStatusCode.PartialContent ? "206 Partial Content" : "200 OK";
            string? rangeDescription = headers.ContentRange?.ToString();
            if (response.StatusCode == HttpStatusCode.OK && range != null && count is long total)
            {
                // Older Gateway deployments can return 200 even when the player asks for a range.
                var item = range.Ranges.Single();
                skip = item.From ?? Math.Max(0, total - item.To.GetValueOrDefault());
                long end = item.From.HasValue ? Math.Min(item.To ?? total - 1, total - 1) : total - 1;
                if (skip > end)
                {
                    await WriteHeadersAsync(target, "416 Range Not Satisfiable",
                        $"Content-Range: bytes */{total}\r\nContent-Length: 0\r\n", token).ConfigureAwait(false);
                    return;
                }
                count = end - skip + 1;
                status = "206 Partial Content";
                rangeDescription = $"bytes {skip}-{end}/{total}";
            }

            string contentType = headers.ContentType?.MediaType ?? "application/octet-stream";
            if (contentType == "application/octet-stream")
            {
                contentType = Path.GetExtension(_route) switch
                {
                    ".wav" => "audio/wav",
                    ".m4a" => "audio/mp4",
                    ".webm" => "audio/webm",
                    ".ogg" => "audio/ogg",
                    _ => "audio/mpeg"
                };
            }
            var outputHeaders = new StringBuilder($"Content-Type: {contentType}\r\n");
            if (rangeDescription != null || count.HasValue)
                outputHeaders.Append("Accept-Ranges: bytes\r\n");
            if (rangeDescription != null)
                outputHeaders.Append($"Content-Range: {rangeDescription}\r\n");
            if (count.HasValue)
                outputHeaders.Append($"Content-Length: {count.Value}\r\n");
            await WriteHeadersAsync(target, status, outputHeaders.ToString(), token).ConfigureAwait(false);
            if (head)
                return;

            await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var buffer = new byte[64 * 1024];
            while (skip > 0)
            {
                int read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(skip, buffer.Length)), token).ConfigureAwait(false);
                if (read == 0)
                    return;
                skip -= read;
            }
            long remaining = count ?? long.MaxValue;
            while (remaining > 0)
            {
                int read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length)), token).ConfigureAwait(false);
                if (read == 0)
                    break;
                await target.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                remaining -= read;
            }
        }

        private static ValueTask WriteHeadersAsync(NetworkStream stream, string status, string headers, CancellationToken token) =>
            stream.WriteAsync(Encoding.ASCII.GetBytes(
                $"HTTP/1.1 {status}\r\nConnection: close\r\nCache-Control: no-store\r\n{headers}\r\n"), token);

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _stop.Cancel();
            _listener.Stop();
            _stop.Dispose();
        }
    }
}
#endif
