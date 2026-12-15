using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace Softphone
{
    /// <summary>Checks and downloads desktop updates from the Callspire GitHub Releases repository.</summary>
    public static class GitHubUpdateService
    {
        public const string DefaultRepositorySlug = "Intteger157/Callspire-softphone";
        private const string AssetCdn = "release-assets.githubusercontent.com";
        private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(45),
        };

        static GitHubUpdateService()
        {
            Http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Callspire-Softphone", "1.0"));
        }

        public static async Task<UpdateInfo?> FetchLatestReleaseAsync()
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get,
                    $"https://api.github.com/repos/{DefaultRepositorySlug}/releases/latest");
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
                using var response = await Http.SendAsync(request).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                string json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                return ParseLatestRelease(json, OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(),
                    RuntimeInformation.ProcessArchitecture);
            }
            catch (Exception ex)
            {
                AppLog.Log($"[GitHubUpdate] Check failed: {ex.GetType().Name}: {ex.Message}");
                return null;
            }
        }

        internal static UpdateInfo? ParseLatestRelease(string json, bool windows, bool mac, Architecture architecture)
        {
            var release = JsonConvert.DeserializeObject<GitHubRelease>(json);
            if (release == null || release.Draft || release.Prerelease || string.IsNullOrEmpty(release.Tag))
                return null;
            string versionText = release.Tag.TrimStart('v');
            if (!Version.TryParse(versionText, out var version) || version.Build < 0 || version.Revision >= 0 ||
                version.ToString(3) != versionText)
                return null;

            string? arch = architecture switch
            {
                Architecture.X64 => "x64",
                Architecture.Arm64 => "arm64",
                _ => null
            };
            if (arch == null || (!windows && !mac))
                return null;

            string[] names = windows
                ? [$"Callspire-{versionText}-win-{arch}-setup.exe"]
                : [$"Callspire-{versionText}-macos-{arch}-unsigned.dmg", $"Callspire-{versionText}-macos-{arch}-unsigned.zip"];

            foreach (string name in names)
            {
                var asset = release.Assets?.FirstOrDefault(candidate => candidate.Name == name);
                string? digest = asset?.Digest;
                if (asset == null || digest == null || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ||
                    digest.Length != 71 || !digest[7..].All(Uri.IsHexDigit) ||
                    !Uri.TryCreate(asset.Url, UriKind.Absolute, out var uri) || !IsHost(uri, "github.com") ||
                    uri.AbsolutePath != $"/{DefaultRepositorySlug}/releases/download/{release.Tag}/{name}" ||
                    uri.Query.Length != 0 || uri.Fragment.Length != 0)
                    continue;

                return new UpdateInfo
                {
                    Version = versionText,
                    Url = uri.AbsoluteUri,
                    Sha256 = digest[7..],
                    Notes = release.Notes?.Trim(),
                    ReleasePageUri = new Uri($"https://github.com/{DefaultRepositorySlug}/releases/tag/{release.Tag}")
                };
            }
            return null;
        }

        public static Task<UpdateInfo?> CheckForUpdateAsync(bool forceCheck = false) =>
            UpdateService.CheckForUpdateAsync(forceCheck);

        public static async Task<HttpResponseMessage> OpenInstallerDownloadAsync(
            string url, CancellationToken cancellationToken)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !IsHost(uri, "github.com") ||
                !uri.AbsolutePath.StartsWith($"/{DefaultRepositorySlug}/releases/download/", StringComparison.Ordinal))
                throw new InvalidDataException("Invalid GitHub installer URL.");

            var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
                return response;
            using (response)
            {
                var location = response.Headers.Location;
                if (response.StatusCode is not (HttpStatusCode.Redirect or HttpStatusCode.MovedPermanently or
                    HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect) ||
                    location == null || !IsHost(location, AssetCdn))
                    throw new HttpRequestException("GitHub did not provide a trusted release download.");

                var download = await Http.GetAsync(location, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);
                if (download.IsSuccessStatusCode)
                    return download;
                download.Dispose();
                throw new HttpRequestException("GitHub could not deliver the release asset.");
            }
        }

        private static bool IsHost(Uri uri, string host) =>
            uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
            uri.UserInfo.Length == 0 && string.Equals(uri.Host, host, StringComparison.OrdinalIgnoreCase);

        private sealed record GitHubRelease(
            [property: JsonProperty("tag_name")] string? Tag,
            [property: JsonProperty("draft")] bool Draft,
            [property: JsonProperty("prerelease")] bool Prerelease,
            [property: JsonProperty("body")] string? Notes,
            [property: JsonProperty("assets")] GitHubAsset[]? Assets);

        private sealed record GitHubAsset(
            [property: JsonProperty("name")] string? Name,
            [property: JsonProperty("digest")] string? Digest,
            [property: JsonProperty("browser_download_url")] string? Url);
    }
}
