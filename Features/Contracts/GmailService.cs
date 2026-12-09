using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using PersonalFinance.Api.Common.Exceptions;
using PersonalFinance.Api.Common.Interfaces;
using PersonalFinance.Api.Data;
using PersonalFinance.Api.Features.Calendar;
using PersonalFinance.Api.Models.Entities;

namespace PersonalFinance.Api.Features.Contracts
{
    public sealed record GmailStateDto(
        bool Configured, bool Connected, bool NeedsReconnect, string? Email, string Label,
        DateTime? LastSyncedAt, string? Error);

    public sealed class GmailService(
        AppDbContext db, GoogleCalendarSettings settings, GoogleCalendarTokenProtector protector,
        GmailClient client, IClock clock, ILogger<GmailService> logger)
    {
        private const string Purpose = "gmail";
        private const int MaxMessagesPerRun = 25;
        public static readonly TimeSpan SyncInterval = TimeSpan.FromMinutes(15);

        public async Task<GmailStateDto> GetStateAsync(Guid userId, CancellationToken ct)
        {
            var connection = await db.GmailConnections.AsNoTracking().FirstOrDefaultAsync(item => item.UserId == userId, ct);
            return new(settings.IsConfigured, connection?.RefreshToken is not null && !connection.NeedsReconnect,
                connection?.NeedsReconnect ?? false, connection?.Email, connection?.Label ?? GmailConnection.DefaultLabel,
                connection?.LastSyncedAt is { } last ? DateTime.SpecifyKind(last, DateTimeKind.Utc) : null,
                connection?.LastError);
        }

        public async Task<string> StartConnectionAsync(Guid userId, CancellationToken ct)
        {
            settings.EnsureConfigured();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var connection = await db.GmailConnections.FirstOrDefaultAsync(item => item.UserId == userId, ct);
            if (connection is null)
            {
                connection = new GmailConnection { UserId = userId };
                db.GmailConnections.Add(connection);
            }
            await db.GmailAuthorizations.Where(item => item.UserId == userId).ExecuteDeleteAsync(ct);
            var state = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
            var verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
            db.GmailAuthorizations.Add(new GmailAuthorization
            {
                StateHash = Hash(state),
                UserId = userId,
                ConnectionGeneration = connection.Generation,
                CodeVerifier = protector.Protect(verifier, userId, Purpose),
                ExpiresAt = clock.UtcNow.AddMinutes(10)
            });
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return QueryHelpers.AddQueryString("https://accounts.google.com/o/oauth2/v2/auth",
                new Dictionary<string, string?>
                {
                    ["client_id"] = settings.ClientId,
                    ["redirect_uri"] = settings.RedirectUri,
                    ["response_type"] = "code",
                    ["scope"] = GmailClient.Scope,
                    ["access_type"] = "offline",
                    ["prompt"] = "consent select_account",
                    ["state"] = state,
                    ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
                    ["code_challenge_method"] = "S256"
                });
        }

        public async Task<bool> OwnsStateAsync(string? state, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(state)) return false;
            var hash = Hash(state);
            return await db.GmailAuthorizations.AnyAsync(item => item.StateHash == hash, ct);
        }

        public async Task<string> CompleteConnectionAsync(string state, string? code, string? error, CancellationToken ct)
        {
            settings.EnsureConfigured();
            var hash = Hash(state);
            var authorization = await db.GmailAuthorizations.AsNoTracking()
                .FirstOrDefaultAsync(item => item.StateHash == hash && item.ExpiresAt > clock.UtcNow, ct);
            if (authorization is null || await db.GmailAuthorizations
                    .Where(item => item.StateHash == hash && item.ExpiresAt > clock.UtcNow).ExecuteDeleteAsync(ct) != 1)
                return ReturnUrl("error");
            if (!string.IsNullOrEmpty(error)) return ReturnUrl("denied");
            try
            {
                if (string.IsNullOrWhiteSpace(code))
                    throw new GoogleCalendarRemoteException("Google no devolvió el código de autorización.");
                var userId = authorization.UserId;
                var tokens = await client.ExchangeAsync(code, protector.Unprotect(authorization.CodeVerifier, userId, Purpose), ct);
                if (string.IsNullOrWhiteSpace(tokens.RefreshToken))
                    throw new GoogleCalendarRemoteException("Google no concedió acceso sin conexión. Vuelve a conectar y acepta el permiso.");
                var email = await client.GetEmailAsync(tokens.AccessToken, ct);
                await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                var connection = await db.GmailConnections.FirstOrDefaultAsync(item => item.UserId == userId, ct);
                if (connection is null || connection.Generation != authorization.ConnectionGeneration)
                    throw new GoogleCalendarRemoteException("La conexión cambió durante la autorización. Vuelve a conectar.");
                connection.Generation = Guid.NewGuid();
                connection.AccessToken = protector.Protect(tokens.AccessToken, userId, Purpose);
                connection.RefreshToken = protector.Protect(tokens.RefreshToken, userId, Purpose);
                connection.AccessTokenExpiresAt = clock.UtcNow.AddSeconds(tokens.ExpiresIn);
                connection.Email = email;
                connection.ConnectedAt = clock.UtcNow;
                connection.NeedsReconnect = false;
                connection.Attempts = 0;
                connection.RetryAt = null;
                connection.LastError = null;
                connection.LastSyncedAt = null;
                connection.LeaseId = null;
                connection.LeaseUntil = null;
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return ReturnUrl("connected");
            }
            catch (Exception ex) when (ex is GoogleCalendarRemoteException or HttpRequestException
                or JsonException or CryptographicException
                || ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                var message = ex is GoogleCalendarRemoteException ? ex.Message
                    : "No se pudo completar la conexión con Gmail. Vuelve a intentarlo.";
                logger.LogWarning(ex, "Gmail authorization failed for {UserId}.", authorization.UserId);
                await db.GmailConnections
                    .Where(item => item.UserId == authorization.UserId && item.Generation == authorization.ConnectionGeneration)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.LastError, message), ct);
                return ReturnUrl("error");
            }
        }

        public async Task SetLabelAsync(Guid userId, string? label, CancellationToken ct)
        {
            var value = label?.Trim();
            if (string.IsNullOrEmpty(value) || value.Length > GmailConnection.LabelMaxLength)
                throw new BusinessRuleException("Escribe el nombre de la etiqueta de Gmail (máximo 100 caracteres).");
            var connection = await db.GmailConnections.FirstOrDefaultAsync(item => item.UserId == userId, ct);
            if (connection is null)
            {
                connection = new GmailConnection { UserId = userId };
                db.GmailConnections.Add(connection);
            }
            connection.Label = value;
            connection.LastError = null;
            connection.Attempts = 0;
            connection.RetryAt = null;
            connection.LastSyncedAt = null;
            await db.SaveChangesAsync(ct);
        }

        public async Task RequestSyncAsync(Guid userId, CancellationToken ct)
        {
            settings.EnsureConfigured();
            var updated = await db.GmailConnections
                .Where(item => item.UserId == userId && item.RefreshToken != null && !item.NeedsReconnect)
                .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.LastSyncedAt, (DateTime?)null)
                    .SetProperty(item => item.RetryAt, (DateTime?)null)
                    .SetProperty(item => item.Attempts, 0)
                    .SetProperty(item => item.LastError, (string?)null), ct);
            if (updated == 0) throw new BusinessRuleException("Primero conecta tu cuenta de Gmail.");
            await SynchronizeAsync(userId, ct);
        }

        public async Task DisconnectAsync(Guid userId, CancellationToken ct)
        {
            var connection = await db.GmailConnections.AsNoTracking().FirstOrDefaultAsync(item => item.UserId == userId, ct);
            if (connection?.RefreshToken is not null && settings.IsConfigured)
            {
                try
                {
                    await client.RevokeAsync(protector.Unprotect(connection.RefreshToken, userId, Purpose), ct);
                }
                catch (Exception ex) when (ex is HttpRequestException or CryptographicException
                    || ex is OperationCanceledException && !ct.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Gmail token revocation failed for {UserId}.", userId);
                }
            }
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await db.GmailAuthorizations.Where(item => item.UserId == userId).ExecuteDeleteAsync(ct);
            await db.GmailConnections.Where(item => item.UserId == userId).ExecuteUpdateAsync(
                setters => setters.SetProperty(item => item.Generation, Guid.NewGuid())
                    .SetProperty(item => item.AccessToken, (string?)null)
                    .SetProperty(item => item.RefreshToken, (string?)null)
                    .SetProperty(item => item.AccessTokenExpiresAt, (DateTime?)null)
                    .SetProperty(item => item.Email, (string?)null)
                    .SetProperty(item => item.ConnectedAt, (DateTime?)null)
                    .SetProperty(item => item.LastSyncedAt, (DateTime?)null)
                    .SetProperty(item => item.LastError, (string?)null)
                    .SetProperty(item => item.NeedsReconnect, false)
                    .SetProperty(item => item.Attempts, 0)
                    .SetProperty(item => item.RetryAt, (DateTime?)null)
                    .SetProperty(item => item.LeaseId, (Guid?)null)
                    .SetProperty(item => item.LeaseUntil, (DateTime?)null), ct);
            await transaction.CommitAsync(ct);
        }

        public async Task<IReadOnlyList<Guid>> DueUserIdsAsync(CancellationToken ct)
        {
            var now = clock.UtcNow;
            var dueBefore = now - SyncInterval;
            return await db.GmailConnections.AsNoTracking()
                .Where(item => item.RefreshToken != null && !item.NeedsReconnect
                    && (item.LeaseUntil == null || item.LeaseUntil < now)
                    && (item.RetryAt == null || item.RetryAt <= now)
                    && (item.LastSyncedAt == null || item.LastSyncedAt <= dueBefore))
                .Select(item => item.UserId).ToListAsync(ct);
        }

        public async Task SynchronizeAsync(Guid userId, CancellationToken ct)
        {
            if (!settings.IsConfigured) return;
            var lease = Guid.NewGuid();
            var now = clock.UtcNow;
            var claimed = await db.GmailConnections.Where(item => item.UserId == userId
                    && item.RefreshToken != null && !item.NeedsReconnect
                    && (item.LeaseUntil == null || item.LeaseUntil < now)
                    && (item.RetryAt == null || item.RetryAt <= now))
                .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.LeaseId, lease)
                    .SetProperty(item => item.LeaseUntil, now.AddMinutes(10)), ct);
            if (claimed == 0) return;
            var connection = await db.GmailConnections.AsNoTracking().SingleAsync(item => item.UserId == userId, ct);
            try
            {
                var accessToken = await AccessTokenAsync(connection, lease, ct);
                var labelId = await client.FindLabelIdAsync(accessToken, connection.Label, ct);
                if (labelId is null)
                {
                    await ConnectionQuery(connection, lease).ExecuteUpdateAsync(
                        setters => setters.SetProperty(item => item.LastSyncedAt, clock.UtcNow)
                            .SetProperty(item => item.LastError,
                                $"No encontramos la etiqueta \"{connection.Label}\" en tu Gmail. Créala y pon ahí los correos de contratos."),
                        ct);
                    return;
                }
                var processed = (await db.GmailProcessedMessages.AsNoTracking()
                    .Where(item => item.UserId == userId).Select(item => item.MessageId).ToListAsync(ct))
                    .ToHashSet(StringComparer.Ordinal);
                var ids = await client.ListNewMessageIdsAsync(accessToken, labelId, processed, 4, ct);
                foreach (var id in ids.Take(MaxMessagesPerRun))
                {
                    if (!await RenewLeaseAsync(connection, lease, ct)) return;
                    var message = await client.GetMessageAsync(accessToken, id, ct);
                    await IngestAsync(userId, message, ct);
                }
                await ConnectionQuery(connection, lease).ExecuteUpdateAsync(
                    setters => setters.SetProperty(item => item.LastSyncedAt,
                            ids.Count > MaxMessagesPerRun ? (DateTime?)null : clock.UtcNow)
                        .SetProperty(item => item.LastError, (string?)null)
                        .SetProperty(item => item.Attempts, 0)
                        .SetProperty(item => item.RetryAt, (DateTime?)null), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Gmail synchronization failed for {UserId}.", userId);
                var reconnect = ex is GoogleCalendarRemoteException { RequiresReconnect: true } or CryptographicException;
                var message = ex is GoogleCalendarRemoteException ? ex.Message
                    : reconnect ? "No se pudieron leer las credenciales de Gmail. Vuelve a conectar."
                    : "No se pudieron leer tus correos de Gmail. Se volverá a intentar.";
                var retryAt = clock.UtcNow.AddSeconds(Math.Min(3600, 60 * Math.Pow(2, Math.Min(connection.Attempts, 6))));
                await ConnectionQuery(connection, lease).ExecuteUpdateAsync(
                    setters => setters.SetProperty(item => item.LastError, message)
                        .SetProperty(item => item.NeedsReconnect, reconnect)
                        .SetProperty(item => item.Attempts, item => item.Attempts + 1)
                        .SetProperty(item => item.RetryAt, retryAt), ct);
            }
            finally
            {
                using var release = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await ConnectionQuery(connection, lease).ExecuteUpdateAsync(
                    setters => setters.SetProperty(item => item.LeaseId, (Guid?)null)
                        .SetProperty(item => item.LeaseUntil, (DateTime?)null), release.Token);
            }
        }

        private async Task IngestAsync(Guid userId, GmailMessage message, CancellationToken ct)
        {
            var pdfTexts = message.Attachments
                .Select(attachment => (Attachment: attachment, Text: ContractText.Normalize(ContractText.FromPdf(attachment.Content))))
                .ToList();
            var fullText = ContractText.Normalize(string.Join("\n\n",
                new[] { message.Text }.Concat(pdfTexts.Select(item => $"--- {item.Attachment.FileName} ---\n{item.Text}"))));
            var (domain, displayName) = ContractText.ParseSender(message.From);
            var contracts = await db.Contracts.AsNoTracking().Where(item => item.UserId == userId)
                .Select(item => new { item.Id, item.SenderDomains }).ToListAsync(ct);
            var matches = domain is null ? [] : contracts
                .Where(item => ContractText.Domains(item.SenderDomains).Any(value => ContractText.DomainMatches(domain, value)))
                .Select(item => item.Id).ToList();
            Guid? contractId = matches.Count == 1 ? matches[0] : null;
            var hash = ContractText.Hash(fullText);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            db.GmailProcessedMessages.Add(new GmailProcessedMessage
            {
                UserId = userId,
                MessageId = message.Id,
                ProcessedAt = clock.UtcNow
            });
            var duplicate = contractId is not null && await db.ContractVersions
                .AnyAsync(item => item.ContractId == contractId && item.ContentHash == hash, ct);
            if (!duplicate && fullText.Length > 0)
            {
                var version = new ContractVersion
                {
                    UserId = userId,
                    ContractId = contractId,
                    Source = "email",
                    GmailMessageId = message.Id,
                    Subject = Limit(message.Subject, ContractVersion.SubjectMaxLength),
                    Sender = Limit(message.From, ContractVersion.SenderMaxLength),
                    SuggestedCompany = Limit(displayName ?? domain, Contract.CompanyMaxLength),
                    ReceivedAt = message.ReceivedAt,
                    ContentHash = hash,
                    Text = fullText,
                    Status = contractId is null ? ContractVersionStatus.PendingMatch : ContractVersionStatus.PendingExplanation,
                    RetryAt = clock.UtcNow
                };
                version.Documents.Add(new ContractDocument
                {
                    Kind = "email",
                    FileName = "correo.txt",
                    ContentType = "text/plain; charset=utf-8",
                    Content = Encoding.UTF8.GetBytes(message.Text),
                    Size = Encoding.UTF8.GetByteCount(message.Text)
                });
                foreach (var (attachment, _) in pdfTexts)
                    version.Documents.Add(new ContractDocument
                    {
                        Kind = "attachment",
                        FileName = Limit(attachment.FileName, ContractDocument.FileNameMaxLength) ?? "adjunto.pdf",
                        ContentType = "application/pdf",
                        Content = attachment.Content,
                        Size = attachment.Content.Length
                    });
                db.ContractVersions.Add(version);
            }
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        private async Task<string> AccessTokenAsync(GmailConnection connection, Guid lease, CancellationToken ct)
        {
            if (connection.AccessToken is not null && connection.AccessTokenExpiresAt > clock.UtcNow.AddMinutes(2))
                return protector.Unprotect(connection.AccessToken, connection.UserId, Purpose);
            var tokens = await client.RefreshAsync(protector.Unprotect(connection.RefreshToken!, connection.UserId, Purpose), ct);
            var accessToken = protector.Protect(tokens.AccessToken, connection.UserId, Purpose);
            var refreshToken = string.IsNullOrWhiteSpace(tokens.RefreshToken)
                ? connection.RefreshToken : protector.Protect(tokens.RefreshToken, connection.UserId, Purpose);
            var updated = await ConnectionQuery(connection, lease).ExecuteUpdateAsync(
                setters => setters.SetProperty(item => item.AccessToken, accessToken)
                    .SetProperty(item => item.RefreshToken, refreshToken)
                    .SetProperty(item => item.AccessTokenExpiresAt, clock.UtcNow.AddSeconds(tokens.ExpiresIn)), ct);
            if (updated != 1) throw new GoogleCalendarRemoteException("La conexión de Gmail cambió durante la lectura.");
            return tokens.AccessToken;
        }

        private IQueryable<GmailConnection> ConnectionQuery(GmailConnection connection, Guid lease) =>
            db.GmailConnections.Where(item => item.UserId == connection.UserId
                && item.Generation == connection.Generation && item.LeaseId == lease);

        private async Task<bool> RenewLeaseAsync(GmailConnection connection, Guid lease, CancellationToken ct) =>
            await ConnectionQuery(connection, lease).ExecuteUpdateAsync(
                setters => setters.SetProperty(item => item.LeaseUntil, clock.UtcNow.AddMinutes(10)), ct) == 1;

        private string ReturnUrl(string result) =>
            QueryHelpers.AddQueryString(new Uri(new Uri(settings.FrontendUrl), "/contracts").AbsoluteUri, "gmail", result);

        private static string? Limit(string? value, int length) =>
            value is null ? null : value.Length <= length ? value : value[..length];

        private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    }
}
