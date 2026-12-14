using System;
using System.Threading.Tasks;
using Softphone.Provisioning;

namespace Softphone.AppHost
{
    public sealed partial class DesktopAppController
    {
        /// <summary><c>callspire://provision?token=…&amp;proxy=…</c> from the PBX Gateway admin panel.</summary>
        public void HandleProtocolUrl(string url)
        {
            if (TryExtractCdrAuthToken(url, out var cdrToken))
            {
                HandleCdrAuthToken(cdrToken);
                return;
            }

            if (ProvisionRedeemService.TryParseLink(url, out var tokenId, out var proxy))
            {
                _ = HandleProvisionAsync(tokenId, proxy);
                return;
            }

            string? number = ExtractNumberFromUrl(url);
            if (string.IsNullOrWhiteSpace(number)) return;
            long? leadId = ExtractLeadIdFromUrl(url);
            Log($"[Controller] click-to-call: {number}, leadId={leadId?.ToString() ?? "null"}");
            _shell?.BringToForeground();

            // Same as Windows InitiateCallFromBrowser: always let the user pick the outbound Caller ID / line.
            if (ViewModel.AnyOnline)
            {
                _ = PlaceCallAsync(number, browserLeadId: leadId, forceSelection: true);
                return;
            }

            lock (_pendingClickToCall) _pendingClickToCall.Enqueue((number, leadId));
            UiThread.BeginInvoke(() => ViewModel.PhoneNumber = number);
        }

        private async Task HandleProvisionAsync(string tokenId, string proxy)
        {
            Log("[Controller] provisioning link received");
            UiThread.BeginInvoke(() => _shell?.BringToForeground());

            var result = await ProvisionRedeemService.RedeemAsync(tokenId, proxy).ConfigureAwait(false);
            if (!result.Success || result.Settings == null)
            {
                UiThread.BeginInvoke(() => _shell?.ShowMessage("Callspire — setup link", result.UserMessage ?? "Setup failed."));
                return;
            }

            try { await ReconnectFromSettingsAsync().ConfigureAwait(false); }
            catch (Exception ex) { Log($"[Controller] provision reconnect: {ex.Message}"); }

            UiThread.BeginInvoke(() => _shell?.ShowMessage("Callspire", result.UserMessage ?? "Settings applied."));
        }
    }
}
