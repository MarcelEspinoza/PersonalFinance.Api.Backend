using Microsoft.EntityFrameworkCore;
using PersonalFinance.Api.Common.Exceptions;
using PersonalFinance.Api.Common.Interfaces;
using PersonalFinance.Api.Features.Ledger.Common;
using PersonalFinance.Domain.Ledger.Entities;
using PersonalFinance.Domain.Ledger.Enums;
using PersonalFinance.Domain.Settlements;
using PersonalFinance.Domain.Settlements.Entities;

namespace PersonalFinance.Api.Features.Settlements
{
    public interface ISettlementService
    {
        Task<IReadOnlyList<SettlementPersonDto>> GetPeopleAsync(Guid userId, CancellationToken ct);
        Task<SettlementPersonDto> SavePersonAsync(Guid userId, Guid? id, SavePersonDto dto, CancellationToken ct);
        Task<IReadOnlyList<SettlementRecurringLineDto>> GetRecurringLinesAsync(Guid userId, Guid personId, CancellationToken ct);
        Task<SettlementRecurringLineDto> SaveRecurringLineAsync(
            Guid userId, Guid personId, Guid? lineId, SaveRecurringLineDto dto, CancellationToken ct);
        Task DeleteRecurringLineAsync(Guid userId, Guid personId, Guid lineId, CancellationToken ct);
        Task<IReadOnlyList<SettlementSummaryDto>> ListAsync(Guid userId, CancellationToken ct);
        Task<SettlementDetailDto> GetAsync(Guid userId, Guid id, CancellationToken ct);
        Task<IReadOnlyList<SettlementLoanOptionDto>> GetLoanOptionsAsync(Guid userId, CancellationToken ct);
        Task<SettlementDetailDto> CreateAsync(Guid userId, CreateSettlementDto dto, CancellationToken ct);
        Task<SettlementDetailDto> UpdateAsync(Guid userId, Guid id, UpdateSettlementDto dto, CancellationToken ct);
        Task<SettlementDetailDto> LinkLoanAsync(Guid userId, Guid id, Guid? loanId, CancellationToken ct);
        Task<SettlementDetailDto> CloseLinkedLoanAsync(Guid userId, Guid id, string resolution, CancellationToken ct);
        Task DeleteAsync(Guid userId, Guid id, CancellationToken ct);
        Task<SettlementDetailDto> AddLineAsync(Guid userId, Guid id, SaveLineDto dto, CancellationToken ct);
        Task<SettlementDetailDto> UpdateLineAsync(Guid userId, Guid id, Guid lineId, SaveLineDto dto, CancellationToken ct);
        Task<SettlementDetailDto> DeleteLineAsync(Guid userId, Guid id, Guid lineId, CancellationToken ct);
        Task<SettlementDetailDto> AddFromEntryAsync(Guid userId, Guid id, AddFromEntryDto dto, CancellationToken ct);
        Task<SettlementDetailDto> AssignEntryAsync(Guid userId, AssignEntryDto dto, CancellationToken ct);
        Task<IReadOnlyList<SettlementCandidateDto>> GetCandidatesAsync(Guid userId, Guid id, CancellationToken ct);
        Task<IReadOnlyList<SettlementCandidateDto>> GetPaymentCandidatesAsync(Guid userId, Guid id, CancellationToken ct);
        Task<SettlementDetailDto> LinkPaymentAsync(Guid userId, Guid id, Guid entryId, CancellationToken ct);
        Task<SettlementDetailDto> RecordPaymentAsync(Guid userId, Guid id, RecordSettlementPaymentDto dto, CancellationToken ct);
        Task<IReadOnlyList<SettlementCandidateDto>> GetLineEntryCandidatesAsync(Guid userId, Guid id, CancellationToken ct);
        Task<SettlementCandidateDto> ValidateLineEntryLinkAsync(Guid userId, Guid id, Guid lineId, Guid entryId, CancellationToken ct);
        Task<SettlementDetailDto> LinkLineEntryAsync(Guid userId, Guid id, Guid lineId, Guid? entryId, CancellationToken ct);
        Task<SettlementDetailDto> MarkSentAsync(Guid userId, Guid id, CancellationToken ct);
        Task<SettlementDetailDto> MarkSentAsync(Guid userId, Guid id, DateOnly? expectedDate, CancellationToken ct);
        Task<SettlementDetailDto> MarkPaidAsync(Guid userId, Guid id, CancellationToken ct);
        Task<SettlementDetailDto> CarryOverAsync(Guid userId, Guid id, CancellationToken ct);
        Task<SettlementDetailDto> ReopenAsync(Guid userId, Guid id, CancellationToken ct);
    }

    /// <summary>
    /// Gestiona las cuentas de gastos compartidos: qué gastos le corresponden a
    /// cada persona, cuánto ha pagado ya y el mensaje que se le manda.
    /// </summary>
    public sealed class SettlementService : ISettlementService
    {
        private readonly IAppDbContext _db;
        private readonly IClock _clock;
        private readonly PeriodProvisioner _provisioner;

        public SettlementService(IAppDbContext db, IClock clock, PeriodProvisioner provisioner)
        {
            _db = db;
            _clock = clock;
            _provisioner = provisioner;
        }

        public async Task<IReadOnlyList<SettlementPersonDto>> GetPeopleAsync(Guid userId, CancellationToken ct)
        {
            var people = await _db.Counterparties
                .Where(c => c.UserId == userId && c.IsActive)
                .OrderBy(c => c.Name)
                .ToListAsync(ct);

            var openByPerson = await _db.Settlements
                .Where(s => s.UserId == userId && s.Status == SettlementStatus.Draft)
                .GroupBy(s => s.CounterpartyId)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToListAsync(ct);

            var recurringByPerson = await RecurringLineDtosAsync(userId, people.Select(c => c.Id), ct);

            return people
                .Select(c => new SettlementPersonDto(
                    c.Id,
                    c.Name,
                    c.PhoneNumber,
                    openByPerson.FirstOrDefault(o => o.Key == c.Id)?.Count ?? 0,
                    c.BankName,
                    recurringByPerson.TryGetValue(c.Id, out var recurring)
                        ? recurring
                        : Array.Empty<SettlementRecurringLineDto>()))
                .ToList();
        }

        public async Task<SettlementPersonDto> SavePersonAsync(
            Guid userId, Guid? id, SavePersonDto dto, CancellationToken ct)
        {
            var name = (dto.Name ?? string.Empty).Trim();
            if (name.Length == 0)
                throw new BusinessRuleException("La persona necesita un nombre.");

            Counterparty person;
            if (id is { } personId)
            {
                person = await _db.Counterparties
                    .FirstOrDefaultAsync(c => c.Id == personId && c.UserId == userId, ct)
                    ?? throw new NotFoundException("No encuentro esa persona.");
                person.Name = name;
            }
            else
            {
                var existing = await _db.Counterparties
                    .FirstOrDefaultAsync(c => c.UserId == userId && c.Name == name, ct);

                if (existing is null)
                {
                    person = new Counterparty { UserId = userId, Name = name, IsActive = true };
                    _db.Counterparties.Add(person);
                }
                else
                {
                    person = existing;
                    person.IsActive = true;
                }
            }

            person.PhoneNumber = NormalizePhone(dto.PhoneNumber);
            person.BankName = CleanBankName(dto.BankName);
            await _db.SaveChangesAsync(ct);

            var recurringByPerson = await RecurringLineDtosAsync(userId, new[] { person.Id }, ct);
            return new SettlementPersonDto(
                person.Id, person.Name, person.PhoneNumber, 0, person.BankName,
                recurringByPerson.TryGetValue(person.Id, out var recurring)
                    ? recurring
                    : Array.Empty<SettlementRecurringLineDto>());
        }

        public async Task<IReadOnlyList<SettlementRecurringLineDto>> GetRecurringLinesAsync(
            Guid userId, Guid personId, CancellationToken ct)
        {
            await EnsurePersonAsync(userId, personId, ct);
            var byPerson = await RecurringLineDtosAsync(userId, new[] { personId }, ct);
            return byPerson.TryGetValue(personId, out var lines) ? lines : Array.Empty<SettlementRecurringLineDto>();
        }

        public async Task<SettlementRecurringLineDto> SaveRecurringLineAsync(
            Guid userId, Guid personId, Guid? lineId, SaveRecurringLineDto dto, CancellationToken ct)
        {
            await EnsurePersonAsync(userId, personId, ct);

            var kind = ParseKind(dto.Kind);
            if (kind is not (SettlementLineKind.Charge or SettlementLineKind.Deduction))
                throw new BusinessRuleException("Un cargo fijo solo puede sumar o restar.");
            var amount = Round(Math.Abs(dto.Amount));
            if (amount <= 0m)
                throw new BusinessRuleException("El importe tiene que ser mayor que cero.");
            var description = CleanDescription(dto.Description);
            if (dto.ConceptId is { } conceptId)
                await LedgerGuards.EnsureConceptBelongsToUserAsync(_db, userId, conceptId, ct);

            var existing = await _db.CounterpartyRecurringLines
                .Where(line => line.UserId == userId && line.CounterpartyId == personId)
                .ToListAsync(ct);

            CounterpartyRecurringLine recurring;
            if (lineId is { } id)
            {
                recurring = existing.FirstOrDefault(line => line.Id == id)
                    ?? throw new NotFoundException("No encuentro ese cargo fijo.");
                recurring.UpdatedAt = _clock.UtcNow;
            }
            else
            {
                recurring = new CounterpartyRecurringLine
                {
                    UserId = userId,
                    CounterpartyId = personId,
                    SortOrder = existing.Count == 0 ? 0 : existing.Max(line => line.SortOrder) + 1,
                    CreatedAt = _clock.UtcNow
                };
            }

            if (existing.Any(line => line.Id != recurring.Id && line.Kind == kind
                && SameDescription(line.Description, description)))
                throw new BusinessRuleException("Esta persona ya tiene un cargo fijo con esa descripción.");

            recurring.Kind = kind;
            recurring.Description = description;
            recurring.Amount = amount;
            recurring.ConceptId = dto.ConceptId;
            recurring.IsActive = dto.IsActive ?? recurring.IsActive;
            if (lineId is null)
                _db.CounterpartyRecurringLines.Add(recurring);
            await _db.SaveChangesAsync(ct);

            var byPerson = await RecurringLineDtosAsync(userId, new[] { personId }, ct);
            return byPerson[personId].First(line => line.Id == recurring.Id);
        }

        public async Task DeleteRecurringLineAsync(Guid userId, Guid personId, Guid lineId, CancellationToken ct)
        {
            var recurring = await _db.CounterpartyRecurringLines
                .FirstOrDefaultAsync(line => line.Id == lineId
                    && line.UserId == userId
                    && line.CounterpartyId == personId, ct)
                ?? throw new NotFoundException("No encuentro ese cargo fijo.");

            _db.CounterpartyRecurringLines.Remove(recurring);
            await _db.SaveChangesAsync(ct);
        }

        public async Task<IReadOnlyList<SettlementSummaryDto>> ListAsync(Guid userId, CancellationToken ct)
        {
            var settlements = await _db.Settlements
                .Include(s => s.Lines)
                .Where(s => s.UserId == userId)
                .OrderByDescending(s => s.PeriodEnd)
                .ThenByDescending(s => s.CreatedAt)
                .ToListAsync(ct);

            if (await AutoLinkRecurringLinesAsync(userId, settlements, ct))
                await _db.SaveChangesAsync(ct);

            var names = await PersonNamesAsync(userId, ct);
            var loansById = await LoadLinkedLoansAsync(
                userId,
                settlements.Where(s => s.LinkedLoanId.HasValue).Select(s => s.LinkedLoanId!.Value),
                ct);

            return settlements
                .Select(s => new SettlementSummaryDto(
                    s.Id,
                    s.CounterpartyId,
                    names.TryGetValue(s.CounterpartyId, out var name) ? name : "Sin nombre",
                    s.Title,
                    s.PeriodStart,
                    s.PeriodEnd,
                    s.Status.ToString(),
                    SettlementMessageBuilder.Totals(s, EffectiveLoanBalance(s, loansById)).Pending,
                    s.Lines.Count + (EffectiveLoanBalance(s, loansById) > 0m ? 1 : 0),
                    s.SentAt))
                .ToList();
        }

        public async Task<SettlementDetailDto> GetAsync(Guid userId, Guid id, CancellationToken ct)
        {
            var settlement = await LoadAsync(userId, id, ct);
            if (await AutoLinkRecurringLinesAsync(userId, new[] { settlement }, ct))
                await _db.SaveChangesAsync(ct);

            return await ToDetailAsync(userId, settlement, ct);
        }

        public async Task<IReadOnlyList<SettlementLoanOptionDto>> GetLoanOptionsAsync(
            Guid userId, CancellationToken ct)
        {
            var loans = await _db.Loans
                .Where(loan => loan.UserId == userId
                    && loan.Type == PersonalFinance.Api.Models.Enums.LoanType.Received)
                .OrderBy(loan => loan.Name)
                .ToListAsync(ct);

            return loans
                .Select(loan => new SettlementLoanOptionDto(
                    loan.Id,
                    loan.Name,
                    GetActiveLoanBalance(loan),
                    loan.ArchivedAt.HasValue ? "archived" : loan.Status))
                .ToList();
        }

        public async Task<SettlementDetailDto> CreateAsync(
            Guid userId, CreateSettlementDto dto, CancellationToken ct)
        {
            var person = await _db.Counterparties
                .FirstOrDefaultAsync(c => c.Id == dto.CounterpartyId && c.UserId == userId, ct)
                ?? throw new NotFoundException("No encuentro esa persona.");

            if (dto.PeriodEnd < dto.PeriodStart)
                throw new BusinessRuleException("La fecha final no puede ser anterior a la inicial.");

            var settlement = new Settlement
            {
                UserId = userId,
                CounterpartyId = person.Id,
                Title = string.IsNullOrWhiteSpace(dto.Title)
                    ? DefaultTitle(dto.PeriodStart, dto.PeriodEnd)
                    : dto.Title.Trim(),
                PeriodStart = dto.PeriodStart,
                PeriodEnd = dto.PeriodEnd,
                CarriedOverAmount = dto.CarriedOverAmount ?? 0m,
                LinkedLoanId = await FindPreviousLinkedLoanIdAsync(userId, person.Id, ct),
                ClosingNote = string.IsNullOrWhiteSpace(dto.ClosingNote)
                    ? "Si hay algo que no se entienda o hay dudas, me avisas."
                    : dto.ClosingNote.Trim(),
                CreatedAt = _clock.UtcNow
            };

            _db.Settlements.Add(settlement);
            await AddRecurringLinesAsync(userId, settlement, ct);
            await _db.SaveChangesAsync(ct);

            if (await AutoLinkRecurringLinesAsync(userId, new[] { settlement }, ct))
                await _db.SaveChangesAsync(ct);

            return await ToDetailAsync(userId, settlement, ct);
        }

        public async Task<SettlementDetailDto> UpdateAsync(
            Guid userId, Guid id, UpdateSettlementDto dto, CancellationToken ct)
        {
            var settlement = await LoadAsync(userId, id, ct);

            if (dto.Title is { } title && !string.IsNullOrWhiteSpace(title))
                settlement.Title = title.Trim();
            if (dto.PeriodStart is { } start) settlement.PeriodStart = start;
            if (dto.PeriodEnd is { } end) settlement.PeriodEnd = end;
            if (dto.CarriedOverAmount is { } carried) settlement.CarriedOverAmount = carried;
            if (dto.ClosingNote is not null)
                settlement.ClosingNote = string.IsNullOrWhiteSpace(dto.ClosingNote) ? null : dto.ClosingNote.Trim();
            if (dto.ExpectedDate is { } expected) settlement.ExpectedDate = expected;

            if (settlement.PeriodEnd < settlement.PeriodStart)
                throw new BusinessRuleException("La fecha final no puede ser anterior a la inicial.");

            settlement.UpdatedAt = _clock.UtcNow;
            await _db.SaveChangesAsync(ct);

            return await ToDetailAsync(userId, settlement, ct);
        }

        public async Task<SettlementDetailDto> LinkLoanAsync(
            Guid userId, Guid id, Guid? loanId, CancellationToken ct)
        {
            var settlement = await LoadEditableAsync(userId, id, ct);
            if (settlement.IsExpenseReimbursement)
                throw new BusinessRuleException("Los anticipos de gastos compartidos no se mezclan con préstamos recibidos.");
            if (loanId.HasValue)
            {
                var loan = await _db.Loans.FirstOrDefaultAsync(
                    candidate => candidate.Id == loanId.Value
                        && candidate.UserId == userId
                        && candidate.Type == PersonalFinance.Api.Models.Enums.LoanType.Received,
                    ct);
                if (loan is null)
                    throw new NotFoundException("No encuentro ese préstamo recibido.");

                settlement.LinkedLoanId = loan.Id;
                settlement.LinkedLoanBalanceSnapshot = null;
            }
            else
            {
                settlement.LinkedLoanId = null;
                settlement.LinkedLoanBalanceSnapshot = null;
            }

            settlement.UpdatedAt = _clock.UtcNow;
            await _db.SaveChangesAsync(ct);
            return await ToDetailAsync(userId, settlement, ct);
        }

        public async Task<SettlementDetailDto> CloseLinkedLoanAsync(
            Guid userId, Guid id, string resolution, CancellationToken ct)
        {
            var settlement = await LoadAsync(userId, id, ct);
            if (!settlement.LinkedLoanId.HasValue)
                throw new BusinessRuleException("Esta liquidación no tiene un préstamo asociado.");

            var loan = await _db.Loans.FirstOrDefaultAsync(
                candidate => candidate.Id == settlement.LinkedLoanId.Value && candidate.UserId == userId,
                ct);
            if (loan is null)
                throw new NotFoundException("No encuentro el préstamo asociado.");

            switch ((resolution ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "settled":
                    loan.OutstandingAmount = 0m;
                    loan.Status = "paid";
                    break;
                case "cancelled":
                    loan.OutstandingAmount = 0m;
                    loan.Status = "cancelled";
                    break;
                default:
                    throw new BusinessRuleException("Indica si la deuda se saldó o se canceló.");
            }

            settlement.UpdatedAt = _clock.UtcNow;
            await _db.SaveChangesAsync(ct);
            return await ToDetailAsync(userId, settlement, ct);
        }

        public async Task DeleteAsync(Guid userId, Guid id, CancellationToken ct)
        {
            var settlement = await LoadAsync(userId, id, ct);
            var entryIds = settlement.Lines
                .Where(line => line.LedgerEntryId != null)
                .Select(line => line.LedgerEntryId!.Value)
                .ToList();
            settlement.Lines.Clear();
            await SettlementEntryCoverage.RefreshAsync(_db, settlement, ct, entryIds);
            _db.Settlements.Remove(settlement);
            await _db.SaveChangesAsync(ct);
        }

        public async Task<SettlementDetailDto> AddLineAsync(
            Guid userId, Guid id, SaveLineDto dto, CancellationToken ct)
        {
            var settlement = await LoadEditableAsync(userId, id, ct);
            await EnsureOwnEntryAsync(userId, dto.LedgerEntryId, ct);
            var line = BuildLine(settlement, dto);
            await SettlementEntryCoverage.AllocateAsync(_db, userId, line, ct);
            settlement.Lines.Add(line);
            _db.SettlementLines.Add(line);
            settlement.UpdatedAt = _clock.UtcNow;
            await SettlementEntryCoverage.RefreshAsync(_db, settlement, ct);
            await _db.SaveChangesAsync(ct);

            return await ToDetailAsync(userId, settlement, ct);
        }

        public async Task<SettlementDetailDto> UpdateLineAsync(
            Guid userId, Guid id, Guid lineId, SaveLineDto dto, CancellationToken ct)
        {
            var settlement = await LoadEditableAsync(userId, id, ct);
            var line = settlement.Lines.FirstOrDefault(l => l.Id == lineId)
                ?? throw new NotFoundException("No encuentro esa línea.");
            var previousEntryIds = line.LedgerEntryId is { } previousId
                ? new[] { previousId }
                : Array.Empty<Guid>();
            if (dto.LedgerEntryId != line.LedgerEntryId)
                await EnsureOwnEntryAsync(userId, dto.LedgerEntryId, ct);

            line.Kind = ParseKind(dto.Kind);
            line.Description = CleanDescription(dto.Description);
            line.Amount = Round(Math.Abs(dto.Amount));
            line.FullAmount = dto.FullAmount is { } full ? Round(Math.Abs(full)) : null;
            line.LedgerEntryId = dto.LedgerEntryId;
            if (previousEntryIds.FirstOrDefault() != dto.LedgerEntryId)
                line.AllocatesPendingEntry = false;
            await SettlementEntryCoverage.AllocateAsync(_db, userId, line, ct);

            settlement.UpdatedAt = _clock.UtcNow;
            await SettlementEntryCoverage.RefreshAsync(_db, settlement, ct, previousEntryIds);
            await _db.SaveChangesAsync(ct);

            return await ToDetailAsync(userId, settlement, ct);
        }

        public async Task<SettlementDetailDto> DeleteLineAsync(
            Guid userId, Guid id, Guid lineId, CancellationToken ct)
        {
            var settlement = await LoadEditableAsync(userId, id, ct);
            var line = settlement.Lines.FirstOrDefault(l => l.Id == lineId)
                ?? throw new NotFoundException("No encuentro esa línea.");
            var entryIds = line.LedgerEntryId is { } entryId ? new[] { entryId } : Array.Empty<Guid>();

            settlement.Lines.Remove(line);
            _db.SettlementLines.Remove(line);
            settlement.UpdatedAt = _clock.UtcNow;
            await SettlementEntryCoverage.RefreshAsync(_db, settlement, ct, entryIds);
            await _db.SaveChangesAsync(ct);

            return await ToDetailAsync(userId, settlement, ct);
        }

        public async Task<SettlementDetailDto> AddFromEntryAsync(
            Guid userId, Guid id, AddFromEntryDto dto, CancellationToken ct)
        {
            var settlement = await LoadEditableAsync(userId, id, ct);
            await AddEntryLineAsync(userId, settlement, dto.LedgerEntryId, dto.Kind, dto.SharePercent, dto.Amount, ct);
            await SettlementEntryCoverage.RefreshAsync(_db, settlement, ct);
            await _db.SaveChangesAsync(ct);

            return await ToDetailAsync(userId, settlement, ct);
        }

        public async Task<SettlementDetailDto> AssignEntryAsync(
            Guid userId, AssignEntryDto dto, CancellationToken ct)
        {
            var person = await _db.Counterparties
                .FirstOrDefaultAsync(c => c.Id == dto.CounterpartyId && c.UserId == userId, ct)
                ?? throw new NotFoundException("No encuentro esa persona.");

            var settlement = await _db.Settlements
                .Include(s => s.Lines)
                .Where(s => s.UserId == userId
                    && s.CounterpartyId == person.Id
                    && s.Status == SettlementStatus.Draft
                    && !s.IsExpenseReimbursement)
                .OrderByDescending(s => s.CreatedAt)
                .FirstOrDefaultAsync(ct);

            if (settlement is null)
            {
                var today = _clock.Today;
                var start = new DateOnly(today.Year, today.Month, 1);
                var end = start.AddMonths(1).AddDays(-1);

                settlement = new Settlement
                {
                    UserId = userId,
                    CounterpartyId = person.Id,
                    Title = DefaultTitle(start, end),
                    PeriodStart = start,
                    PeriodEnd = end,
                    LinkedLoanId = await FindPreviousLinkedLoanIdAsync(userId, person.Id, ct),
                    ClosingNote = "Si hay algo que no se entienda o hay dudas, me avisas.",
                    CreatedAt = _clock.UtcNow
                };
                _db.Settlements.Add(settlement);
                await AddRecurringLinesAsync(userId, settlement, ct);
            }

            await AddEntryLineAsync(userId, settlement, dto.LedgerEntryId, dto.Kind, dto.SharePercent, dto.Amount, ct);
            await SettlementEntryCoverage.RefreshAsync(_db, settlement, ct);
            await _db.SaveChangesAsync(ct);

            return await ToDetailAsync(userId, settlement, ct);
        }

        public async Task<IReadOnlyList<SettlementCandidateDto>> GetCandidatesAsync(
            Guid userId, Guid id, CancellationToken ct)
        {
            var settlement = await LoadAsync(userId, id, ct);

            var used = await _db.SettlementLines
                .Where(l => l.Settlement!.UserId == userId && l.LedgerEntryId != null)
                .Select(l => l.LedgerEntryId!.Value)
                .ToListAsync(ct);

            var entries = await _db.LedgerEntries
                .Include(e => e.Concept)
                .Where(e => e.UserId == userId
                    && !e.IsTransfer
                    && e.Status != EntryStatus.Skipped)
                .ToListAsync(ct);

            return entries
                .Where(e => InPeriod(e, settlement) && e.EffectiveAmount > 0m)
                .OrderBy(e => EffectiveDate(e))
                .Select(e => new SettlementCandidateDto(
                    e.Id,
                    EffectiveDate(e),
                    string.IsNullOrWhiteSpace(e.Description)
                        ? e.Concept?.Name ?? "Movimiento"
                        : e.Description!,
                    e.Concept?.Name ?? "Sin concepto",
                    Round(e.EffectiveAmount),
                    e.Direction == EntryDirection.In ? "In" : "Out",
                    e.Status == EntryStatus.Paid
                        ? used.Contains(e.Id)
                        : settlement.Lines.Any(line => line.LedgerEntryId == e.Id),
                    e.Status == EntryStatus.Paid))
                .ToList();
        }

        public async Task<IReadOnlyList<SettlementCandidateDto>> GetLineEntryCandidatesAsync(
            Guid userId, Guid id, CancellationToken ct)
        {
            var settlement = await LoadAsync(userId, id, ct);
            var ownTransferConcepts = _db.Accounts
                .Where(account => account.UserId == userId && account.TransferConceptId != null)
                .Select(account => account.TransferConceptId!.Value);
            var entries = await _db.LedgerEntries.AsNoTracking()
                .Include(entry => entry.Concept)
                .Where(entry => entry.UserId == userId && entry.Status != EntryStatus.Skipped
                    && entry.Period!.Status != PeriodStatus.Closed
                    && entry.DueDate >= settlement.PeriodStart && entry.DueDate <= settlement.PeriodEnd
                    && (!entry.IsTransfer || !ownTransferConcepts.Contains(entry.ConceptId)))
                .OrderBy(entry => entry.DueDate).ThenBy(entry => entry.Id)
                .ToListAsync(ct);
            var used = await _db.SettlementLines
                .Where(line => line.Settlement!.UserId == userId && line.LedgerEntryId != null
                    && (line.SettlementId == id || !line.AllocatesPendingEntry))
                .Select(line => line.LedgerEntryId!.Value).ToListAsync(ct);
            return entries.Where(entry => !used.Contains(entry.Id) && entry.EffectiveAmount > 0m)
                .Select(entry => new SettlementCandidateDto(
                    entry.Id, EffectiveDate(entry), entry.Description ?? entry.Concept?.Name ?? "Movimiento",
                    entry.Concept?.Name ?? "Sin concepto", Round(entry.EffectiveAmount),
                    entry.Direction == EntryDirection.In ? "In" : "Out", false, entry.Status == EntryStatus.Paid))
                .ToList();
        }

        public async Task<SettlementCandidateDto> ValidateLineEntryLinkAsync(
            Guid userId, Guid id, Guid lineId, Guid entryId, CancellationToken ct)
        {
            var settlement = await LoadAsync(userId, id, ct);
            var line = settlement.Lines.FirstOrDefault(line => line.Id == lineId)
                ?? throw new NotFoundException("No encuentro esa línea.");
            if (line.LedgerEntryId != null && line.LedgerEntryId != entryId)
                throw new BusinessRuleException("Desvincula el movimiento anterior antes de elegir otro.");
            var entry = await _db.LedgerEntries.AsNoTracking().Include(entry => entry.Concept)
                .Include(entry => entry.Period)
                .FirstOrDefaultAsync(entry => entry.Id == entryId && entry.UserId == userId, ct)
                ?? throw new NotFoundException("No encuentro ese movimiento.");
            if (entry.Status == EntryStatus.Skipped || entry.Period?.Status == PeriodStatus.Closed)
                throw new BusinessRuleException("Elige un movimiento no descartado de un mes abierto.");
            if (await _db.SettlementLines.AnyAsync(other =>
                other.Settlement!.UserId == userId && other.Id != line.Id && other.LedgerEntryId == entryId
                && (other.SettlementId == id || !other.AllocatesPendingEntry || entry.Status == EntryStatus.Paid), ct))
                throw new BusinessRuleException("Ese movimiento ya está vinculado a otra línea.");
            if (entry.IsTransfer && await _db.Accounts.AnyAsync(account =>
                account.UserId == userId && account.TransferConceptId == entry.ConceptId, ct))
                throw new BusinessRuleException("No se puede vincular un traspaso entre cuentas propias.");
            if (entry.Status == EntryStatus.Paid)
            {
                if (line.Kind == SettlementLineKind.Payment && entry.Direction != EntryDirection.In ||
                    line.Kind == SettlementLineKind.PaymentSent && entry.Direction != EntryDirection.Out ||
                    entry.ActualAmount is null || entry.ActualAmount < line.Amount)
                    throw new BusinessRuleException("El movimiento real no corresponde a esta línea.");
            }
            else
            {
                var validationLine = new SettlementLine
                {
                    Id = line.Id, SettlementId = id, LedgerEntryId = entryId,
                    Kind = line.Kind, Amount = line.Amount,
                    AllocatesPendingEntry = line.AllocatesPendingEntry
                };
                await SettlementEntryCoverage.AllocateAsync(_db, userId, validationLine, ct, allowPassthrough: true);
            }
            return new SettlementCandidateDto(entry.Id, EffectiveDate(entry),
                entry.Description ?? entry.Concept?.Name ?? "Movimiento", entry.Concept?.Name ?? "Sin concepto",
                entry.EffectiveAmount, entry.Direction == EntryDirection.In ? "In" : "Out", false,
                entry.Status == EntryStatus.Paid);
        }

        public async Task<SettlementDetailDto> LinkLineEntryAsync(
            Guid userId, Guid id, Guid lineId, Guid? entryId, CancellationToken ct)
        {
            var settlement = await LoadAsync(userId, id, ct);
            var line = settlement.Lines.FirstOrDefault(line => line.Id == lineId)
                ?? throw new NotFoundException("No encuentro esa línea.");
            var previousIds = line.LedgerEntryId is { } previousId ? new[] { previousId } : Array.Empty<Guid>();
            if (previousIds.Length > 0 && await _db.LedgerEntries.AnyAsync(entry =>
                entry.UserId == userId && previousIds.Contains(entry.Id) &&
                entry.Period!.Status == PeriodStatus.Closed, ct))
                throw new BusinessRuleException("El mes del movimiento está cerrado. Reábrelo antes de cambiar el vínculo.");
            if (entryId is { } sourceId)
                await ValidateLineEntryLinkAsync(userId, id, lineId, sourceId, ct);
            line.LedgerEntryId = entryId;
            await SettlementEntryCoverage.AllocateAsync(_db, userId, line, ct, allowPassthrough: true);
            await SettlementEntryCoverage.RefreshAsync(_db, settlement, ct, previousIds);
            settlement.UpdatedAt = _clock.UtcNow;
            await _db.SaveChangesAsync(ct);
            return await ToDetailAsync(userId, settlement, ct);
        }

        public async Task<IReadOnlyList<SettlementCandidateDto>> GetPaymentCandidatesAsync(
            Guid userId, Guid id, CancellationToken ct)
        {
            var settlement = await LoadAsync(userId, id, ct);
            if (settlement.Status == SettlementStatus.Closed)
                return Array.Empty<SettlementCandidateDto>();
            var remaining = SettlementForecast.Remaining(settlement);
            if (remaining == 0m) return Array.Empty<SettlementCandidateDto>();

            var direction = remaining > 0m ? EntryDirection.In : EntryDirection.Out;
            var used = _db.SettlementLines
                .Where(line => line.Settlement!.UserId == userId && line.LedgerEntryId != null)
                .Select(line => line.LedgerEntryId!.Value);
            var entries = await _db.LedgerEntries
                .AsNoTracking()
                .Include(entry => entry.Concept)
                .Where(entry => entry.UserId == userId
                    && entry.Status == EntryStatus.Paid &&
                    (!entry.IsTransfer || settlement.IsExpenseReimbursement && entry.Concept != null &&
                        entry.Concept.Name == SharedExpenseImport.ConceptName) && entry.AccountId != null
                    && entry.Direction == direction && entry.ActualAmount > 0m
                    && entry.ActualAmount <= Math.Abs(remaining)
                    && (entry.ValueDate ?? entry.DueDate) >= settlement.PeriodStart
                    && !used.Contains(entry.Id))
                .OrderByDescending(entry => entry.ActualAmount == Math.Abs(remaining))
                .ThenByDescending(entry => entry.ValueDate ?? entry.DueDate)
                .Take(100)
                .ToListAsync(ct);

            return entries
                .OrderBy(entry => Math.Abs(entry.ActualAmount!.Value - Math.Abs(remaining)))
                .ThenByDescending(EffectiveDate)
                .Select(entry => new SettlementCandidateDto(
                    entry.Id, EffectiveDate(entry),
                    entry.Description ?? entry.Concept?.Name ?? "Movimiento",
                    entry.Concept?.Name ?? "Sin categoría",
                    entry.ActualAmount!.Value, direction == EntryDirection.In ? "In" : "Out", false))
                .ToList();
        }

        public async Task<SettlementDetailDto> LinkPaymentAsync(
            Guid userId, Guid id, Guid entryId, CancellationToken ct)
        {
            var settlement = await LoadAsync(userId, id, ct);
            if (settlement.Status == SettlementStatus.Closed)
                throw new BusinessRuleException("La liquidación ya está pagada.");
            var entry = await _db.LedgerEntries.Include(item => item.Concept).Include(item => item.Period)
                .FirstOrDefaultAsync(entry => entry.UserId == userId && entry.Id == entryId, ct)
                ?? throw new NotFoundException("No encuentro ese movimiento.");
            if (entry.Status != EntryStatus.Paid ||
                entry.IsTransfer && (!settlement.IsExpenseReimbursement || entry.Concept?.Name != SharedExpenseImport.ConceptName)
                || entry.AccountId is null || entry.ActualAmount is null or <= 0m)
                throw new BusinessRuleException("Elige un cobro o pago real del banco.");
            if (await _db.SettlementLines.AnyAsync(line =>
                line.Settlement!.UserId == userId && line.LedgerEntryId == entryId, ct))
                throw new BusinessRuleException("Ese movimiento ya está incluido en una liquidación.");

            var signed = entry.Direction == EntryDirection.In ? entry.ActualAmount.Value : -entry.ActualAmount.Value;
            var remaining = SettlementForecast.Remaining(settlement);
            if (Math.Sign(signed) != Math.Sign(remaining) || Math.Abs(signed) > Math.Abs(remaining))
                throw new BusinessRuleException("La dirección o el importe no corresponde al neto pendiente de esta liquidación.");
            if (settlement.IsExpenseReimbursement && entry.Period?.Status == PeriodStatus.Closed)
                throw new BusinessRuleException("Abre el mes del cobro antes de clasificarlo como devolución.");
            await SharedExpenseImport.ClassifyPaymentAsync(_db, userId, settlement, entry, ct);
            SettlementPaymentLinker.ApplyPayment(
                _db, settlement,
                new SettlementPaymentCandidate(entry.Id, entry.Description ?? string.Empty, signed, EffectiveDate(entry)),
                _clock.UtcNow);
            await SettlementEntryCoverage.RefreshAsync(_db, settlement, ct);
            await _db.SaveChangesAsync(ct);
            return await ToDetailAsync(userId, settlement, ct);
        }

        /// <summary>
        /// Apunta un pago o cobro que no llega en un extracto (efectivo, otra cuenta…) como
        /// movimiento pagado de la cuenta elegida y lo vincula a la liquidación.
        /// </summary>
        public async Task<SettlementDetailDto> RecordPaymentAsync(
            Guid userId, Guid id, RecordSettlementPaymentDto dto, CancellationToken ct)
        {
            var settlement = await LoadAsync(userId, id, ct);
            if (settlement.Status == SettlementStatus.Closed)
                throw new BusinessRuleException("La liquidación ya está pagada.");
            var remaining = SettlementForecast.Remaining(settlement);
            var amount = Round(dto.Amount);
            if (remaining == 0m)
                throw new BusinessRuleException("No queda nada pendiente en esta liquidación.");
            if (amount <= 0m || amount > Math.Abs(remaining))
                throw new BusinessRuleException($"El importe debe estar entre 0,01 y {Math.Abs(remaining):0.00}.");

            var concept = await LedgerGuards.EnsureConceptBelongsToUserAsync(_db, userId, dto.ConceptId, ct);
            if (concept.Kind == ConceptKind.Transfer && !settlement.IsExpenseReimbursement)
                throw new BusinessRuleException("Elige un concepto de gasto o de ingreso, no un traspaso.");
            await LedgerGuards.EnsureAccountBelongsToUserAsync(_db, userId, dto.AccountId, ct);
            var period = await _provisioner.GetOrOpenAsync(userId, dto.Date.Year, dto.Date.Month, ct);
            if (period.Status == PeriodStatus.Closed)
                throw new BusinessRuleException(
                    $"El mes {period.Year}-{period.Month:D2} está cerrado. Reábrelo para apuntar el pago.");

            var incoming = remaining > 0m;
            var names = await PersonNamesAsync(userId, ct);
            var name = names.TryGetValue(settlement.CounterpartyId, out var found) ? found : null;
            var description = string.IsNullOrWhiteSpace(dto.Description)
                ? $"Liquidación con {name ?? "otra persona"} ({settlement.Title})"
                : dto.Description.Trim();
            var entry = new LedgerEntry
            {
                UserId = userId,
                PeriodId = period.Id,
                ConceptId = concept.Id,
                AccountId = dto.AccountId,
                Direction = incoming ? EntryDirection.In : EntryDirection.Out,
                IsTransfer = concept.Kind == ConceptKind.Transfer,
                DueDate = dto.Date,
                ValueDate = dto.Date,
                ForecastAmount = amount,
                ActualAmount = amount,
                Description = description.Length > 300 ? description[..300] : description,
                Status = EntryStatus.Paid
            };
            _db.LedgerEntries.Add(entry);

            await SharedExpenseImport.ClassifyPaymentAsync(_db, userId, settlement, entry, ct);
            SettlementPaymentLinker.ApplyPayment(
                _db, settlement,
                new SettlementPaymentCandidate(entry.Id, description, incoming ? amount : -amount, dto.Date),
                _clock.UtcNow);
            await SettlementEntryCoverage.RefreshAsync(_db, settlement, ct);
            await _db.SaveChangesAsync(ct);
            return await ToDetailAsync(userId, settlement, ct);
        }

        public Task<SettlementDetailDto> MarkSentAsync(Guid userId, Guid id, CancellationToken ct) =>
            MarkSentAsync(userId, id, null, ct);

        /// <param name="expectedDate">
        /// Día en que se espera el dinero; coloca la liquidación en la previsión. Si no
        /// viene, se mantiene el que tuviera o, si no tenía, dentro de 7 días sin pasar del
        /// final del periodo si todavía no ha terminado.
        /// </param>
        public async Task<SettlementDetailDto> MarkSentAsync(
            Guid userId, Guid id, DateOnly? expectedDate, CancellationToken ct)
        {
            var settlement = await LoadAsync(userId, id, ct);
            if (settlement.LinkedLoanId.HasValue)
            {
                var loan = await _db.Loans.FirstOrDefaultAsync(
                    candidate => candidate.Id == settlement.LinkedLoanId.Value
                        && candidate.UserId == userId,
                    ct);
                settlement.LinkedLoanBalanceSnapshot = loan is null
                    ? 0m
                    : GetActiveLoanBalance(loan);
            }
            settlement.Status = SettlementStatus.Sent;
            settlement.SentAt = _clock.UtcNow;
            settlement.ExpectedDate = expectedDate
                ?? settlement.ExpectedDate
                ?? SettlementForecast.DefaultSentDate(settlement, DateOnly.FromDateTime(_clock.UtcNow));
            settlement.UpdatedAt = _clock.UtcNow;
            await _db.SaveChangesAsync(ct);

            return await ToDetailAsync(userId, settlement, ct);
        }

        /// <summary>
        /// Da la liquidación por pagada a mano (efectivo, otra cuenta…): sale de la
        /// previsión. Las transferencias del banco la cierran solas al llegar a 0.
        /// </summary>
        public async Task<SettlementDetailDto> MarkPaidAsync(Guid userId, Guid id, CancellationToken ct)
        {
            var settlement = await LoadAsync(userId, id, ct);
            settlement.Status = SettlementStatus.Closed;
            settlement.UpdatedAt = _clock.UtcNow;
            await SettlementEntryCoverage.RefreshAsync(_db, settlement, ct);
            await _db.SaveChangesAsync(ct);

            return await ToDetailAsync(userId, settlement, ct);
        }

        /// <summary>
        /// Pasa lo pendiente a la siguiente liquidación de la misma persona (la crea si no
        /// existe) como «Pendiente anterior» y cierra esta. Devuelve la siguiente.
        /// </summary>
        public async Task<SettlementDetailDto> CarryOverAsync(Guid userId, Guid id, CancellationToken ct)
        {
            var settlement = await LoadAsync(userId, id, ct);
            if (settlement.Status == SettlementStatus.Closed)
                throw new BusinessRuleException("La liquidación ya está cerrada.");
            var remaining = SettlementForecast.Remaining(settlement);
            if (Math.Abs(remaining) < 0.01m)
                throw new BusinessRuleException("No queda nada pendiente que pasar.");

            var next = await _db.Settlements
                .Where(candidate => candidate.UserId == userId
                    && candidate.CounterpartyId == settlement.CounterpartyId
                    && candidate.IsExpenseReimbursement == settlement.IsExpenseReimbursement
                    && candidate.Id != settlement.Id
                    && candidate.PeriodStart > settlement.PeriodEnd)
                .OrderBy(candidate => candidate.PeriodStart)
                .FirstOrDefaultAsync(ct);

            if (next is null)
            {
                var start = settlement.PeriodEnd.AddDays(1);
                var end = new DateOnly(start.Year, start.Month, DateTime.DaysInMonth(start.Year, start.Month));
                next = new Settlement
                {
                    UserId = userId,
                    CounterpartyId = settlement.CounterpartyId,
                    IsExpenseReimbursement = settlement.IsExpenseReimbursement,
                    Title = DefaultTitle(start, end),
                    PeriodStart = start,
                    PeriodEnd = end,
                    LinkedLoanId = settlement.IsExpenseReimbursement
                        ? null
                        : await FindPreviousLinkedLoanIdAsync(userId, settlement.CounterpartyId, ct),
                    ClosingNote = "Si hay algo que no se entienda o hay dudas, me avisas.",
                    CreatedAt = _clock.UtcNow
                };
                _db.Settlements.Add(next);
                await AddRecurringLinesAsync(userId, next, ct);
            }
            else if (next.Status == SettlementStatus.Closed)
            {
                throw new BusinessRuleException($"«{next.Title}» ya está cerrada. Reábrela para pasarle lo pendiente.");
            }

            next.CarriedOverAmount = Round(next.CarriedOverAmount + remaining);
            next.UpdatedAt = _clock.UtcNow;
            settlement.Status = SettlementStatus.Closed;
            settlement.UpdatedAt = _clock.UtcNow;
            await SettlementEntryCoverage.RefreshAsync(_db, settlement, ct);
            await _db.SaveChangesAsync(ct);

            return await ToDetailAsync(userId, next, ct);
        }

        public async Task<SettlementDetailDto> ReopenAsync(Guid userId, Guid id, CancellationToken ct)
        {
            var settlement = await LoadAsync(userId, id, ct);
            settlement.Status = SettlementStatus.Draft;
            settlement.SentAt = null;
            settlement.UpdatedAt = _clock.UtcNow;
            await SettlementEntryCoverage.RefreshAsync(_db, settlement, ct);
            await _db.SaveChangesAsync(ct);

            return await ToDetailAsync(userId, settlement, ct);
        }

        private async Task AddRecurringLinesAsync(Guid userId, Settlement settlement, CancellationToken ct)
        {
            if (settlement.IsExpenseReimbursement) return;

            var recurring = await _db.CounterpartyRecurringLines
                .AsNoTracking()
                .Where(line => line.UserId == userId
                    && line.CounterpartyId == settlement.CounterpartyId
                    && line.IsActive)
                .OrderBy(line => line.SortOrder)
                .ThenBy(line => line.CreatedAt)
                .ToListAsync(ct);

            foreach (var item in recurring)
            {
                if (settlement.Lines.Any(line => line.Kind == item.Kind
                    && SameDescription(line.Description, item.Description)))
                    continue;

                var line = new SettlementLine
                {
                    SettlementId = settlement.Id,
                    Kind = item.Kind,
                    Description = CleanDescription(item.Description),
                    Amount = item.Amount,
                    SortOrder = NextSortOrder(settlement, item.Kind),
                    CreatedAt = _clock.UtcNow
                };
                settlement.Lines.Add(line);
                _db.SettlementLines.Add(line);
            }
        }

        private async Task<bool> AutoLinkRecurringLinesAsync(
            Guid userId, IReadOnlyCollection<Settlement> settlements, CancellationToken ct)
        {
            var open = settlements
                .Where(settlement => settlement.Status != SettlementStatus.Closed
                    && !settlement.IsExpenseReimbursement
                    && settlement.Lines.Any(line => line.LedgerEntryId == null))
                .ToList();
            if (open.Count == 0) return false;

            var personIds = open.Select(settlement => settlement.CounterpartyId).Distinct().ToList();
            var rules = await _db.CounterpartyRecurringLines
                .AsNoTracking()
                .Where(line => line.UserId == userId
                    && line.IsActive
                    && line.ConceptId != null
                    && personIds.Contains(line.CounterpartyId))
                .ToListAsync(ct);
            if (rules.Count == 0) return false;

            var linkedNow = new HashSet<Guid>();
            var changed = false;
            foreach (var settlement in open)
            {
                foreach (var line in settlement.Lines.Where(line => line.LedgerEntryId == null).ToList())
                {
                    var rule = rules.FirstOrDefault(rule => rule.CounterpartyId == settlement.CounterpartyId
                        && rule.Kind == line.Kind
                        && SameDescription(rule.Description, line.Description));
                    if (rule is null) continue;

                    var conceptId = rule.ConceptId!.Value;
                    var candidates = await _db.LedgerEntries
                        .AsNoTracking()
                        .Where(entry => entry.UserId == userId
                            && entry.ConceptId == conceptId
                            && entry.Status == EntryStatus.Paid
                            && entry.ActualAmount != null
                            && entry.DueDate >= settlement.PeriodStart
                            && entry.DueDate <= settlement.PeriodEnd)
                        .Select(entry => new { entry.Id, entry.ActualAmount })
                        .Take(2)
                        .ToListAsync(ct);
                    if (candidates.Count != 1) continue;

                    var candidate = candidates[0];
                    if (linkedNow.Contains(candidate.Id)
                        || settlement.Lines.Any(other => other.LedgerEntryId == candidate.Id))
                        continue;

                    try
                    {
                        await ValidateLineEntryLinkAsync(userId, settlement.Id, line.Id, candidate.Id, ct);
                    }
                    catch (BusinessRuleException)
                    {
                        continue;
                    }

                    line.LedgerEntryId = candidate.Id;
                    line.FullAmount = Round(candidate.ActualAmount!.Value);
                    line.AllocatesPendingEntry = false;
                    await SettlementEntryCoverage.AllocateAsync(_db, userId, line, ct, allowPassthrough: true);
                    await SettlementEntryCoverage.RefreshAsync(_db, settlement, ct);
                    settlement.UpdatedAt = _clock.UtcNow;
                    linkedNow.Add(candidate.Id);
                    changed = true;
                }
            }

            return changed;
        }

        private async Task<Dictionary<Guid, IReadOnlyList<SettlementRecurringLineDto>>> RecurringLineDtosAsync(
            Guid userId, IEnumerable<Guid> personIds, CancellationToken ct)
        {
            var ids = personIds.Distinct().ToList();
            var lines = await _db.CounterpartyRecurringLines
                .AsNoTracking()
                .Where(line => line.UserId == userId && ids.Contains(line.CounterpartyId))
                .OrderBy(line => line.SortOrder)
                .ThenBy(line => line.CreatedAt)
                .ToListAsync(ct);

            var conceptIds = lines
                .Where(line => line.ConceptId != null)
                .Select(line => line.ConceptId!.Value)
                .Distinct()
                .ToList();
            var conceptNames = conceptIds.Count == 0
                ? new Dictionary<Guid, string>()
                : await _db.Concepts
                    .Where(concept => concept.UserId == userId && conceptIds.Contains(concept.Id))
                    .ToDictionaryAsync(concept => concept.Id, concept => concept.Name, ct);

            return lines
                .GroupBy(line => line.CounterpartyId)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyList<SettlementRecurringLineDto>)group
                        .Select(line => new SettlementRecurringLineDto(
                            line.Id,
                            line.CounterpartyId,
                            line.Kind.ToString(),
                            line.Description,
                            line.Amount,
                            line.ConceptId,
                            line.ConceptId is { } conceptId && conceptNames.TryGetValue(conceptId, out var name)
                                ? name
                                : null,
                            line.IsActive,
                            line.SortOrder))
                        .ToList());
        }

        private async Task EnsurePersonAsync(Guid userId, Guid personId, CancellationToken ct)
        {
            if (!await _db.Counterparties.AnyAsync(c => c.Id == personId && c.UserId == userId, ct))
                throw new NotFoundException("No encuentro esa persona.");
        }

        private static bool SameDescription(string? left, string? right) =>
            string.Equals(left?.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);

        private async Task AddEntryLineAsync(
            Guid userId,
            Settlement settlement,
            Guid entryId,
            string? kind,
            decimal? sharePercent,
            decimal? amount,
            CancellationToken ct)
        {
            var entry = await _db.LedgerEntries
                .Include(e => e.Concept)
                .FirstOrDefaultAsync(e => e.Id == entryId && e.UserId == userId, ct)
                ?? throw new NotFoundException("No encuentro ese movimiento.");

            if (settlement.Lines.Any(l => l.LedgerEntryId == entryId))
                throw new BusinessRuleException("Ese movimiento ya está en la liquidación.");

            var full = Round(Math.Abs(entry.EffectiveAmount));
            var share = ResolveShare(full, sharePercent, amount);

            var resolvedKind = kind is null
                ? entry.Status == EntryStatus.Paid
                    ? entry.Direction == EntryDirection.In
                        ? SettlementLineKind.Payment
                        : SettlementLineKind.Charge
                    : entry.Direction == EntryDirection.In
                        ? SettlementLineKind.Charge
                        : SettlementLineKind.Deduction
                : ParseKind(kind);

            var line = new SettlementLine
            {
                SettlementId = settlement.Id,
                Kind = resolvedKind,
                Description = CleanDescription(
                    string.IsNullOrWhiteSpace(entry.Description)
                        ? entry.Concept?.Name
                        : entry.Description),
                Amount = share,
                FullAmount = share == full ? null : full,
                LedgerEntryId = entry.Id,
                SortOrder = NextSortOrder(settlement, resolvedKind),
                CreatedAt = _clock.UtcNow
            };

            await SettlementEntryCoverage.AllocateAsync(_db, userId, line, ct);
            settlement.Lines.Add(line);
            _db.SettlementLines.Add(line);
            settlement.UpdatedAt = _clock.UtcNow;
        }

        /// <summary>
        /// Qué parte del gasto le toca: un importe fijo si se indica, si no un
        /// porcentaje, y si no el gasto entero.
        /// </summary>
        private static decimal ResolveShare(decimal full, decimal? sharePercent, decimal? amount)
        {
            if (amount is { } fixedAmount && fixedAmount > 0m)
                return Round(Math.Min(Math.Abs(fixedAmount), full));

            if (sharePercent is { } percent && percent > 0m)
                return Round(full * Math.Min(percent, 100m) / 100m);

            return full;
        }

        private SettlementLine BuildLine(Settlement settlement, SaveLineDto dto)
        {
            var kind = ParseKind(dto.Kind);
            var amount = Round(Math.Abs(dto.Amount));
            if (amount <= 0m)
                throw new BusinessRuleException("El importe tiene que ser mayor que cero.");

            return new SettlementLine
            {
                SettlementId = settlement.Id,
                Kind = kind,
                Description = CleanDescription(dto.Description),
                Amount = amount,
                FullAmount = dto.FullAmount is { } full ? Round(Math.Abs(full)) : null,
                LedgerEntryId = dto.LedgerEntryId,
                SortOrder = NextSortOrder(settlement, kind),
                CreatedAt = _clock.UtcNow
            };
        }

        /// <summary>Las líneas se agrupan por bloque: gastos, restas y pagos.</summary>
        private static int NextSortOrder(Settlement settlement, SettlementLineKind kind)
        {
            var block = (int)kind * 1000;
            var inBlock = settlement.Lines.Count(l => l.Kind == kind);
            return block + inBlock;
        }

        private static bool InPeriod(LedgerEntry entry, Settlement settlement)
        {
            var date = EffectiveDate(entry);
            return date >= settlement.PeriodStart && date <= settlement.PeriodEnd;
        }

        private static DateOnly EffectiveDate(LedgerEntry entry) => entry.ValueDate ?? entry.DueDate;

        private async Task<Settlement> LoadAsync(Guid userId, Guid id, CancellationToken ct) =>
            await _db.Settlements
                .Include(s => s.Lines)
                .FirstOrDefaultAsync(s => s.Id == id && s.UserId == userId, ct)
            ?? throw new NotFoundException("No encuentro esa liquidación.");

        private async Task<Settlement> LoadEditableAsync(Guid userId, Guid id, CancellationToken ct)
        {
            var settlement = await LoadAsync(userId, id, ct);
            if (settlement.Status != SettlementStatus.Draft)
                throw new BusinessRuleException(
                    "La liquidación ya se envió. Reábrela si quieres cambiarla.");

            return settlement;
        }

        private async Task EnsureOwnEntryAsync(Guid userId, Guid? entryId, CancellationToken ct)
        {
            if (entryId is { } value && !await _db.LedgerEntries.AnyAsync(e => e.Id == value && e.UserId == userId, ct))
                throw new NotFoundException("No encuentro ese movimiento.");
        }

        private async Task<Dictionary<Guid, string>> PersonNamesAsync(Guid userId, CancellationToken ct) =>
            await _db.Counterparties
                .Where(c => c.UserId == userId)
                .ToDictionaryAsync(c => c.Id, c => c.Name, ct);

        private async Task<Guid?> FindPreviousLinkedLoanIdAsync(
            Guid userId, Guid counterpartyId, CancellationToken ct) =>
            await _db.Settlements
                .Where(s => s.UserId == userId
                    && s.CounterpartyId == counterpartyId
                    && s.LinkedLoanId.HasValue
                    && _db.Loans.Any(loan => loan.Id == s.LinkedLoanId
                        && loan.UserId == userId && loan.ArchivedAt == null))
                .OrderByDescending(s => s.PeriodEnd)
                .ThenByDescending(s => s.CreatedAt)
                .Select(s => s.LinkedLoanId)
                .FirstOrDefaultAsync(ct);

        private async Task<Dictionary<Guid, PersonalFinance.Api.Models.Entities.Loan>> LoadLinkedLoansAsync(
            Guid userId, IEnumerable<Guid> loanIds, CancellationToken ct)
        {
            var ids = loanIds.Distinct().ToList();
            if (ids.Count == 0)
                return new Dictionary<Guid, PersonalFinance.Api.Models.Entities.Loan>();

            return await _db.Loans
                .Where(loan => loan.UserId == userId && ids.Contains(loan.Id))
                .ToDictionaryAsync(loan => loan.Id, ct);
        }

        private static decimal GetActiveLoanBalance(
            Guid? loanId,
            IReadOnlyDictionary<Guid, PersonalFinance.Api.Models.Entities.Loan> loansById) =>
            loanId.HasValue && loansById.TryGetValue(loanId.Value, out var loan)
                ? GetActiveLoanBalance(loan)
                : 0m;

        private static decimal EffectiveLoanBalance(
            Settlement settlement,
            IReadOnlyDictionary<Guid, PersonalFinance.Api.Models.Entities.Loan> loansById) =>
            settlement.Status != SettlementStatus.Draft
                && settlement.LinkedLoanBalanceSnapshot.HasValue
                    ? settlement.LinkedLoanBalanceSnapshot.Value
                    : GetActiveLoanBalance(settlement.LinkedLoanId, loansById);

        private static decimal GetActiveLoanBalance(PersonalFinance.Api.Models.Entities.Loan loan) =>
            loan.ArchivedAt.HasValue
                || loan.Status.Equals("paid", StringComparison.OrdinalIgnoreCase)
                || loan.Status.Equals("cancelled", StringComparison.OrdinalIgnoreCase)
                ? 0m
                : Math.Max(0m, loan.OutstandingAmount);

        private async Task<SettlementDetailDto> ToDetailAsync(
            Guid userId, Settlement settlement, CancellationToken ct)
        {
            var person = await _db.Counterparties
                .FirstOrDefaultAsync(c => c.Id == settlement.CounterpartyId && c.UserId == userId, ct);

            PersonalFinance.Api.Models.Entities.Loan? linkedLoan = null;
            if (settlement.LinkedLoanId.HasValue)
            {
                linkedLoan = await _db.Loans.FirstOrDefaultAsync(
                    loan => loan.Id == settlement.LinkedLoanId.Value && loan.UserId == userId,
                    ct);
            }

            var loanBalance = settlement.Status != SettlementStatus.Draft
                && settlement.LinkedLoanBalanceSnapshot.HasValue
                    ? settlement.LinkedLoanBalanceSnapshot.Value
                    : linkedLoan is null ? 0m : GetActiveLoanBalance(linkedLoan);
            var totals = SettlementMessageBuilder.Totals(settlement, loanBalance);
            var message = SettlementMessageBuilder.Build(settlement, person?.Name, loanBalance);

            // The forecast looks at all of her settlements: a carried-over balance lives in the later one.
            var siblings = await _db.Settlements
                .AsNoTracking()
                .Include(s => s.Lines)
                .Where(s => s.UserId == userId
                    && s.CounterpartyId == settlement.CounterpartyId
                    && s.Id != settlement.Id)
                .ToListAsync(ct);
            siblings.Add(settlement);
            var forecast = SettlementForecast
                .Evaluate(siblings, new Dictionary<Guid, string> { [settlement.CounterpartyId] = person?.Name ?? string.Empty })
                .First(state => state.SettlementId == settlement.Id);

            return new SettlementDetailDto(
                settlement.Id,
                settlement.CounterpartyId,
                person?.Name ?? "Sin nombre",
                person?.PhoneNumber,
                settlement.Title,
                settlement.PeriodStart,
                settlement.PeriodEnd,
                settlement.Status.ToString(),
                settlement.ClosingNote,
                settlement.CarriedOverAmount,
                settlement.SentAt,
                settlement.LinkedLoanId,
                linkedLoan is null
                    ? null
                    : new SettlementLoanDto(
                        linkedLoan.Id,
                        linkedLoan.Name,
                        GetActiveLoanBalance(linkedLoan),
                        linkedLoan.Status,
                        loanBalance),
                new SettlementTotalsDto(
                    totals.Charges, totals.Deductions, totals.Payments, totals.CarriedOver, totals.Pending, totals.PaymentsSent),
                settlement.Lines
                    .OrderBy(l => l.SortOrder)
                    .ThenBy(l => l.CreatedAt)
                    .Select(l => new SettlementLineDto(
                        l.Id, l.Kind.ToString(), l.Description, l.Amount, l.FullAmount, l.LedgerEntryId, l.SortOrder,
                        l.AllocatesPendingEntry))
                    .ToList(),
                message,
                WhatsAppLink.Build(person?.PhoneNumber, message),
                settlement.ExpectedDate,
                new SettlementForecastInfoDto(
                    forecast.Expectation is not null,
                    forecast.Expectation?.Direction.ToString(),
                    forecast.Expectation?.Amount ?? 0m,
                    forecast.Expectation?.Date,
                    forecast.Reason));
        }

        private static string DefaultTitle(DateOnly start, DateOnly end)
        {
            var culture = System.Globalization.CultureInfo.GetCultureInfo("es-ES");
            var from = culture.DateTimeFormat.GetMonthName(start.Month).ToUpperInvariant();

            if (start.Year == end.Year && start.Month == end.Month)
                return $"CUENTAS {from} {start.Year}";

            var to = culture.DateTimeFormat.GetMonthName(end.Month).ToUpperInvariant();
            return start.Year == end.Year
                ? $"CUENTAS {from}/{to} {end.Year}"
                : $"CUENTAS {from} {start.Year}/{to} {end.Year}";
        }

        internal static string CleanDescription(string? value)
        {
            var text = (value ?? string.Empty).Trim();
            if (text.Length == 0) return "Sin concepto";
            return text.Length > 200 ? text[..200] : text;
        }

        private static SettlementLineKind ParseKind(string? kind) => (kind ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "charge" or "gasto" => SettlementLineKind.Charge,
            "deduction" or "restar" => SettlementLineKind.Deduction,
            "payment" or "pago" => SettlementLineKind.Payment,
            "paymentsent" or "pagoenviado" or "enviado" => SettlementLineKind.PaymentSent,
            _ => throw new BusinessRuleException("Tipo de línea desconocido.")
        };

        /// <summary>Nombre tal y como sale en el banco: sin espacios de más y en mayúsculas.</summary>
        private static string? CleanBankName(string? value)
        {
            var text = string.Join(' ', (value ?? string.Empty)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .ToUpperInvariant();
            if (text.Length == 0) return null;
            if (SettlementPaymentLinker.Normalize(text).Length < 4)
                throw new BusinessRuleException("El nombre del banco necesita al menos 4 letras para poder reconocerlo.");

            return text.Length > 120 ? text[..120] : text;
        }

        private static string? NormalizePhone(string? phone)
        {
            if (string.IsNullOrWhiteSpace(phone)) return null;

            var digits = new string(phone.Where(char.IsDigit).ToArray());
            return digits.Length == 0 ? null : digits;
        }

        private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
    }
}
