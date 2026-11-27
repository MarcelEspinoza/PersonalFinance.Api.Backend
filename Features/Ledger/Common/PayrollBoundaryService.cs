using Microsoft.EntityFrameworkCore;
using PersonalFinance.Api.Common.Exceptions;
using PersonalFinance.Api.Common.Interfaces;
using PersonalFinance.Api.Features.Ledger.Dtos;
using PersonalFinance.Domain.Ledger.Entities;
using PersonalFinance.Domain.Ledger.Enums;
using PersonalFinance.Domain.Settlements.Entities;

namespace PersonalFinance.Api.Features.Ledger.Common
{
    public sealed record PayrollPoint(DateOnly ReceivedOn, int Year, int Month);

    public sealed record FinancialMonth(int Year, int Month, bool NeedsDecision);

    /// <summary>
    /// Mes financiero por nómina: una nómina confirmada como «la de diciembre»
    /// abre diciembre el día en que se cobró. Los movimientos posteriores
    /// pertenecen a diciembre aunque su fecha real sea de noviembre; su fecha
    /// real no cambia, solo su periodo y su fecha prevista dentro de ese mes.
    /// </summary>
    public sealed class PayrollBoundaryService
    {
        private const string MovedNotePrefix = "Movido a ";

        private readonly IAppDbContext _db;
        private readonly IClock _clock;
        private readonly PeriodProvisioner _periods;

        public PayrollBoundaryService(IAppDbContext db, IClock clock, PeriodProvisioner periods)
        {
            _db = db;
            _clock = clock;
            _periods = periods;
        }

        public Task<List<PayrollPoint>> LoadPointsAsync(Guid userId, CancellationToken ct) =>
            LoadPointsAsync(_db, userId, ct);

        public static async Task<List<PayrollPoint>> LoadPointsAsync(IAppDbContext db, Guid userId, CancellationToken ct) =>
            await db.PayrollBoundaries
                .AsNoTracking()
                .Where(boundary => boundary.UserId == userId)
                .Select(boundary => new PayrollPoint(boundary.ReceivedOn, boundary.Period!.Year, boundary.Period.Month))
                .ToListAsync(ct);

        /// <summary>
        /// Cada nómina rige desde su cobro hasta el final de su mes o hasta la
        /// siguiente nómina. Sin nómina aplicable, manda el mes natural.
        /// </summary>
        public static FinancialMonth Resolve(
            IEnumerable<PayrollPoint> points, DateOnly date, bool? afterPayrollOnSameDay)
        {
            var applicable = points
                .Where(point => point.ReceivedOn <= date && date <= LastDayOf(point.Year, point.Month))
                .OrderByDescending(point => point.ReceivedOn)
                .ToList();

            var sameDay = applicable.FirstOrDefault(point => point.ReceivedOn == date);
            if (sameDay is not null)
            {
                if (afterPayrollOnSameDay is null) return new(sameDay.Year, sameDay.Month, true);
                if (afterPayrollOnSameDay.Value) return new(sameDay.Year, sameDay.Month, false);

                var earlier = applicable.FirstOrDefault(point => point.ReceivedOn < date);
                if (earlier is not null) return new(earlier.Year, earlier.Month, false);

                var (year, month) = PeriodProvisioner.PreviousMonth(sameDay.Year, sameDay.Month);
                return new(year, month, false);
            }

            var selected = applicable.FirstOrDefault();
            return selected is null
                ? new(date.Year, date.Month, false)
                : new(selected.Year, selected.Month, false);
        }

        public const string PayrollConceptName = "Nómina";

        public static bool IsPayrollConcept(Concept concept) =>
            concept.Kind == ConceptKind.Income &&
            string.Equals(concept.Name, PayrollConceptName, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// A pending payroll-concept income must be answered before applying: it opens
        /// a month (this one or the next) or it is an extra payment that opens none.
        /// </summary>
        public static bool NeedsPayrollAnswer(ImportRow row, IReadOnlyDictionary<Guid, Concept> concepts) =>
            row.Status == ImportRowStatus.Pending &&
            row.Amount > 0m &&
            row.Allocations.Count == 0 &&
            row.PayrollPeriodMonth is null &&
            !row.PayrollDeclined &&
            (row.ConfirmedConceptId ?? row.SuggestedConceptId) is Guid conceptId &&
            concepts.TryGetValue(conceptId, out var concept) &&
            IsPayrollConcept(concept);

        public static DateOnly DueDateIn(DateOnly date, int year, int month)
        {
            var first = new DateOnly(year, month, 1);
            var last = LastDayOf(year, month);
            return date < first ? first : date > last ? last : date;
        }

        public static bool IsValidPayrollMonth(DateOnly receivedOn, int year, int month)
        {
            var target = new DateOnly(year, month, 1);
            var own = new DateOnly(receivedOn.Year, receivedOn.Month, 1);
            return target == own || target == own.AddMonths(1);
        }

        /// <summary>Registra el límite sin guardar; valida que encaje con los demás.</summary>
        public async Task<PayrollBoundary> AddAsync(
            Guid userId, LedgerEntry payroll, MonthlyPeriod period, CancellationToken ct)
        {
            if (payroll.UserId != userId || period.UserId != userId ||
                payroll.PeriodId != period.Id || payroll.Direction != EntryDirection.In ||
                payroll.IsTransfer || payroll.Status != EntryStatus.Paid ||
                payroll.ValueDate is null || payroll.ValueDate > _clock.Today)
            {
                throw new BusinessRuleException(
                    "La nómina debe ser un ingreso confirmado de este mes, con una fecha de cobro válida.");
            }

            var receivedOn = payroll.ValueDate.Value;
            if (!IsValidPayrollMonth(receivedOn, period.Year, period.Month))
                throw new BusinessRuleException(
                    "Una nómina solo puede iniciar el mes en que se cobró o el mes siguiente.");

            var boundaries = await _db.PayrollBoundaries
                .Include(boundary => boundary.Period)
                .Where(boundary => boundary.UserId == userId)
                .ToListAsync(ct);
            boundaries.AddRange(_db.PayrollBoundaries.Local
                .Where(boundary => boundary.UserId == userId && !boundaries.Contains(boundary))
                .ToList());

            var existing = boundaries.FirstOrDefault(boundary => boundary.PeriodId == period.Id);
            if (existing is not null)
            {
                if (existing.PayrollEntryId == payroll.Id && existing.ReceivedOn == receivedOn)
                    return existing;

                throw new BusinessRuleException(
                    $"El mes {period.Month:D2}/{period.Year} ya tiene una nómina marcada. Quita esa marca antes de elegir otra.");
            }

            if (boundaries.Any(boundary => boundary.PayrollEntryId == payroll.Id || boundary.ReceivedOn == receivedOn))
                throw new BusinessRuleException("Ya hay un mes financiero asociado a esta nómina o a esta fecha.");

            var month = new DateOnly(period.Year, period.Month, 1);
            if (boundaries.Any(boundary =>
                boundary.Period is null ||
                (new DateOnly(boundary.Period.Year, boundary.Period.Month, 1) < month && boundary.ReceivedOn >= receivedOn) ||
                (new DateOnly(boundary.Period.Year, boundary.Period.Month, 1) > month && boundary.ReceivedOn <= receivedOn)))
            {
                throw new BusinessRuleException(
                    "La fecha de esta nómina no encaja con los otros meses financieros. Revisa los cobros registrados.");
            }

            var result = new PayrollBoundary
            {
                UserId = userId,
                PeriodId = period.Id,
                Period = period,
                PayrollEntryId = payroll.Id,
                PayrollEntry = payroll,
                ReceivedOn = receivedOn
            };
            _db.PayrollBoundaries.Add(result);
            return result;
        }

        /// <summary>Marca un ingreso ya registrado como la nómina que abre un mes.</summary>
        public async Task<PayrollBoundaryDto> MarkAsync(
            Guid userId, Guid entryId, int year, int month, CancellationToken ct)
        {
            PeriodProvisioner.ValidateMonth(year, month);
            var entry = await _db.LedgerEntries
                .Include(item => item.Period)
                .FirstOrDefaultAsync(item => item.Id == entryId && item.UserId == userId, ct)
                ?? throw new NotFoundException("El asiento no existe.");

            if (entry.Direction != EntryDirection.In || entry.IsTransfer ||
                entry.Status != EntryStatus.Paid || entry.ValueDate is null)
                throw new BusinessRuleException("Solo puedes marcar como nómina un ingreso ya cobrado.");
            if (!IsValidPayrollMonth(entry.ValueDate.Value, year, month))
                throw new BusinessRuleException(
                    "Una nómina solo puede iniciar el mes en que se cobró o el mes siguiente.");

            var target = await _periods.GetOrOpenAsync(userId, year, month, ct);
            if (entry.PeriodId != target.Id)
            {
                if (IsPlanned(entry))
                    throw new BusinessRuleException(
                        $"Este ingreso está confirmado como previsión de {entry.Period!.Month:D2}/{entry.Period.Year}. " +
                        $"Desconfírmalo y confirma con él la previsión de {month:D2}/{year}.");
                if (entry.Period?.Status == PeriodStatus.Closed || target.Status == PeriodStatus.Closed)
                    throw new BusinessRuleException(
                        "Para pasar la nómina al mes que inicia, los dos meses deben estar abiertos.");

                await LedgerGuards.LoadEditableEntryAsync(_db, userId, entry.Id, ct);

                await CoverRecurringForecastsAsync(userId, entry, target.Id, ct);

                entry.PeriodId = target.Id;
                entry.Period = target;
                entry.DueDate = DueDateIn(entry.ValueDate.Value, year, month);
                entry.UpdatedAt = _clock.UtcNow;
            }

            var boundary = await AddAsync(userId, entry, target, ct);
            await _db.SaveChangesAsync(ct);
            return Map(boundary);
        }

        /// <summary>
        /// The payroll received early replaces the monthly payroll forecast of the month it
        /// opens, so that forecast is closed as covered. One-off forecasts of the same concept
        /// (such as an extra payment) are a different income and stay pending.
        /// </summary>
        private async Task CoverRecurringForecastsAsync(
            Guid userId, LedgerEntry payroll, Guid targetPeriodId, CancellationToken ct)
        {
            var forecasts = await _db.LedgerEntries
                .Where(item => item.UserId == userId && item.PeriodId == targetPeriodId &&
                    item.ConceptId == payroll.ConceptId && item.Direction == EntryDirection.In &&
                    item.RecurringRuleId != null &&
                    (item.Status == EntryStatus.Planned || item.Status == EntryStatus.Pending))
                .ToListAsync(ct);
            var receivedOn = payroll.ValueDate!.Value.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture);
            foreach (var forecast in forecasts)
            {
                forecast.Status = EntryStatus.Skipped;
                forecast.ActualAmount = null;
                forecast.ValueDate = null;
                forecast.Notes = ImportPlannedLinks.AppendNote(
                    forecast.Notes,
                    $"Cubierto por la nómina cobrada el {receivedOn} ({ImportPlannedLinks.Money(payroll.ActualAmount ?? payroll.ForecastAmount)}).");
                forecast.UpdatedAt = _clock.UtcNow;
            }
        }

        public async Task<IReadOnlyList<PayrollBoundaryDto>> ListAsync(Guid userId, CancellationToken ct) =>
            (await _db.PayrollBoundaries
                .AsNoTracking()
                .Include(boundary => boundary.Period)
                .Include(boundary => boundary.PayrollEntry)
                .Where(boundary => boundary.UserId == userId)
                .OrderByDescending(boundary => boundary.ReceivedOn)
                .ToListAsync(ct))
            .Select(Map)
            .ToList();

        /// <summary>Quita la marca. Los movimientos ya asignados se quedan donde están.</summary>
        public async Task RemoveAsync(Guid userId, Guid boundaryId, CancellationToken ct)
        {
            var boundary = await _db.PayrollBoundaries
                .FirstOrDefaultAsync(item => item.Id == boundaryId && item.UserId == userId, ct)
                ?? throw new NotFoundException("La nómina marcada no existe.");
            _db.PayrollBoundaries.Remove(boundary);
            await _db.SaveChangesAsync(ct);
        }

        public async Task<PayrollReviewDto> ReviewAsync(Guid userId, Guid boundaryId, CancellationToken ct)
        {
            var boundary = await LoadBoundaryAsync(userId, boundaryId, ct);
            var current = boundary.Period!;
            var (previousYear, previousMonth) = PeriodProvisioner.PreviousMonth(current.Year, current.Month);
            var previous = await _db.MonthlyPeriods.AsNoTracking()
                .FirstOrDefaultAsync(period => period.UserId == userId &&
                    period.Year == previousYear && period.Month == previousMonth, ct);

            var expenses = new List<PayrollReviewItemDto>();
            var forecasts = new List<PayrollReviewItemDto>();
            if (previous is not null)
            {
                var entries = await _db.LedgerEntries
                    .AsNoTracking()
                    .Include(entry => entry.Concept)
                    .Where(entry => entry.UserId == userId && entry.PeriodId == previous.Id)
                    .ToListAsync(ct);
                var blocked = await BlockedReasonsAsync(userId, entries.Select(entry => entry.Id).ToList(), ct);
                var closedReason = previous.Status == PeriodStatus.Closed
                    ? $"{previousMonth:D2}/{previousYear} está cerrado."
                    : current.Status == PeriodStatus.Closed ? $"{current.Month:D2}/{current.Year} está cerrado." : null;

                foreach (var group in MovableGroups(entries, boundary))
                {
                    var primary = Primary(group);
                    var reason = closedReason ?? group.Select(entry => blocked.GetValueOrDefault(entry.Id))
                        .FirstOrDefault(item => item is not null);
                    expenses.Add(Item(primary, boundary, reason, group.Count - 1));
                }

                var currentRuleIds = (await _db.LedgerEntries
                        .Where(entry => entry.UserId == userId && entry.PeriodId == current.Id &&
                            entry.RecurringRuleId != null && entry.Status != EntryStatus.Skipped)
                        .Select(entry => entry.RecurringRuleId!.Value)
                        .ToListAsync(ct))
                    .ToHashSet();
                foreach (var entry in entries
                    .Where(entry => entry.Status is EntryStatus.Planned or EntryStatus.Pending)
                    .OrderBy(entry => entry.DueDate))
                {
                    var reason = closedReason ?? blocked.GetValueOrDefault(entry.Id) ??
                        (entry.RecurringRuleId is { } ruleId && currentRuleIds.Contains(ruleId)
                            ? $"{current.Month:D2}/{current.Year} ya tiene su propia previsión de esta regla."
                            : null);
                    forecasts.Add(Item(entry, boundary, reason, 0));
                }
            }

            return new PayrollReviewDto(
                Map(boundary),
                previousYear,
                previousMonth,
                previous?.Status == PeriodStatus.Closed,
                current.Status == PeriodStatus.Closed,
                expenses.OrderBy(item => item.ValueDate).ToList(),
                forecasts);
        }

        /// <summary>
        /// Pasa al mes de la nómina los movimientos elegidos del mes anterior,
        /// junto con su comisión, su espejo o sus partes divididas.
        /// </summary>
        public async Task<int> MoveEntriesAsync(
            Guid userId, Guid boundaryId, IReadOnlyCollection<Guid> entryIds, CancellationToken ct)
        {
            var review = await ReviewAsync(userId, boundaryId, ct);
            var allowed = review.ExpensesToMove.Where(item => item.CanMove).Select(item => item.Id).ToHashSet();
            if (entryIds.Count == 0 || entryIds.Any(id => !allowed.Contains(id)))
                throw new BusinessRuleException("Algún movimiento ya no se puede mover. Actualiza la revisión.");

            var boundary = await LoadBoundaryAsync(userId, boundaryId, ct);
            var current = boundary.Period!;
            var previous = await PreviousPeriodAsync(userId, current, ct);
            var entries = await _db.LedgerEntries
                .Where(entry => entry.UserId == userId && entry.PeriodId == previous.Id)
                .ToListAsync(ct);

            var keys = entries.Where(entry => entryIds.Contains(entry.Id)).Select(GroupKey).ToHashSet();
            var moved = 0;
            foreach (var entry in entries.Where(entry => keys.Contains(GroupKey(entry))))
            {
                entry.PeriodId = current.Id;
                entry.DueDate = DueDateIn(entry.ValueDate ?? entry.DueDate, current.Year, current.Month);
                entry.UpdatedAt = _clock.UtcNow;
                moved++;
            }

            await _db.SaveChangesAsync(ct);
            return moved;
        }

        /// <summary>Pasa al mes de la nómina las previsiones pendientes elegidas.</summary>
        public async Task<int> MoveForecastsAsync(
            Guid userId, Guid boundaryId, IReadOnlyCollection<Guid> entryIds, CancellationToken ct)
        {
            var boundary = await LoadBoundaryAsync(userId, boundaryId, ct);
            var current = await _periods.GetOrOpenAsync(userId, boundary.Period!.Year, boundary.Period.Month, ct);
            var review = await ReviewAsync(userId, boundaryId, ct);
            var allowed = review.PendingForecasts.Where(item => item.CanMove).Select(item => item.Id).ToHashSet();
            if (entryIds.Count == 0 || entryIds.Any(id => !allowed.Contains(id)))
                throw new BusinessRuleException("Alguna previsión ya no se puede mover. Actualiza la revisión.");

            var previous = await PreviousPeriodAsync(userId, current, ct);
            var entries = await _db.LedgerEntries
                .Where(entry => entry.UserId == userId && entryIds.Contains(entry.Id))
                .ToListAsync(ct);
            var movedRuleIds = entries.Where(entry => entry.RecurringRuleId is not null)
                .Select(entry => entry.RecurringRuleId!.Value).ToList();
            var keptRuleIds = (await _db.LedgerEntries
                    .Where(other => other.UserId == userId && other.PeriodId == previous.Id &&
                        other.RecurringRuleId != null && movedRuleIds.Contains(other.RecurringRuleId.Value) &&
                        !entryIds.Contains(other.Id))
                    .Select(other => other.RecurringRuleId!.Value)
                    .ToListAsync(ct))
                .ToHashSet();
            var dueDate = new DateOnly(current.Year, current.Month, 1);
            foreach (var entry in entries)
            {
                if (entry.RecurringRuleId is { } ruleId && keptRuleIds.Add(ruleId))
                {
                    _db.LedgerEntries.Add(new LedgerEntry
                    {
                        UserId = userId,
                        PeriodId = previous.Id,
                        ConceptId = entry.ConceptId,
                        AccountId = entry.AccountId,
                        RecurringRuleId = ruleId,
                        Direction = entry.Direction,
                        Status = EntryStatus.Skipped,
                        DueDate = entry.DueDate,
                        ForecastAmount = entry.ForecastAmount,
                        Description = entry.Description,
                        Notes = $"{MovedNotePrefix}{current.Month:D2}/{current.Year}."
                    });
                }

                entry.PeriodId = current.Id;
                entry.DueDate = dueDate;
                entry.Status = dueDate < _clock.Today ? EntryStatus.Pending : EntryStatus.Planned;
                entry.UpdatedAt = _clock.UtcNow;
            }

            await _db.SaveChangesAsync(ct);
            return entries.Count;
        }

        private static bool IsPlanned(LedgerEntry entry) =>
            entry.RecurringRuleId is not null || entry.DebtScheduleItemId is not null ||
            entry.PersonalLoanId is not null || entry.SavingsGoalId is not null;

        private static Guid GroupKey(LedgerEntry entry) => entry.ImportRowId ?? entry.Id;

        private static IEnumerable<List<LedgerEntry>> MovableGroups(
            IReadOnlyList<LedgerEntry> entries, PayrollBoundary boundary)
        {
            var candidates = entries
                .Where(entry => entry.Status == EntryStatus.Paid && entry.ValueDate >= boundary.ReceivedOn &&
                    entry.Id != boundary.PayrollEntryId)
                .Select(GroupKey)
                .ToHashSet();
            foreach (var key in candidates)
            {
                var group = entries.Where(entry => GroupKey(entry) == key).ToList();
                if (group.Any(entry => IsPlanned(entry) || entry.Id == boundary.PayrollEntryId ||
                    entry.Status != EntryStatus.Paid)) continue;
                yield return group;
            }
        }

        private static LedgerEntry Primary(IReadOnlyList<LedgerEntry> group) =>
            group.FirstOrDefault(entry => entry.Fingerprint is not null &&
                !(entry.Description ?? string.Empty).StartsWith("Comisión: ", StringComparison.Ordinal))
            ?? group.FirstOrDefault(entry => entry.Fingerprint is not null)
            ?? group[0];

        private static PayrollReviewItemDto Item(
            LedgerEntry entry, PayrollBoundary boundary, string? reason, int linked) => new(
                entry.Id,
                entry.Description,
                entry.Concept?.Name,
                entry.Direction,
                entry.ActualAmount ?? entry.ForecastAmount,
                entry.DueDate,
                entry.ValueDate,
                entry.ValueDate == boundary.ReceivedOn,
                reason is null,
                reason,
                linked);

        private async Task<Dictionary<Guid, string>> BlockedReasonsAsync(
            Guid userId, IReadOnlyCollection<Guid> ids, CancellationToken ct)
        {
            var reasons = new Dictionary<Guid, string>();
            foreach (var id in await _db.LedgerEntries
                .Where(entry => entry.UserId == userId && ids.Contains(entry.Id) && entry.SettlementAllocatedAmount > 0m)
                .Select(entry => entry.Id).ToListAsync(ct))
                reasons.TryAdd(id, "Está incluido en una liquidación.");
            foreach (var id in await _db.SettlementLines
                .Where(line => line.Settlement!.UserId == userId && line.LedgerEntryId != null &&
                    ids.Contains(line.LedgerEntryId.Value) &&
                    (line.Kind == SettlementLineKind.Payment || line.Kind == SettlementLineKind.PaymentSent))
                .Select(line => line.LedgerEntryId!.Value).ToListAsync(ct))
                reasons.TryAdd(id, "Paga una liquidación.");
            foreach (var id in await _db.ZeusCareStays
                .Where(stay => stay.UserId == userId && stay.LedgerEntryId != null && ids.Contains(stay.LedgerEntryId.Value))
                .Select(stay => stay.LedgerEntryId!.Value).ToListAsync(ct))
                reasons.TryAdd(id, "Está vinculado a cuidados de Zeus.");
            foreach (var id in await _db.ZeusHourPasses
                .Where(pass => pass.UserId == userId && ids.Contains(pass.LedgerEntryId))
                .Select(pass => pass.LedgerEntryId).ToListAsync(ct))
                reasons.TryAdd(id, "Está vinculado a un bono de Zeus.");
            return reasons;
        }

        private async Task<PayrollBoundary> LoadBoundaryAsync(Guid userId, Guid boundaryId, CancellationToken ct) =>
            await _db.PayrollBoundaries
                .Include(boundary => boundary.Period)
                .Include(boundary => boundary.PayrollEntry)
                .FirstOrDefaultAsync(boundary => boundary.Id == boundaryId && boundary.UserId == userId, ct)
            ?? throw new NotFoundException("La nómina marcada no existe.");

        private async Task<MonthlyPeriod> PreviousPeriodAsync(Guid userId, MonthlyPeriod current, CancellationToken ct)
        {
            var (year, month) = PeriodProvisioner.PreviousMonth(current.Year, current.Month);
            var previous = await _db.MonthlyPeriods
                .FirstOrDefaultAsync(period => period.UserId == userId && period.Year == year && period.Month == month, ct)
                ?? throw new BusinessRuleException("El mes anterior no existe.");
            if (previous.Status == PeriodStatus.Closed || current.Status == PeriodStatus.Closed)
                throw new BusinessRuleException("Para mover movimientos, los dos meses deben estar abiertos.");
            return previous;
        }

        private static PayrollBoundaryDto Map(PayrollBoundary boundary) => new(
            boundary.Id,
            boundary.Period!.Year,
            boundary.Period.Month,
            boundary.ReceivedOn,
            boundary.PayrollEntryId,
            boundary.PayrollEntry?.Description,
            boundary.PayrollEntry?.ActualAmount ?? boundary.PayrollEntry?.ForecastAmount ?? 0m);

        private static DateOnly LastDayOf(int year, int month) =>
            new(year, month, DateTime.DaysInMonth(year, month));
    }
}
