using System.Text;
using Microsoft.EntityFrameworkCore;
using PersonalFinance.Api.Common.Exceptions;
using PersonalFinance.Api.Common.Interfaces;
using PersonalFinance.Api.Data;
using PersonalFinance.Api.Features.Reminders;
using PersonalFinance.Api.Models.Entities;
using PersonalFinance.Domain.Ledger.Enums;

namespace PersonalFinance.Api.Features.Contracts
{
    public sealed record ContractRequest(
        string Company, string? Service, string? SenderDomains, bool IsActive, DateOnly? StartDate, DateOnly? EndDate,
        decimal? Price, string? BillingFrequency, DateOnly? CommitmentEndDate, string? RenewalType,
        string? CancellationMethod, int? CancellationNoticeDays, Guid? ConceptId, string? Notes);

    public sealed record ContractSummaryDto(
        Guid Id, string Company, string? Service, bool IsActive, decimal? Price, string? BillingFrequency,
        DateOnly? CommitmentEndDate, Guid? ConceptId, string? ConceptName, int VersionCount, int UnreadCount,
        DateTime? LastUpdateAt);

    public sealed record ContractDocumentDto(Guid Id, string Kind, string FileName, string ContentType, int Size);

    public sealed record ContractVersionDto(
        Guid Id, Guid? ContractId, string Source, string? Subject, string? Sender, string? SuggestedCompany,
        DateTime ReceivedAt, string Status, string? LastError, string? DocumentType, string? Summary,
        IReadOnlyList<ContractChange> Changes, DateOnly? EffectiveDate, string MoneyImpact, decimal? ImpactAmount,
        string? ActionType, string? ActionDescription, DateOnly? ActionDeadline, DateTime? ExplainedAt, DateTime? ReadAt,
        Guid? ReminderId, IReadOnlyList<ContractDocumentDto> Documents);

    public sealed record ContractBillingDto(
        decimal? RuleAmount, string? RuleFrequency, DateOnly? NextDueDate, decimal? NextAmount);

    public sealed record ContractDetailDto(
        Guid Id, string Company, string? Service, string? SenderDomains, bool IsActive, DateOnly? StartDate,
        DateOnly? EndDate, decimal? Price, string? BillingFrequency, DateOnly? CommitmentEndDate, string? RenewalType,
        string? CancellationMethod, int? CancellationNoticeDays, Guid? ConceptId, string? ConceptName, string? Notes,
        ContractBillingDto? Billing, IReadOnlyList<ContractVersionDto> Versions);

    public sealed record ContractNoticeDto(
        Guid VersionId, Guid ContractId, string Company, string Status, string? Subject, string Severity, string? Summary,
        string MoneyImpact,
        decimal? ImpactAmount, string? ActionDescription, DateOnly? ActionDeadline, DateOnly? EffectiveDate,
        DateTime ReceivedAt);

    public sealed record ContractPendingCreateRequest(string Company, string? Service);

    public sealed record ContractPendingAssignRequest(Guid ContractId);

    public sealed record ContractFile(string FileName, string ContentType, byte[] Content);

    public sealed class ContractService(AppDbContext db, IClock clock)
    {
        private static readonly string[] Frequencies = ["monthly", "yearly", "other"];
        private static readonly string[] Renewals = ["automatic", "manual"];
        private static readonly TimeSpan ExplanationLease = TimeSpan.FromMinutes(10);

        public async Task<IReadOnlyList<ContractSummaryDto>> ListAsync(Guid userId, CancellationToken ct)
        {
            var contracts = await db.Contracts.AsNoTracking().Where(item => item.UserId == userId)
                .OrderByDescending(item => item.IsActive).ThenBy(item => item.Company)
                .Select(item => new
                {
                    item.Id, item.Company, item.Service, item.IsActive, item.Price, item.BillingFrequency,
                    item.CommitmentEndDate, item.ConceptId,
                    VersionCount = item.Versions.Count,
                    UnreadCount = item.Versions.Count(version => (version.Status == ContractVersionStatus.Explained
                        || version.Status == ContractVersionStatus.Stored) && version.ReadAt == null),
                    LastUpdateAt = item.Versions.Max(version => (DateTime?)version.ReceivedAt)
                }).ToListAsync(ct);
            var names = await ConceptNamesAsync(userId, contracts.Select(item => item.ConceptId), ct);
            return contracts.Select(item => new ContractSummaryDto(item.Id, item.Company, item.Service, item.IsActive,
                item.Price, item.BillingFrequency, item.CommitmentEndDate, item.ConceptId,
                item.ConceptId is { } conceptId ? names.GetValueOrDefault(conceptId) : null,
                item.VersionCount, item.UnreadCount, Utc(item.LastUpdateAt))).ToList();
        }

        public async Task<ContractDetailDto> GetAsync(Guid userId, Guid id, CancellationToken ct)
        {
            var contract = await db.Contracts.AsNoTracking().FirstOrDefaultAsync(item => item.Id == id && item.UserId == userId, ct)
                ?? throw new NotFoundException("No se encontró el contrato.");
            var versions = await VersionsQuery(userId).Where(item => item.ContractId == id)
                .OrderByDescending(item => item.ReceivedAt).ToListAsync(ct);
            string? conceptName = null;
            ContractBillingDto? billing = null;
            if (contract.ConceptId is { } conceptId)
            {
                conceptName = await db.Concepts.AsNoTracking().Where(item => item.Id == conceptId && item.UserId == userId)
                    .Select(item => item.Name).FirstOrDefaultAsync(ct);
                var today = ReminderRules.LocalToday(clock.UtcNow);
                var rule = await db.RecurringRules.AsNoTracking()
                    .Where(item => item.UserId == userId && item.ConceptId == conceptId && item.IsActive
                        && (item.EndDate == null || item.EndDate >= today))
                    .OrderByDescending(item => item.StartDate)
                    .Select(item => new { item.Id, item.ForecastAmount, item.Frequency }).FirstOrDefaultAsync(ct);
                var next = await db.LedgerEntries.AsNoTracking()
                    .Where(item => item.UserId == userId && item.ConceptId == conceptId && item.DueDate >= today
                        && (item.Status == EntryStatus.Planned || item.Status == EntryStatus.Pending)
                        && (rule == null || item.RecurringRuleId == rule.Id))
                    .OrderBy(item => item.DueDate)
                    .Select(item => new { item.DueDate, item.ForecastAmount }).FirstOrDefaultAsync(ct);
                if (rule is not null || next is not null)
                    billing = new ContractBillingDto(rule?.ForecastAmount, rule?.Frequency.ToString(), next?.DueDate,
                        next?.ForecastAmount);
            }
            return new ContractDetailDto(contract.Id, contract.Company, contract.Service, contract.SenderDomains,
                contract.IsActive, contract.StartDate, contract.EndDate, contract.Price, contract.BillingFrequency,
                contract.CommitmentEndDate, contract.RenewalType, contract.CancellationMethod,
                contract.CancellationNoticeDays, contract.ConceptId, conceptName, contract.Notes, billing,
                versions.Select(ToDto).ToList());
        }

        public async Task<Guid> CreateAsync(Guid userId, ContractRequest request, CancellationToken ct)
        {
            var contract = new Contract { UserId = userId, CreatedAt = clock.UtcNow };
            await ApplyAsync(userId, contract, request, ct);
            db.Contracts.Add(contract);
            await db.SaveChangesAsync(ct);
            return contract.Id;
        }

        public async Task UpdateAsync(Guid userId, Guid id, ContractRequest request, CancellationToken ct)
        {
            var contract = await FindAsync(userId, id, ct);
            await ApplyAsync(userId, contract, request, ct);
            contract.UpdatedAt = clock.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        public async Task DeleteAsync(Guid userId, Guid id, CancellationToken ct)
        {
            var contract = await FindAsync(userId, id, ct);
            db.Contracts.Remove(contract);
            await db.SaveChangesAsync(ct);
        }

        public async Task<Guid> UploadAsync(Guid userId, Guid contractId, ContractFile file, CancellationToken ct)
        {
            var contract = await FindAsync(userId, contractId, ct);
            if (file.Content.Length == 0) throw new BusinessRuleException("El archivo está vacío.");
            if (file.Content.Length > ContractDocument.MaxContentBytes)
                throw new BusinessRuleException("El archivo no puede pasar de 5 MB.");
            var isPdf = file.FileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
                || file.ContentType == "application/pdf";
            var isText = file.FileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
                || file.ContentType.StartsWith("text/plain", StringComparison.OrdinalIgnoreCase);
            if (!isPdf && !isText) throw new BusinessRuleException("Solo se admiten archivos PDF o de texto (.txt).");
            if (isPdf && !file.Content.AsSpan(0, Math.Min(5, file.Content.Length)).SequenceEqual("%PDF-"u8))
                throw new BusinessRuleException("El archivo no parece un PDF válido.");
            var text = ContractText.Normalize(isPdf ? ContractText.FromPdf(file.Content) : Encoding.UTF8.GetString(file.Content));
            if (text.Length == 0)
                throw new BusinessRuleException("No se pudo leer texto del archivo. Si es un PDF escaneado, súbelo en otro formato.");
            var hash = ContractText.Hash(text);
            if (await db.ContractVersions.AnyAsync(item => item.ContractId == contract.Id && item.ContentHash == hash, ct))
                throw new BusinessRuleException("Este documento ya está guardado en el contrato.");
            var fileName = Path.GetFileName(file.FileName);
            var version = new ContractVersion
            {
                UserId = userId,
                ContractId = contract.Id,
                Source = "manual",
                Subject = Limit(fileName, ContractVersion.SubjectMaxLength),
                ReceivedAt = clock.UtcNow,
                ContentHash = hash,
                Text = text,
                Status = ContractVersionStatus.PendingExplanation,
                RetryAt = clock.UtcNow.Add(ExplanationLease)
            };
            version.Documents.Add(new ContractDocument
            {
                Kind = "upload",
                FileName = Limit(fileName, ContractDocument.FileNameMaxLength) ?? "documento",
                ContentType = isPdf ? "application/pdf" : "text/plain; charset=utf-8",
                Content = file.Content,
                Size = file.Content.Length
            });
            db.ContractVersions.Add(version);
            await db.SaveChangesAsync(ct);
            return version.Id;
        }

        public async Task<ContractFile> DownloadAsync(Guid userId, Guid documentId, CancellationToken ct)
        {
            var document = await db.ContractDocuments.AsNoTracking()
                .Where(item => item.Id == documentId && item.Version!.UserId == userId)
                .Select(item => new ContractFile(item.FileName, item.ContentType, item.Content))
                .FirstOrDefaultAsync(ct);
            return document ?? throw new NotFoundException("No se encontró el documento.");
        }

        public async Task<IReadOnlyList<ContractVersionDto>> PendingAsync(Guid userId, CancellationToken ct)
        {
            var versions = await VersionsQuery(userId).Where(item => item.Status == ContractVersionStatus.PendingMatch)
                .OrderByDescending(item => item.ReceivedAt).ToListAsync(ct);
            return versions.Select(ToDto).ToList();
        }

        public async Task AssignAsync(Guid userId, Guid versionId, Guid contractId, CancellationToken ct)
        {
            var version = await PendingVersionAsync(userId, versionId, ct);
            var contract = await FindAsync(userId, contractId, ct);
            await AttachAsync(version, contract, ct);
            await db.SaveChangesAsync(ct);
        }

        public async Task<Guid> CreateFromPendingAsync(
            Guid userId, Guid versionId, ContractPendingCreateRequest request, CancellationToken ct)
        {
            var version = await PendingVersionAsync(userId, versionId, ct);
            var company = request.Company?.Trim();
            if (string.IsNullOrEmpty(company) || company.Length > Contract.CompanyMaxLength)
                throw new BusinessRuleException("Escribe el nombre de la empresa (máximo 150 caracteres).");
            var contract = new Contract
            {
                UserId = userId,
                Company = company,
                Service = Limit(request.Service?.Trim(), Contract.ServiceMaxLength),
                CreatedAt = clock.UtcNow
            };
            db.Contracts.Add(contract);
            await AttachAsync(version, contract, ct);
            await db.SaveChangesAsync(ct);
            return contract.Id;
        }

        public async Task DismissPendingAsync(Guid userId, Guid versionId, CancellationToken ct)
        {
            var version = await PendingVersionAsync(userId, versionId, ct);
            db.ContractVersions.Remove(version);
            await db.SaveChangesAsync(ct);
        }

        public async Task RequestExplanationAsync(Guid userId, Guid versionId, CancellationToken ct)
        {
            var updated = await db.ContractVersions
                .Where(item => item.Id == versionId && item.UserId == userId && item.ContractId != null
                    && (item.Status == ContractVersionStatus.Stored || item.Status == ContractVersionStatus.Failed
                        || item.Status == ContractVersionStatus.PendingExplanation))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.Status, ContractVersionStatus.PendingExplanation)
                    .SetProperty(item => item.Attempts, 0)
                    .SetProperty(item => item.RetryAt, clock.UtcNow.Add(ExplanationLease))
                    .SetProperty(item => item.LastError, (string?)null), ct);
            if (updated == 0) throw new NotFoundException("No se encontró el documento del contrato o ya está explicado.");
        }

        public async Task MarkReadAsync(Guid userId, Guid versionId, CancellationToken ct)
        {
            var updated = await db.ContractVersions.Where(item => item.Id == versionId && item.UserId == userId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.ReadAt, clock.UtcNow), ct);
            if (updated == 0) throw new NotFoundException("No se encontró el documento del contrato.");
        }

        public async Task<IReadOnlyList<ContractNoticeDto>> NoticesAsync(Guid userId, CancellationToken ct)
        {
            var items = await db.ContractVersions.AsNoTracking()
                .Where(item => item.UserId == userId && item.ReadAt == null && item.ContractId != null
                    && (item.Status == ContractVersionStatus.Explained || item.Status == ContractVersionStatus.Stored))
                .Select(item => new
                {
                    item.Id, ContractId = item.ContractId!.Value, item.Contract!.Company, item.Status, item.Subject,
                    item.Summary, item.MoneyImpact,
                    item.ImpactAmount, item.ActionDescription, item.ActionDeadline, item.EffectiveDate, item.ReceivedAt
                }).ToListAsync(ct);
            return items
                .Select(item => new ContractNoticeDto(item.Id, item.ContractId, item.Company, item.Status, item.Subject,
                    item.Status == ContractVersionStatus.Explained
                        && (item.MoneyImpact != "none" || item.ActionDeadline is not null) ? "money" : "info",
                    item.Summary, item.MoneyImpact, item.ImpactAmount, item.ActionDescription, item.ActionDeadline,
                    item.EffectiveDate, DateTime.SpecifyKind(item.ReceivedAt, DateTimeKind.Utc)))
                .OrderBy(item => item.Severity == "money" ? 0 : 1)
                .ThenBy(item => item.ActionDeadline ?? DateOnly.MaxValue)
                .ThenByDescending(item => item.ReceivedAt)
                .ToList();
        }

        private async Task AttachAsync(ContractVersion version, Contract contract, CancellationToken ct)
        {
            if (await db.ContractVersions.AnyAsync(
                    item => item.ContractId == contract.Id && item.ContentHash == version.ContentHash, ct))
            {
                db.ContractVersions.Remove(version);
                return;
            }
            version.ContractId = contract.Id;
            version.Contract = contract;
            version.Status = ContractVersionStatus.PendingExplanation;
            version.Attempts = 0;
            version.RetryAt = null;
            version.LastError = null;
            var (domain, _) = ContractText.ParseSender(version.Sender);
            if (domain is null) return;
            var domains = ContractText.Domains(contract.SenderDomains).ToList();
            if (domains.Any(value => ContractText.DomainMatches(domain, value))) return;
            domains.Add(domain);
            var joined = string.Join(", ", domains);
            if (joined.Length <= Contract.SenderDomainsMaxLength) contract.SenderDomains = joined;
        }

        private async Task ApplyAsync(Guid userId, Contract contract, ContractRequest request, CancellationToken ct)
        {
            var company = request.Company?.Trim();
            if (string.IsNullOrEmpty(company) || company.Length > Contract.CompanyMaxLength)
                throw new BusinessRuleException("Escribe el nombre de la empresa (máximo 150 caracteres).");
            if (request.Service?.Trim().Length > Contract.ServiceMaxLength)
                throw new BusinessRuleException("El servicio no puede pasar de 150 caracteres.");
            var domains = string.Join(", ", ContractText.Domains(request.SenderDomains));
            if (domains.Length > Contract.SenderDomainsMaxLength)
                throw new BusinessRuleException("Hay demasiados dominios de remitente.");
            if (request.Price is < 0 or >= 1_000_000) throw new BusinessRuleException("El precio no es válido.");
            if (request.BillingFrequency is not null && !Frequencies.Contains(request.BillingFrequency))
                throw new BusinessRuleException("La frecuencia de pago no es válida.");
            if (request.RenewalType is not null && !Renewals.Contains(request.RenewalType))
                throw new BusinessRuleException("El tipo de renovación no es válido.");
            if (request.CancellationNoticeDays is < 0 or > 365)
                throw new BusinessRuleException("Los días de preaviso deben estar entre 0 y 365.");
            if (request.StartDate is { } start && request.EndDate is { } end && end < start)
                throw new BusinessRuleException("La fecha de fin no puede ser anterior a la de inicio.");
            if (request.CancellationMethod?.Trim().Length > Contract.CancellationMethodMaxLength)
                throw new BusinessRuleException("La forma de baja no puede pasar de 300 caracteres.");
            if (request.Notes?.Trim().Length > Contract.NotesMaxLength)
                throw new BusinessRuleException("Las notas no pueden pasar de 1000 caracteres.");
            if (request.ConceptId is { } conceptId
                && !await db.Concepts.AnyAsync(item => item.Id == conceptId && item.UserId == userId, ct))
                throw new BusinessRuleException("El concepto seleccionado no existe.");
            contract.Company = company;
            contract.Service = Blank(request.Service);
            contract.SenderDomains = domains.Length == 0 ? null : domains;
            contract.IsActive = request.IsActive;
            contract.StartDate = request.StartDate;
            contract.EndDate = request.EndDate;
            contract.Price = request.Price is { } price ? Math.Round(price, 2) : null;
            contract.BillingFrequency = request.BillingFrequency;
            contract.CommitmentEndDate = request.CommitmentEndDate;
            contract.RenewalType = request.RenewalType;
            contract.CancellationMethod = Blank(request.CancellationMethod);
            contract.CancellationNoticeDays = request.CancellationNoticeDays;
            contract.ConceptId = request.ConceptId;
            contract.Notes = Blank(request.Notes);
        }

        private async Task<Contract> FindAsync(Guid userId, Guid id, CancellationToken ct) =>
            await db.Contracts.FirstOrDefaultAsync(item => item.Id == id && item.UserId == userId, ct)
                ?? throw new NotFoundException("No se encontró el contrato.");

        private async Task<ContractVersion> PendingVersionAsync(Guid userId, Guid versionId, CancellationToken ct) =>
            await db.ContractVersions.FirstOrDefaultAsync(item => item.Id == versionId && item.UserId == userId
                && item.Status == ContractVersionStatus.PendingMatch, ct)
                ?? throw new NotFoundException("No se encontró el correo pendiente.");

        private IQueryable<VersionRow> VersionsQuery(Guid userId) =>
            db.ContractVersions.AsNoTracking().Where(item => item.UserId == userId).Select(item => new VersionRow
            {
                Id = item.Id, ContractId = item.ContractId, Source = item.Source, Subject = item.Subject,
                Sender = item.Sender, SuggestedCompany = item.SuggestedCompany, ReceivedAt = item.ReceivedAt,
                Status = item.Status, LastError = item.LastError, DocumentType = item.DocumentType,
                Summary = item.Summary, ChangesJson = item.ChangesJson, EffectiveDate = item.EffectiveDate,
                MoneyImpact = item.MoneyImpact, ImpactAmount = item.ImpactAmount, ActionType = item.ActionType,
                ActionDescription = item.ActionDescription, ActionDeadline = item.ActionDeadline,
                ExplainedAt = item.ExplainedAt, ReadAt = item.ReadAt, ReminderId = item.ReminderId,
                Documents = item.Documents.OrderBy(document => document.Kind).Select(document =>
                    new ContractDocumentDto(document.Id, document.Kind, document.FileName, document.ContentType, document.Size))
                    .ToList()
            });

        private static ContractVersionDto ToDto(VersionRow item) => new(item.Id, item.ContractId, item.Source,
            item.Subject, item.Sender, item.SuggestedCompany, DateTime.SpecifyKind(item.ReceivedAt, DateTimeKind.Utc),
            item.Status, item.LastError, item.DocumentType, item.Summary, ContractExplainer.Changes(item.ChangesJson),
            item.EffectiveDate, item.MoneyImpact, item.ImpactAmount, item.ActionType, item.ActionDescription,
            item.ActionDeadline, Utc(item.ExplainedAt), Utc(item.ReadAt), item.ReminderId, item.Documents);

        private async Task<Dictionary<Guid, string>> ConceptNamesAsync(
            Guid userId, IEnumerable<Guid?> ids, CancellationToken ct)
        {
            var list = ids.Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList();
            if (list.Count == 0) return [];
            return await db.Concepts.AsNoTracking().Where(item => item.UserId == userId && list.Contains(item.Id))
                .ToDictionaryAsync(item => item.Id, item => item.Name, ct);
        }

        private static DateTime? Utc(DateTime? value) =>
            value is { } date ? DateTime.SpecifyKind(date, DateTimeKind.Utc) : null;

        private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        private static string? Limit(string? value, int length) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Length <= length ? value : value[..length];

        private sealed class VersionRow
        {
            public Guid Id { get; init; }
            public Guid? ContractId { get; init; }
            public string Source { get; init; } = string.Empty;
            public string? Subject { get; init; }
            public string? Sender { get; init; }
            public string? SuggestedCompany { get; init; }
            public DateTime ReceivedAt { get; init; }
            public string Status { get; init; } = string.Empty;
            public string? LastError { get; init; }
            public string? DocumentType { get; init; }
            public string? Summary { get; init; }
            public string? ChangesJson { get; init; }
            public DateOnly? EffectiveDate { get; init; }
            public string MoneyImpact { get; init; } = "unknown";
            public decimal? ImpactAmount { get; init; }
            public string? ActionType { get; init; }
            public string? ActionDescription { get; init; }
            public DateOnly? ActionDeadline { get; init; }
            public DateTime? ExplainedAt { get; init; }
            public DateTime? ReadAt { get; init; }
            public Guid? ReminderId { get; init; }
            public List<ContractDocumentDto> Documents { get; init; } = [];
        }
    }
}
