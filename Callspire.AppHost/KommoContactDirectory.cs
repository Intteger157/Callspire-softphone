using System;
using System.Globalization;
using System.Threading.Tasks;

namespace Softphone
{
    public readonly record struct KommoCallContext(string? ContactName, long? LeadId, string? LeadName)
    {
        public long? ContactId { get; init; }
    }

    /// <summary>
    /// Resolves a Kommo contact name for call details.
    /// Uses the already-initialized local client, and in PBX Gateway mode opens a short-lived
    /// client from <c>GET /api/kommo/session</c> when the desktop has no local Kommo token.
    /// </summary>
    public static class KommoContactDirectory
    {
        public static async Task<(string? Name, long? ContactId, string? Error)> LookupAsync(
            string? phone,
            AmoCrmService? readyClient,
            MikoPbxCdrService? gateway)
        {
            if (string.IsNullOrWhiteSpace(phone))
                return (null, null, "Phone number is missing");

            var (result, error) = await WithClientAsync(
                readyClient, gateway, client => FromClientAsync(client, phone)).ConfigureAwait(false);
            if (result is not { } contact) return (null, null, error);
            if (contact.Name == null && contact.ContactId is long id)
                return ($"Contact #{id}", id, null);
            return contact;
        }

        public static async Task<KommoCallContext> LookupCallContextAsync(
            string phone,
            AmoCrmService? readyClient,
            MikoPbxCdrService? gateway,
            long? browserLeadId,
            bool resolveAutomaticLead,
            bool lookupContact = true,
            Action<string>? contactFound = null)
        {
            var (result, _) = await WithClientAsync(readyClient, gateway, async client =>
            {
                var (contactName, contactId, _) = lookupContact || resolveAutomaticLead
                    ? await FromClientAsync(client, phone).ConfigureAwait(false)
                    : (null, null, null);
                // Caller identification should not wait for a separate deal lookup.
                if (!string.IsNullOrWhiteSpace(contactName))
                    contactFound?.Invoke(contactName);

                if (browserLeadId is long leadId)
                {
                    var name = await client.GetCallLeadNameAsync(leadId).ConfigureAwait(false);
                    return new KommoCallContext(contactName, leadId, name) { ContactId = contactId };
                }

                if (resolveAutomaticLead && contactId is long id)
                {
                    var lead = await client.FindCallLeadAsync(id, phone).ConfigureAwait(false);
                    return new KommoCallContext(contactName, lead?.Id, lead?.Name) { ContactId = contactId };
                }

                return new KommoCallContext(contactName, null, null) { ContactId = contactId };
            }).ConfigureAwait(false);

            return result ?? new KommoCallContext(null, browserLeadId, null);
        }

        private static async Task<(T? Result, string? Error)> WithClientAsync<T>(
            AmoCrmService? readyClient,
            MikoPbxCdrService? gateway,
            Func<AmoCrmService, Task<T>> lookup) where T : struct
        {
            if (readyClient?.IsInitialized == true)
                return (await lookup(readyClient).ConfigureAwait(false), null);
            if (gateway == null)
                return (null, "AmoCRM service not available");

            var (session, sessionError) = await gateway.GetKommoSessionAsync().ConfigureAwait(false);
            if (session == null || string.IsNullOrWhiteSpace(session.AccessToken))
                return (null, sessionError ?? "PBX Gateway Kommo session is unavailable");

            var svc = new AmoCrmService();
            try
            {
                await svc.InitializeGatewayOAuthAsync(
                    session.Subdomain,
                    session.AccessToken,
                    ParseExpires(session.ExpiresAt),
                    async forceRefresh =>
                    {
                        var (refreshed, _) = await gateway.GetKommoSessionAsync(forceRefresh).ConfigureAwait(false);
                        if (refreshed == null || string.IsNullOrWhiteSpace(refreshed.AccessToken))
                            return (string.Empty, (DateTime?)null);
                        return (refreshed.AccessToken, ParseExpires(refreshed.ExpiresAt));
                    },
                    session.AccountBaseUrl,
                    session.KommoUserId,
                    session.KommoUserName).ConfigureAwait(false);

                return (await lookup(svc).ConfigureAwait(false), null);
            }
            catch (Exception ex)
            {
                AppLog.Log($"[KommoContact] gateway lookup failed: {ex.Message}");
                return (null, "Error loading contact name");
            }
            finally
            {
                try { svc.Dispose(); } catch { }
            }
        }

        private static async Task<(string? Name, long? ContactId, string? Error)> FromClientAsync(AmoCrmService client, string phone)
        {
            try
            {
                var (name, id) = await client.LookupContactByPhoneAsync(phone).ConfigureAwait(false);
                if (id == null)
                    return (null, null, "Contact not found in AmoCRM");
                return (string.IsNullOrWhiteSpace(name) ? null : name, id, null);
            }
            catch (Exception ex)
            {
                AppLog.Log($"[KommoContact] lookup failed: {ex.Message}");
                return (null, null, "Error loading contact name");
            }
        }

        private static DateTime? ParseExpires(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return null;
            if (!DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt))
                return null;
            return dt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(dt, DateTimeKind.Utc) : dt.ToUniversalTime();
        }
    }
}
