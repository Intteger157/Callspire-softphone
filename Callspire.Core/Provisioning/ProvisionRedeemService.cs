using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace Softphone.Provisioning
{
    /// <summary>
    /// Redeems a one-time setup link from the PBX Gateway and saves the provisioned settings.
    /// </summary>
    public static class ProvisionRedeemService
    {
        public sealed class Result
        {
            public bool Success { get; init; }
            public AppSettings? Settings { get; init; }
            public string? UserMessage { get; init; }
            public bool GatewayAuthorized { get; init; }
            public bool KommoConfigured { get; init; }
            public CallConnectionSlot ConnectionSlot { get; init; } = CallConnectionSlot.Main;
        }

        public static bool TryParseLink(string? link, out string tokenId, out string proxyUrl)
        {
            tokenId = "";
            proxyUrl = "";
            if (!Uri.TryCreate(link?.Trim(), UriKind.Absolute, out var uri) ||
                !uri.Scheme.Equals("callspire", StringComparison.OrdinalIgnoreCase) ||
                !uri.Host.Equals("provision", StringComparison.OrdinalIgnoreCase))
                return false;

            foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var entry = pair.Split('=', 2);
                if (entry.Length != 2) continue;
                switch (Uri.UnescapeDataString(entry[0]).ToLowerInvariant())
                {
                    case "token":
                        tokenId = Uri.UnescapeDataString(entry[1]).Trim();
                        break;
                    case "proxy":
                        proxyUrl = Uri.UnescapeDataString(entry[1]).Trim();
                        break;
                }
            }

            return tokenId.Length > 0 && IsGatewayUrl(proxyUrl);
        }

        public static async Task<Result> RedeemAsync(string tokenId, string proxyUrl, CallConnectionSlot slot = CallConnectionSlot.Main)
        {
            if (slot is not (CallConnectionSlot.Main or CallConnectionSlot.Secondary))
                return Fail("Choose a connection to set up.");

            string baseUrl = (proxyUrl ?? "").Trim().TrimEnd('/');
            if (!IsGatewayUrl(baseUrl) || string.IsNullOrWhiteSpace(tokenId))
                return Fail("Paste the full provisioning link from Callspire PBX Gateway.");

            try
            {
                using var handler = new HttpClientHandler
                {
                    ServerCertificateCustomValidationCallback = (_, _, _, _) => true,
                };
                using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };

                string redeemUrl = $"{baseUrl}/api/provision/redeem?token={Uri.EscapeDataString(tokenId)}";
                using var resp = await http.GetAsync(redeemUrl).ConfigureAwait(false);
                string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    string msg = resp.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone
                        ? "This setup link is invalid, already used, or expired. Ask your administrator for a new one."
                        : $"Callspire PBX Gateway couldn’t process the link (HTTP {(int)resp.StatusCode}). Try again or contact your administrator.";
                    AppLog.Log($"[Provision] Redeem failed HTTP {(int)resp.StatusCode}");
                    return Fail(msg);
                }

                var payload = JObject.Parse(json);
                string extension = (string?)payload["extension"] ?? "";
                string sipUser = (string?)payload["sip_username"] ?? extension;
                string sipPassword = (string?)payload["sip_password"] ?? "";
                string sipServer = (string?)payload["sip_server"] ?? "";
                string wsUrl = (string?)payload["ws_url"] ?? "";
                string returnedProxy = (string?)payload["proxy_url"] ?? "";

                if (string.IsNullOrWhiteSpace(sipUser) || string.IsNullOrEmpty(sipPassword) ||
                    (string.IsNullOrWhiteSpace(sipServer) && !AppSettings.HasMeaningfulWebRtcWsUri(wsUrl)))
                {
                    AppLog.Log("[Provision] Payload missing phone connection settings");
                    return Fail("Callspire PBX Gateway returned incomplete connection settings. Ask your administrator for a new link.");
                }

                string cdrUrl = IsGatewayUrl(returnedProxy) ? returnedProxy.TrimEnd('/') : baseUrl;
                var kommoHints = payload["kommo"] as JObject;
                bool additional = slot == CallConnectionSlot.Secondary;
                bool configureGatewayKommo = !additional && ShouldConfigureGatewayKommoFromHints(kommoHints);
                string? kommoUserName = (string?)kommoHints?["kommo_user_name"];
                string? kommoSubdomain = (string?)kommoHints?["subdomain"];

                var encryptedPassword = TokenEncryption.Encrypt(sipPassword);
                bool webRtc = AppSettings.HasMeaningfulWebRtcWsUri(wsUrl);
                string? gatewayJwt = !additional || webRtc
                    ? await TryWinappGatewayAuthAsync(http, cdrUrl, sipUser, sipPassword).ConfigureAwait(false)
                    : null;
                var additionalTurn = additional && webRtc && !string.IsNullOrEmpty(gatewayJwt)
                    ? await TryLoadAdditionalTurnAsync(cdrUrl, gatewayJwt, extension).ConfigureAwait(false)
                    : null;
                AppSettings? configured = null;
                try
                {
                    AppDataHelper.UpdateSettings(settings =>
                    {
                        configured = settings;
                        if (additional)
                        {
                            ApplyAdditionalLine(settings, sipUser, encryptedPassword, sipServer, wsUrl, webRtc, additionalTurn);
                            return;
                        }

                        settings.SipUsername = sipUser;
                        settings.SipPasswordEncrypted = encryptedPassword;
                        settings.SipPassword = null;
                        if (!string.IsNullOrWhiteSpace(sipServer))
                            settings.SipServer = sipServer;
                        settings.UseWebRtcAudio = webRtc;
                        settings.MainConnectionTransport = webRtc ? "WebRtc" : "Sip";
                        if (webRtc)
                        {
                            settings.WebRtcWsUri = wsUrl;
                            settings.WebRtcUsername = sipUser;
                            settings.WebRtcPasswordEncrypted = encryptedPassword;
                        }

                        bool sameGatewayAccount =
                            string.Equals(settings.MikoPbxCdrServiceUrl?.TrimEnd('/'), cdrUrl, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(settings.MikoPbxExtension, extension, StringComparison.OrdinalIgnoreCase);
                        settings.MikoPbxExtension = extension;
                        settings.MikoPbxCdrServiceUrl = cdrUrl;
                        settings.EnableMikoPbxCdr = true;
                        if (!string.IsNullOrEmpty(gatewayJwt))
                            settings.MikoPbxCdrTokenEncrypted = TokenEncryption.Encrypt(gatewayJwt);
                        else if (!sameGatewayAccount)
                            settings.MikoPbxCdrTokenEncrypted = null;

                        if (configureGatewayKommo)
                            AppDataHelper.ApplyProvisionGatewayKommo(settings, kommoSubdomain);
                    });
                }
                catch (Exception ex)
                {
                    AppLog.Log($"[Provision] Could not save settings: {ex.GetType().Name}");
                    return Fail("Callspire couldn’t save the connection settings. Check that your user profile is writable, then ask your administrator for a new link.");
                }

                string kommoLine = configureGatewayKommo
                    ? $"\nKommo: shared gateway ({kommoUserName ?? "mapped user"})."
                    : "";
                bool gatewayAuthorized = !additional && !string.IsNullOrEmpty(configured?.MikoPbxCdrTokenEncrypted);
                string gatewayAuthLine = !gatewayAuthorized
                    ? "\n\nOpen Settings → Integrations → PBX Gateway → Authorize to finish gateway login."
                    : "\n\nGateway login completed automatically.";
                string userMessage =
                    $"Extension {(string.IsNullOrWhiteSpace(extension) ? sipUser : extension)}" +
                    (additional ? "" : kommoLine + gatewayAuthLine);

                AppLog.Log($"[Provision] settings updated for ext={extension}, server={sipServer}");
                return new Result
                {
                    Success = true,
                    Settings = configured,
                    UserMessage = userMessage,
                    GatewayAuthorized = gatewayAuthorized,
                    KommoConfigured = configureGatewayKommo,
                    ConnectionSlot = slot,
                };
            }
            catch (OperationCanceledException)
            {
                AppLog.Log("[Provision] Gateway request timed out");
                return Fail("Callspire PBX Gateway took too long to respond. Check your internet connection and try again.");
            }
            catch (HttpRequestException ex)
            {
                AppLog.Log($"[Provision] Gateway request failed: {ex.GetType().Name}");
                return Fail("Callspire couldn’t reach PBX Gateway. Check your internet connection or VPN, then try again.");
            }
            catch (Exception ex)
            {
                AppLog.Log($"[Provision] Redeem error: {ex.GetType().Name}");
                return Fail("Callspire couldn’t use the setup link. Try again or ask your administrator for a new link.");
            }
        }

        private static void ApplyAdditionalLine(AppSettings settings, string user, string encryptedPassword,
            string sipServer, string wsUrl, bool webRtc, SoftphoneAppSettings? turn)
        {
            if (!string.Equals(settings.SipServer2, sipServer, StringComparison.OrdinalIgnoreCase))
                settings.RtpServer2 = null;
            if (!webRtc || !string.Equals(settings.WebRtcWsUri2, wsUrl, StringComparison.Ordinal))
            {
                settings.SecondaryWebRtcTurnUri = null;
                settings.SecondaryWebRtcTurnUsername = null;
                TurnPasswordProvider.ClearSecondaryTurnPassword(settings);
            }

            settings.SecondaryConnectionTransport = webRtc ? "WebRtc" : "Sip";
            settings.SipServer2 = string.IsNullOrWhiteSpace(sipServer) ? null : sipServer;
            settings.SipUsername2 = user;
            settings.SipPasswordEncrypted2 = encryptedPassword;
            settings.WebRtcWsUri2 = webRtc ? wsUrl : null;
            settings.WebRtcUsername2 = webRtc ? user : null;
            settings.WebRtcPasswordEncrypted2 = webRtc ? encryptedPassword : null;

            if (webRtc && !string.IsNullOrWhiteSpace(turn?.TurnUri))
            {
                settings.SecondaryWebRtcTurnUri = turn.TurnUri.Trim();
                settings.SecondaryWebRtcTurnUsername = turn.TurnUsername?.Trim();
                settings.SecondaryWebRtcTurnPassword = null;
                settings.SecondaryWebRtcTurnPasswordEncrypted = string.IsNullOrWhiteSpace(turn.TurnPassword)
                    ? null : TokenEncryption.Encrypt(turn.TurnPassword);
            }
        }

        private static async Task<SoftphoneAppSettings?> TryLoadAdditionalTurnAsync(string url, string jwt, string extension)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            using var gateway = new MikoPbxCdrService(url, jwt, extension);
            try
            {
                var (settings, _) = await gateway.GetSoftphoneAppSettingsAsync(timeout.Token).ConfigureAwait(false);
                return settings;
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                return null;
            }
        }

        private static Result Fail(string message) => new() { Success = false, UserMessage = message };

        private static bool IsGatewayUrl(string value) =>
            Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) &&
            !string.IsNullOrWhiteSpace(uri.Host) && uri.UserInfo.Length == 0 &&
            uri.Query.Length == 0 && uri.Fragment.Length == 0;

        private static async Task<string?> TryWinappGatewayAuthAsync(HttpClient http, string baseUrl, string username, string password)
        {
            if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
                return null;
            try
            {
                var body = new { username = username.Trim(), password };
                using var content = new StringContent(
                    Newtonsoft.Json.JsonConvert.SerializeObject(body),
                    Encoding.UTF8,
                    "application/json");
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                using var resp = await http.PostAsync($"{baseUrl.TrimEnd('/')}/winapp-auth", content, timeout.Token).ConfigureAwait(false);
                string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    AppLog.Log($"[Provision] winapp-auth HTTP {(int)resp.StatusCode}");
                    return null;
                }
                var tokenNode = JObject.Parse(json)["token"];
                var token = tokenNode?.Type == JTokenType.String ? tokenNode.ToString() : null;
                return string.IsNullOrWhiteSpace(token) ? null : token;
            }
            catch (Exception ex)
            {
                AppLog.Log($"[Provision] winapp-auth error: {ex.GetType().Name}");
                return null;
            }
        }

        private static bool ShouldConfigureGatewayKommoFromHints(JObject? kommoHints)
        {
            if (kommoHints == null) return false;
            if (ProvisionJsonBool(kommoHints["configure_gateway"])) return true;
            if (ProvisionJsonBool(kommoHints["upload_enabled"])) return true;
            return kommoHints["kommo_user_id"]?.Type == JTokenType.Integer && (int)kommoHints["kommo_user_id"]! > 0;
        }

        private static bool ProvisionJsonBool(JToken? token) => token?.Type switch
        {
            JTokenType.Boolean => (bool)token,
            JTokenType.Integer => (int)token != 0,
            JTokenType.String => bool.TryParse((string)token!, out bool parsed) && parsed,
            _ => false,
        };
    }
}
