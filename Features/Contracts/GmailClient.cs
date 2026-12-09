using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using PersonalFinance.Api.Features.Calendar;
using PersonalFinance.Api.Models.Entities;

namespace PersonalFinance.Api.Features.Contracts
{
    public sealed record GmailAttachment(string FileName, byte[] Content);

    public sealed record GmailMessage(
        string Id, string? Subject, string? From, DateTime ReceivedAt, string Text, IReadOnlyList<GmailAttachment> Attachments);

    public sealed class GmailClient(HttpClient http, GoogleCalendarSettings settings)
    {
        public const string Scope = "https://www.googleapis.com/auth/gmail.readonly";
        private const string ApiUrl = "https://gmail.googleapis.com/gmail/v1/users/me/";

        public Task<GoogleCalendarTokens> ExchangeAsync(string code, string verifier, CancellationToken ct) =>
            TokenAsync(new()
            {
                ["code"] = code,
                ["code_verifier"] = verifier,
                ["redirect_uri"] = settings.RedirectUri,
                ["grant_type"] = "authorization_code"
            }, ct);

        public Task<GoogleCalendarTokens> RefreshAsync(string refreshToken, CancellationToken ct) =>
            TokenAsync(new()
            {
                ["refresh_token"] = refreshToken,
                ["grant_type"] = "refresh_token"
            }, ct);

        public async Task RevokeAsync(string token, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://oauth2.googleapis.com/revoke")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = token })
            };
            using var _ = await http.SendAsync(request, ct);
        }

        private async Task<GoogleCalendarTokens> TokenAsync(Dictionary<string, string> fields, CancellationToken ct)
        {
            fields["client_id"] = settings.ClientId;
            fields["client_secret"] = settings.ClientSecret;
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://oauth2.googleapis.com/token")
            {
                Content = new FormUrlEncodedContent(fields)
            };
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                var invalidGrant = false;
                if (response.Content.Headers.ContentType?.MediaType == "application/json")
                {
                    using var error = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                    invalidGrant = error.RootElement.TryGetProperty("error", out var value)
                        && value.ValueKind == JsonValueKind.String && value.GetString() == "invalid_grant";
                }
                throw new GoogleCalendarRemoteException(
                    invalidGrant ? "Google necesita que vuelvas a conectar Gmail."
                        : "Google no pudo autorizar el acceso a Gmail. Inténtalo más tarde.",
                    invalidGrant);
            }
            var tokens = await response.Content.ReadFromJsonAsync<GoogleCalendarTokens>(ct);
            if (tokens is null || string.IsNullOrWhiteSpace(tokens.AccessToken)
                || tokens.ExpiresIn < 1 || tokens.ExpiresIn > 86400)
                throw new GoogleCalendarRemoteException("Google devolvió credenciales incompletas.");
            if (tokens.Scope is not null && !tokens.Scope.Split(' ').Contains(Scope, StringComparer.Ordinal))
                throw new GoogleCalendarRemoteException("Debes autorizar la lectura de Gmail para importar tus contratos.", true);
            return tokens;
        }

        public async Task<string?> GetEmailAsync(string accessToken, CancellationToken ct)
        {
            using var document = await GetJsonAsync(accessToken, ApiUrl + "profile", ct);
            return document.RootElement.TryGetProperty("emailAddress", out var email) ? email.GetString() : null;
        }

        public async Task<string?> FindLabelIdAsync(string accessToken, string label, CancellationToken ct)
        {
            using var document = await GetJsonAsync(accessToken, ApiUrl + "labels", ct);
            if (!document.RootElement.TryGetProperty("labels", out var labels)) return null;
            foreach (var item in labels.EnumerateArray())
                if (item.TryGetProperty("name", out var name)
                    && string.Equals(name.GetString(), label, StringComparison.OrdinalIgnoreCase))
                    return item.GetProperty("id").GetString();
            return null;
        }

        public async Task<IReadOnlyList<string>> ListNewMessageIdsAsync(
            string accessToken, string labelId, ISet<string> processed, int maxPages, CancellationToken ct)
        {
            var result = new List<string>();
            string? pageToken = null;
            for (var page = 0; page < maxPages; page++)
            {
                var url = QueryHelpers.AddQueryString(ApiUrl + "messages", new Dictionary<string, string?>
                {
                    ["labelIds"] = labelId,
                    ["maxResults"] = "50",
                    ["pageToken"] = pageToken
                });
                using var document = await GetJsonAsync(accessToken, url, ct);
                var fresh = 0;
                if (document.RootElement.TryGetProperty("messages", out var messages))
                    foreach (var message in messages.EnumerateArray())
                    {
                        var id = message.GetProperty("id").GetString();
                        if (string.IsNullOrEmpty(id) || processed.Contains(id)) continue;
                        result.Add(id);
                        fresh++;
                    }
                pageToken = document.RootElement.TryGetProperty("nextPageToken", out var next) ? next.GetString() : null;
                if (fresh == 0 || string.IsNullOrEmpty(pageToken)) break;
            }
            return result;
        }

        public async Task<GmailMessage> GetMessageAsync(string accessToken, string id, CancellationToken ct)
        {
            var messageUrl = ApiUrl + "messages/" + Uri.EscapeDataString(id);
            using var document = await GetJsonAsync(accessToken, messageUrl + "?format=full", ct);
            var root = document.RootElement;
            var payload = root.GetProperty("payload");
            var receivedAt = root.TryGetProperty("internalDate", out var internalDate)
                && long.TryParse(internalDate.GetString(), out var millis)
                    ? DateTimeOffset.FromUnixTimeMilliseconds(millis).UtcDateTime
                    : DateTime.UtcNow;
            var parts = new MessageParts();
            Walk(payload, parts);
            var attachments = new List<GmailAttachment>();
            foreach (var reference in parts.Attachments)
            {
                var encoded = reference.Data;
                if (encoded is null && reference.AttachmentId is not null)
                {
                    using var attachment = await GetJsonAsync(accessToken,
                        messageUrl + "/attachments/" + Uri.EscapeDataString(reference.AttachmentId), ct);
                    encoded = attachment.RootElement.TryGetProperty("data", out var value) ? value.GetString() : null;
                }
                if (encoded is null) continue;
                var bytes = WebEncoders.Base64UrlDecode(encoded);
                if (bytes.Length <= ContractDocument.MaxContentBytes)
                    attachments.Add(new GmailAttachment(reference.FileName, bytes));
            }
            var text = parts.Plain ?? (parts.Html is null ? string.Empty : ContractText.FromHtml(parts.Html));
            return new GmailMessage(id, Header(payload, "Subject"), Header(payload, "From"), receivedAt,
                ContractText.Normalize(text), attachments);
        }

        private sealed record AttachmentReference(string FileName, string? AttachmentId, string? Data);

        private sealed class MessageParts
        {
            public string? Plain { get; set; }
            public string? Html { get; set; }
            public List<AttachmentReference> Attachments { get; } = [];
        }

        private static void Walk(JsonElement part, MessageParts parts)
        {
            var mimeType = part.TryGetProperty("mimeType", out var type) ? type.GetString() ?? string.Empty : string.Empty;
            var fileName = part.TryGetProperty("filename", out var name) ? name.GetString() : null;
            var body = part.TryGetProperty("body", out var value) && value.ValueKind == JsonValueKind.Object ? value : (JsonElement?)null;
            var data = body is { } withData && withData.TryGetProperty("data", out var raw) ? raw.GetString() : null;
            if (!string.IsNullOrEmpty(fileName))
            {
                var isPdf = mimeType == "application/pdf" || fileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
                var size = body is { } withSize && withSize.TryGetProperty("size", out var length) ? length.GetInt32() : 0;
                var attachmentId = body is { } withId && withId.TryGetProperty("attachmentId", out var idValue)
                    ? idValue.GetString() : null;
                if (isPdf && size <= ContractDocument.MaxContentBytes && (attachmentId is not null || data is not null))
                    parts.Attachments.Add(new AttachmentReference(fileName, attachmentId, data));
            }
            else if (data is not null && mimeType == "text/plain" && parts.Plain is null)
                parts.Plain = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(data));
            else if (data is not null && mimeType == "text/html" && parts.Html is null)
                parts.Html = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(data));
            if (part.TryGetProperty("parts", out var children))
                foreach (var child in children.EnumerateArray())
                    Walk(child, parts);
        }

        private static string? Header(JsonElement payload, string name)
        {
            if (!payload.TryGetProperty("headers", out var headers)) return null;
            foreach (var header in headers.EnumerateArray())
                if (string.Equals(header.GetProperty("name").GetString(), name, StringComparison.OrdinalIgnoreCase))
                    return header.GetProperty("value").GetString();
            return null;
        }

        private async Task<JsonDocument> GetJsonAsync(string accessToken, string url, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                throw new GoogleCalendarRemoteException("Google necesita que vuelvas a conectar Gmail.", true);
            if (response.StatusCode == HttpStatusCode.Forbidden)
                throw new GoogleCalendarRemoteException(
                    "Google no deja leer Gmail todavía. Revisa que la API de Gmail esté activada en Google Cloud.");
            if (!response.IsSuccessStatusCode)
                throw new GoogleCalendarRemoteException(
                    $"Gmail no respondió bien (HTTP {(int)response.StatusCode}). Se volverá a intentar.");
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        }
    }
}
