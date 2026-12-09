using System.Security.Cryptography;
using System.Text;
using System.Data;
using Microsoft.EntityFrameworkCore;
using PersonalFinance.Api.Common.Exceptions;
using PersonalFinance.Api.Common.Interfaces;
using PersonalFinance.Api.Data;
using PersonalFinance.Api.Features.Settlements;
using PersonalFinance.Domain.Ledger.Calculations;
using PersonalFinance.Domain.Ledger.Entities;
using PersonalFinance.Domain.Ledger.Enums;
using PersonalFinance.Api.Features.Reminders;
using PersonalFinance.Api.Models.Entities;

namespace PersonalFinance.Api.Features.Ledger.Common
{
    public sealed record ImportApplicationResult(
        bool Success,
        int Applied,
        Guid BatchId,
        string? Error = null,
        int UnassignedRows = 0,
        bool Conflict = false,
        bool NotFound = false,
        int MatchedForecasts = 0,
        int SettlementPayments = 0,
        IReadOnlyList<Guid>? PayrollBoundaryIds = null);

    public interface IImportBatchApplicationService
    {
        Task<ImportApplicationResult> ApplyAsync(Guid userId, Guid batchId, CancellationToken ct);

        /// <summary>
        /// Con qué previsión se emparejaría cada fila si el lote se aplicara ahora.
        /// No modifica nada: sirve para revisar el extracto antes de aplicarlo.
        /// </summary>
        Task<IReadOnlyList<ImportForecastPreview>> PreviewForecastMatchesAsync(
            Guid userId, ImportBatch batch, CancellationToken ct);
    }

    /// <summary>Previsión que absorbería una fila: un asiento ya generado o una regla aún sin generar.</summary>
    public sealed record ImportForecastPreview(
        Guid RowId,
        DateOnly DueDate,
        decimal ForecastAmount,
        Guid? EntryId,
        Guid? RuleId,
        Guid ConceptId);

    public sealed class ImportBatchApplicationService : IImportBatchApplicationService
    {
        private const int ForecastMatchWindowDays = 5;

        private sealed record ForecastMatch(
            ImportRow Row,
            Guid ConceptId,
            EntryDirection Direction,
            DateOnly DueDate,
            decimal ForecastAmount,
            LedgerEntry? Entry,
            RecurringRule? Rule,
            bool OtherConcept = false)
        {
            public int Rank => OtherConcept ? 1 : 0;

            public string Key => Entry is not null
                ? $"entry:{Entry.Id}"
                : $"rule:{Rule!.Id}:{DueDate.Year:D4}-{DueDate.Month:D2}";

            public decimal AmountGap => Math.Abs(Math.Abs(Row.Amount) - ForecastAmount);

            public int DayGap => Math.Abs(DueDate.DayNumber - Row.ValueDate.DayNumber);
        }

        private readonly AppDbContext _db;
        private readonly PeriodProvisioner _periods;
        private readonly PayrollBoundaryService _payroll;

        public ImportBatchApplicationService(
            AppDbContext db, PeriodProvisioner periods, PayrollBoundaryService? payroll = null)
        {
            _db = db;
            _periods = periods;
            _payroll = payroll ?? new PayrollBoundaryService(db, new PersonalFinance.Api.Common.Services.SystemClock(), periods);
        }

        public async Task<ImportApplicationResult> ApplyAsync(
            Guid userId,
            Guid batchId,
            CancellationToken ct)
        {
            await using var transaction = _db.Database.CurrentTransaction is null
                ? await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
            var result = await ApplyCoreAsync(userId, batchId, ct);
            if (result.Success && transaction is not null)
                await transaction.CommitAsync(ct);
            return result;
        }

        private async Task<ImportApplicationResult> ApplyCoreAsync(
            Guid userId, Guid batchId, CancellationToken ct)
        {
            var batch = await _db.ImportBatches
                .Include(item => item.Rows)
                    .ThenInclude(row => row.Allocations)
                .Include(item => item.Rows)
                    .ThenInclude(row => row.PlannedAllocations)
                .FirstOrDefaultAsync(
                    item => item.Id == batchId && item.UserId == userId,
                    ct);
            if (batch is null)
                return new(false, 0, batchId, NotFound: true);
            if (batch.Status == ImportBatchStatus.Applied)
                return new(false, 0, batchId, "El lote ya se ha aplicado.", Conflict: true);
            if (batch.Status == ImportBatchStatus.Discarded)
                return new(false, 0, batchId, "El lote está descartado.", Conflict: true);
            if (batch.Rows.Count == 0)
                return new(false, 0, batchId, "El lote no contiene movimientos para aplicar.");

            if (batch.Rows.Any(row => row.Status == ImportRowStatus.Pending &&
                row.Allocations.Any(part => part.PlannedEntryId.HasValue || part.SettlementId.HasValue) &&
                (ImportPlannedLinks.HasLink(row) || ImportObligationLinks.HasLink(row) ||
                 row.PasanacoParticipantId is not null ||
                 row.Allocations.Any(part => part.CounterpartyId.HasValue ||
                     (part.PlannedEntryId.HasValue && part.SettlementId.HasValue)))))
                return new(false, 0, batchId, "El reparto tiene vínculos incompatibles. Revisa cada parte.", Conflict: true);
            var splitLinks = ImportSplitLinks.Project(batch.Rows).ToList();
            var splitLinksByPart = splitLinks.ToDictionary(link => link.Part.Id, link => link.Row);
            var effectiveRows = batch.Rows.Concat(splitLinks.Select(link => link.Row)).ToList();

            // Rows the user deducts from a planned entry: each one is booked as its own movement
            // and the planned entry is reduced (or closed) instead of being auto-matched.
            var linkedRows = effectiveRows.Where(ImportPlannedLinks.Deducts).ToList();
            var linkedEntryIds = linkedRows.SelectMany(ImportPlannedLinks.Links)
                .Select(link => link.PlannedEntryId).ToHashSet();
            var plannedById = linkedEntryIds.Count == 0
                ? new Dictionary<Guid, LedgerEntry>()
                : await _db.LedgerEntries
                    .Include(entry => entry.Period)
                    .Include(entry => entry.Concept)
                    .Where(entry => entry.UserId == userId && linkedEntryIds.Contains(entry.Id))
                    .ToDictionaryAsync(entry => entry.Id, ct);
            var deductedRows = linkedRows
                .Where(row => ImportPlannedLinks.IsValidLinks(row, plannedById))
                .ToList();
            foreach (var row in effectiveRows.Where(row => row.Status == ImportRowStatus.Pending &&
                row.PlannedAllocations.Count > 0 && row.Allocations.Count == 0))
            {
                var error = ImportPlannedLinks.AllocationError(row, ImportPlannedLinks.Links(row).ToList(), plannedById);
                if (error is not null) return new(false, 0, batchId, error, Conflict: true);
                var conceptId = row.ConfirmedConceptId ?? row.SuggestedConceptId;
                if (conceptId is not null && conceptId != plannedById[row.PlannedAllocations.First().PlannedEntryId].ConceptId)
                    return new(false, 0, batchId, "La categoría del movimiento no coincide con la de los previstos del reparto.", Conflict: true);
                error = await ImportPlannedLinks.CareAllocationErrorAsync(
                    _db, userId, ImportPlannedLinks.Links(row).ToList(), plannedById, ct,
                    allowPasses: batch.Rows.Contains(row));
                if (error is not null) return new(false, 0, batchId, error, Conflict: true);
            }
            var deductedRowIds = deductedRows.Select(row => row.Id).ToHashSet();
            var deductedEntryIds = deductedRows.SelectMany(ImportPlannedLinks.Links)
                .Select(link => link.PlannedEntryId).ToHashSet();
            var legacyDeductedEntryIds = deductedRows.Where(row => row.PlannedAllocations.Count == 0)
                .SelectMany(ImportPlannedLinks.Links).Select(link => link.PlannedEntryId).ToHashSet();
            if (await _db.ZeusCareStays.AnyAsync(stay =>
                stay.UserId == userId && stay.LedgerEntryId.HasValue
                && legacyDeductedEntryIds.Contains(stay.LedgerEntryId.Value), ct))
                return new(false, 0, batchId,
                    "Una previsión está vinculada a cuidados de Zeus. No la reduzcas como un previsto genérico: deja que se empareje con el pago o importa el Bizum y vincúlalo desde «Zeus».",
                    Conflict: true);
            if (await _db.ZeusHourPasses.AnyAsync(pass =>
                pass.UserId == userId && legacyDeductedEntryIds.Contains(pass.LedgerEntryId), ct))
                return new(false, 0, batchId,
                    "Una previsión compra un bono de Zeus. No la reduzcas como un previsto genérico: deja que se empareje con el pago o confírmala desde «Zeus».",
                    Conflict: true);
            var explicitEntryIds = deductedRows.SelectMany(row => row.PlannedAllocations)
                .Select(link => link.PlannedEntryId).ToHashSet();
            foreach (var id in explicitEntryIds)
            {
                var total = deductedRows.SelectMany(ImportPlannedLinks.Links)
                    .Where(link => link.PlannedEntryId == id).Sum(link => link.Amount);
                if (total > plannedById[id].ForecastAmount + ImportPlannedLinks.CoverTolerance)
                    return new(false, 0, batchId, "El reparto supera lo pendiente de un previsto. Actualiza los importes antes de aplicar.", Conflict: true);
            }
            var allocatedCareStays = await _db.ZeusCareStays
                .Where(stay => stay.UserId == userId && stay.LedgerEntryId.HasValue &&
                    explicitEntryIds.Contains(stay.LedgerEntryId.Value))
                .ToListAsync(ct);
            var allocatedPassEntryIds = (await _db.ZeusHourPasses
                .Where(pass => pass.UserId == userId && explicitEntryIds.Contains(pass.LedgerEntryId))
                .Select(pass => pass.LedgerEntryId)
                .ToListAsync(ct)).ToHashSet();
            if (deductedRows.Any(row => !batch.Rows.Contains(row) &&
                ImportPlannedLinks.Links(row).Any(link => allocatedPassEntryIds.Contains(link.PlannedEntryId))))
                return new(false, 0, batchId,
                    "Una previsión compra un bono de Zeus y no se puede vincular a una parte de un movimiento dividido.",
                    Conflict: true);
            foreach (var plannedId in deductedEntryIds)
            {
                var plannedPeriod = plannedById[plannedId].Period;
                if (plannedPeriod?.Status == PeriodStatus.Closed)
                    return new(
                        false,
                        0,
                        batchId,
                        $"El periodo {plannedPeriod.Year}-{plannedPeriod.Month:D2} de un previsto del que descuentas movimientos está cerrado.",
                        Conflict: true);
            }

            Guid? FallbackConcept(ImportRow row) =>
                row.Allocations.Count == 0 &&
                ImportPlannedLinks.Links(row).Select(link => (Guid?)link.PlannedEntryId).FirstOrDefault() is { } plannedId &&
                plannedById.TryGetValue(plannedId, out var planned)
                    ? planned.ConceptId
                    : null;

            var unassigned = batch.Rows.Count(row =>
                row.Status == ImportRowStatus.Pending &&
                row.Allocations.Count == 0 &&
                row.ConfirmedConceptId is null &&
                row.SuggestedConceptId is null &&
                FallbackConcept(row) is null);
            if (unassigned > 0)
                return new(false, 0, batchId, "Hay filas sin concepto asignado.", unassigned);

            var accountId = batch.AccountId;
            if (accountId is null)
                return new(false, 0, batchId, "El lote no tiene cuenta.");

            var concepts = await _db.Concepts
                .Where(concept => concept.UserId == userId)
                .ToDictionaryAsync(concept => concept.Id, ct);
            var sharedPersonIds = batch.Rows.Where(row => row.Status == ImportRowStatus.Pending).SelectMany(row => row.Allocations)
                .Where(part => part.CounterpartyId.HasValue).Select(part => part.CounterpartyId!.Value).ToHashSet();
            var activeSharedPeople = (await _db.Counterparties
                .Where(person => person.UserId == userId && person.IsActive && sharedPersonIds.Contains(person.Id))
                .Select(person => person.Id).ToListAsync(ct)).ToHashSet();
            if (!sharedPersonIds.SetEquals(activeSharedPeople))
                return new(false, 0, batchId, "Alguna persona del reparto ya no está disponible. Revisa el gasto compartido.", Conflict: true);
            var feeConcept = concepts.Values.FirstOrDefault(concept =>
                string.Equals(
                    concept.Name,
                    "Comisiones bancarias",
                    StringComparison.OrdinalIgnoreCase));
            var mirrorAccountByConcept = (await _db.Accounts
                    .Where(account =>
                        account.UserId == userId &&
                        account.IsActive &&
                        account.TransferConceptId != null)
                    .OrderBy(account => account.CreatedAt)
                    .ToListAsync(ct))
                .GroupBy(account => account.TransferConceptId!.Value)
                .ToDictionary(group => group.Key, group => group.First());
            var existingFingerprints = (await _db.LedgerEntries
                    .Where(entry => entry.UserId == userId && entry.Fingerprint != null)
                    .Select(entry => entry.Fingerprint!)
                    .ToListAsync(ct))
                .ToHashSet(StringComparer.Ordinal);
            var obligationValidation = await ImportObligationLinks.ValidateAsync(
                _db, userId, effectiveRows.Where(row => !existingFingerprints.Contains(row.Fingerprint)), ct);
            if (obligationValidation.Error is { } obligationError)
                return new(false, 0, batchId, obligationError, Conflict: true);
            if (batch.Rows.Any(row => row.Status == ImportRowStatus.Pending && ImportObligationLinks.HasLink(row)
                && (row.ConfirmedConceptId ?? row.SuggestedConceptId) is { } id && mirrorAccountByConcept.ContainsKey(id)))
                return new(false, 0, batchId, "Un traspaso entre tus propias cuentas no puede pagar una deuda.", Conflict: true);
            var plannedMatches = await FindForecastMatchesAsync(
                userId,
                accountId.Value,
                batch.Rows.Where(row =>
                    row.Status == ImportRowStatus.Pending &&
                    EntersAsPaid(row) &&
                    row.Allocations.Count == 0 &&
                    !ImportObligationLinks.HasLink(row) &&
                    row.PasanacoParticipantId is null &&
                    !deductedRowIds.Contains(row.Id) &&
                    !existingFingerprints.Contains(row.Fingerprint)),
                deductedEntryIds,
                ct);
            var matchByRowId = plannedMatches.ToDictionary(match => match.Row.Id);
            var matchedCareEntryIds = plannedMatches.Where(match => match.Entry is not null)
                .Select(match => match.Entry!.Id).ToList();
            var careAmounts = await _db.ZeusCareStays.Where(stay => stay.UserId == userId
                    && stay.LedgerEntryId.HasValue && matchedCareEntryIds.Contains(stay.LedgerEntryId.Value))
                .GroupBy(stay => stay.LedgerEntryId!.Value)
                .Select(group => new { Id = group.Key, Amount = group.Sum(stay => stay.Amount) })
                .ToDictionaryAsync(item => item.Id, item => item.Amount, ct);
            if (plannedMatches.Any(match => match.Entry is not null
                && careAmounts.GetValueOrDefault(match.Entry.Id) > Math.Abs(match.Row.Amount)))
                return new(false, 0, batchId,
                    "Un pago no cubre todos los cuidados de Zeus vinculados a su previsión. Revisa sus precios o importa el movimiento por separado y vincúlalo desde «Zeus».",
                    Conflict: true);
            var monthByRow = new Dictionary<Guid, FinancialMonth>();
            var bookableRows = batch.Rows
                .Where(row => row.Status == ImportRowStatus.Pending && !existingFingerprints.Contains(row.Fingerprint))
                .ToList();
            var payrollRows = bookableRows.Where(row => row.PayrollPeriodMonth is not null).ToList();
            foreach (var row in payrollRows)
            {
                var payrollMonth = row.PayrollPeriodMonth!.Value;
                var payrollConceptId = row.ConfirmedConceptId ?? row.SuggestedConceptId;
                if (row.Amount <= 0m || row.Allocations.Count > 0 || !EntersAsPaid(row) ||
                    ImportObligationLinks.HasLink(row) || row.PasanacoParticipantId is not null ||
                    deductedRowIds.Contains(row.Id) || payrollConceptId is null ||
                    !concepts.TryGetValue(payrollConceptId.Value, out var payrollConcept) ||
                    payrollConcept.Kind == ConceptKind.Transfer)
                    return new(false, 0, batchId,
                        $"La fila {row.RowNumber} está marcada como nómina: debe ser un cobro completado, con un concepto de ingreso y sin dividir ni vincular.",
                        Conflict: true);
                if (!PayrollBoundaryService.IsValidPayrollMonth(SettledOn(row), payrollMonth.Year, payrollMonth.Month))
                    return new(false, 0, batchId,
                        $"La nómina de la fila {row.RowNumber} solo puede iniciar el mes en que se cobró o el siguiente.",
                        Conflict: true);
                if (matchByRowId.TryGetValue(row.Id, out var payrollMatch) &&
                    (payrollMatch.DueDate.Year != payrollMonth.Year || payrollMatch.DueDate.Month != payrollMonth.Month))
                    return new(false, 0, batchId,
                        $"La fila {row.RowNumber} está marcada como nómina de {payrollMonth.Month:D2}/{payrollMonth.Year}, pero coincide con una previsión de {payrollMatch.DueDate.Month:D2}/{payrollMatch.DueDate.Year}. Revisa la marca.",
                        Conflict: true);
            }
            if (bookableRows.FirstOrDefault(row => PayrollBoundaryService.NeedsPayrollAnswer(row, concepts)) is { } unanswered)
                return new(false, 0, batchId,
                    $"La fila {unanswered.RowNumber} es una nómina: indica qué mes abre o si es una paga extra antes de aplicar el lote.",
                    Conflict: true);
            if (payrollRows.GroupBy(row => row.PayrollPeriodMonth).Any(group => group.Count() > 1))
                return new(false, 0, batchId, "Hay más de una fila marcada como nómina del mismo mes.", Conflict: true);

            var payrollPoints = await _payroll.LoadPointsAsync(userId, ct);
            payrollPoints.AddRange(payrollRows.Select(row =>
                new PayrollPoint(SettledOn(row), row.PayrollPeriodMonth!.Value.Year, row.PayrollPeriodMonth.Value.Month)));
            foreach (var row in bookableRows)
            {
                monthByRow[row.Id] = row.PayrollPeriodMonth is { } payrollMonth
                    ? new FinancialMonth(payrollMonth.Year, payrollMonth.Month, false)
                    : PayrollBoundaryService.Resolve(payrollPoints, row.ValueDate, row.AfterPayrollOnSameDay);
                if (monthByRow[row.Id].NeedsDecision && !matchByRowId.ContainsKey(row.Id) && WillBook(row))
                    return new(false, 0, batchId, SameDayQuestion(row), Conflict: true);
            }
            bool WillBook(ImportRow row) =>
                row.Allocations.Count > 0 ||
                (row.ConfirmedConceptId ?? row.SuggestedConceptId ?? FallbackConcept(row)) is Guid id && concepts.ContainsKey(id);
            (int Year, int Month) MonthOf(ImportRow row) => (monthByRow[row.Id].Year, monthByRow[row.Id].Month);
            DateOnly DueFor(ImportRow row) => PayrollBoundaryService.DueDateIn(row.ValueDate, monthByRow[row.Id].Year, monthByRow[row.Id].Month);

            var periods = new Dictionary<(int Year, int Month), MonthlyPeriod>();
            foreach (var month in batch.Rows
                         .Where(row => row.Status == ImportRowStatus.Pending)
                         .Where(row => !existingFingerprints.Contains(row.Fingerprint) && !matchByRowId.ContainsKey(row.Id))
                         .Select(MonthOf)
                         .Concat(plannedMatches.Select(match => (match.DueDate.Year, match.DueDate.Month)))
                         .Distinct())
            {
                var period = await _periods.GetOrOpenAsync(
                    userId,
                    month.Year,
                    month.Month,
                    ct);
                if (period.Status == PeriodStatus.Closed)
                    return new(
                        false,
                        0,
                        batchId,
                        $"El periodo {period.Year}-{period.Month:D2} está cerrado.",
                        Conflict: true);

                periods[month] = period;
            }

            foreach (var match in plannedMatches.Where(match => match.Entry is null))
            {
                var period = periods[(match.DueDate.Year, match.DueDate.Month)];
                if (period.Status == PeriodStatus.Closed)
                {
                    return new(
                        false,
                        0,
                        batchId,
                        $"El periodo {period.Year}-{period.Month:D2} de una previsión coincidente está cerrado.",
                        Conflict: true);
                }
            }

            // Al abrir el mes, cada regla ya generó su previsión: se busca en todo el mes porque
            // el día pudo cambiar. Si no aparece, el movimiento entra como nuevo (sin bloquear).
            var ruleEntryByRowId = new Dictionary<Guid, LedgerEntry>();
            foreach (var match in plannedMatches.Where(match => match.Entry is null))
            {
                var ruleId = match.Rule!.Id;
                var matchMonth = new DateOnly(match.DueDate.Year, match.DueDate.Month, 1);
                var afterMatchMonth = matchMonth.AddMonths(1);
                var ruleEntry = await _db.LedgerEntries
                    .FirstOrDefaultAsync(entry =>
                        entry.UserId == userId &&
                        entry.RecurringRuleId == ruleId &&
                        entry.DueDate >= matchMonth &&
                        entry.DueDate < afterMatchMonth &&
                        entry.Status != EntryStatus.Paid &&
                        entry.Status != EntryStatus.Skipped &&
                        !deductedEntryIds.Contains(entry.Id),
                        ct);
                if (ruleEntry is not null)
                {
                    ruleEntryByRowId[match.Row.Id] = ruleEntry;
                    continue;
                }

                matchByRowId.Remove(match.Row.Id);
                if (monthByRow[match.Row.Id].NeedsDecision)
                    return new(false, 0, batchId, SameDayQuestion(match.Row), Conflict: true);
                var rowMonth = MonthOf(match.Row);
                if (periods.ContainsKey(rowMonth)) continue;

                var rowPeriod = await _periods.GetOrOpenAsync(userId, rowMonth.Year, rowMonth.Month, ct);
                if (rowPeriod.Status == PeriodStatus.Closed)
                    return new(
                        false,
                        0,
                        batchId,
                        $"El periodo {rowPeriod.Year}-{rowPeriod.Month:D2} está cerrado.",
                        Conflict: true);

                periods[rowMonth] = rowPeriod;
            }

            var applied = 0;
            var matchedForecasts = 0;
            var bookedDeductions = new List<(Guid PlannedEntryId, decimal Amount)>();
            var deductionEntries = new List<(Guid PlannedEntryId, LedgerEntry Entry)>();
            var settlementCandidates = new List<SettlementPaymentCandidate>();
            var pasanacoRows = new List<ImportRow>();
            var settledForecasts = new List<LedgerEntry>();
            var bookedObligations = new List<ImportRow>();
            foreach (var row in batch.Rows.Where(row => row.Status == ImportRowStatus.Pending))
            {
                var isSplit = row.Allocations.Count > 0;
                var conceptId = isSplit ? null : row.ConfirmedConceptId ?? row.SuggestedConceptId ?? FallbackConcept(row);
                if (!isSplit && (conceptId is null || !concepts.TryGetValue(conceptId.Value, out _)))
                    continue;
                if (!existingFingerprints.Add(row.Fingerprint))
                {
                    row.Status = ImportRowStatus.Duplicate;
                    continue;
                }
                if (row.Fee != 0m && feeConcept is null)
                    return new(
                        false,
                        0,
                        batchId,
                        "Falta el concepto 'Comisiones bancarias': prepara el plan de cuentas antes de aplicar.");

                var isPaid = EntersAsPaid(row);
                var amount = Math.Abs(row.Amount);
                if (isSplit)
                {
                    var sharedParts = row.Allocations.Where(part => part.CounterpartyId.HasValue).ToList();
                    var isSharedExpense = sharedParts.Count > 0;
                    var ownParts = row.Allocations.Where(part => !part.CounterpartyId.HasValue).ToList();
                    if (isSharedExpense && (ownParts.Count > 1 ||
                        sharedParts.Select(part => part.CounterpartyId).Distinct().Count() != sharedParts.Count ||
                        row.Amount >= 0m || !isPaid || !concepts.TryGetValue(sharedParts[0].ConceptId, out var advanceConcept) ||
                        sharedParts.Any(part => part.ConceptId != advanceConcept.Id) ||
                        advanceConcept.Kind != ConceptKind.Transfer || advanceConcept.Name != SharedExpenseImport.ConceptName ||
                        mirrorAccountByConcept.ContainsKey(advanceConcept.Id)))
                        return new(false, 0, batchId, "El reparto compartido ya no es válido. Vuelve a revisarlo.", Conflict: true);
                    if ((!isSharedExpense && row.Allocations.Count < 2) ||
                        (!isSharedExpense && (row.Allocations.Count > 3 ||
                            row.Allocations.Select(allocation => allocation.ConceptId).Distinct().Count() != row.Allocations.Count)) ||
                        row.Allocations.Sum(allocation => allocation.Amount) != amount ||
                        row.Allocations.Any(allocation =>
                            allocation.Amount <= 0m ||
                            decimal.Round(allocation.Amount, 2) != allocation.Amount ||
                            !concepts.TryGetValue(allocation.ConceptId, out var allocationConcept) ||
                            !allocationConcept.IsActive ||
                            (allocation.CounterpartyId.HasValue
                                ? allocationConcept.Kind != ConceptKind.Transfer
                                : !ImportSplitLinks.IsAllowedPartConcept(allocationConcept, row.Amount, mirrorAccountByConcept.Keys))))
                    {
                        return new(
                            false,
                            0,
                            batchId,
                            $"La división de la fila {row.RowNumber} ya no es válida. Vuelve a revisarla.",
                            Conflict: true);
                    }

                    var period = periods[MonthOf(row)];
                    var direction = row.Amount > 0m ? EntryDirection.In : EntryDirection.Out;
                    var firstEntry = true;
                    foreach (var allocation in row.Allocations.OrderBy(item => item.SortOrder))
                    {
                        var allocationEntry = new LedgerEntry
                        {
                            UserId = userId,
                            PeriodId = period.Id,
                            ConceptId = allocation.ConceptId,
                            AccountId = accountId,
                            Direction = direction,
                            IsTransfer = concepts[allocation.ConceptId].Kind == ConceptKind.Transfer,
                            Status = isPaid ? EntryStatus.Paid : row.ClassifiedStatus,
                            DueDate = DueFor(row),
                            ValueDate = isPaid ? SettledOn(row) : null,
                            ForecastAmount = allocation.Amount,
                            ActualAmount = isPaid ? allocation.Amount : null,
                            Description = row.RawDescription,
                            ImportRowId = row.Id,
                            Fingerprint = firstEntry ? row.Fingerprint : null
                        };
                        _db.LedgerEntries.Add(allocationEntry);
                        if (isPaid && splitLinksByPart.TryGetValue(allocation.Id, out var linkedPart))
                        {
                            linkedPart.LedgerEntryId = allocationEntry.Id;
                            if (allocation.PlannedEntryId is { } plannedId)
                            {
                                allocationEntry.Notes = $"Descontado del previsto «{PlannedName(plannedById[plannedId], concepts)}».";
                                bookedDeductions.Add((plannedId, allocation.Amount));
                                deductionEntries.Add((plannedId, allocationEntry));
                                foreach (var stay in allocatedCareStays.Where(stay => stay.LedgerEntryId == plannedId))
                                {
                                    stay.LedgerEntryId = allocationEntry.Id;
                                    stay.LedgerEntry = allocationEntry;
                                }
                            }
                            else if (deductedRows.Contains(linkedPart))
                            {
                                var links = ImportPlannedLinks.Links(linkedPart).ToList();
                                allocationEntry.Notes = ImportPlannedLinks.AppendNote(null, "Repartido entre " + string.Join("; ", links.Select(link =>
                                    $"«{PlannedName(plannedById[link.PlannedEntryId], concepts)}» ({plannedById[link.PlannedEntryId].DueDate:dd/MM/yyyy}): {ImportPlannedLinks.Money(link.Amount)}")) + ".");
                                bookedDeductions.AddRange(links);
                                deductionEntries.AddRange(links.Select(link => (link.PlannedEntryId, allocationEntry)));
                                foreach (var stay in allocatedCareStays.Where(stay => links.Any(link => link.PlannedEntryId == stay.LedgerEntryId)))
                                {
                                    stay.LedgerEntryId = allocationEntry.Id;
                                    stay.LedgerEntry = allocationEntry;
                                }
                            }
                            if (allocation.SettlementId.HasValue)
                            {
                                linkedPart.Status = ImportRowStatus.Accepted;
                                bookedObligations.Add(linkedPart);
                            }
                        }
                        if (allocation.CounterpartyId is { } personId)
                        {
                            allocationEntry.Notes = "Parte adelantada por un gasto compartido; pendiente de devolución.";
                            await SharedExpenseImport.AddAdvanceAsync(_db, userId, personId, allocationEntry, amount, DateTime.UtcNow, ct);
                        }
                        if (firstEntry) row.LedgerEntryId = allocationEntry.Id;
                        firstEntry = false;
                    }

                    if (row.Fee != 0m && feeConcept is not null)
                    {
                        var feeFingerprint = CreateFeeFingerprint(row.Fingerprint);
                        if (existingFingerprints.Add(feeFingerprint))
                        {
                            _db.LedgerEntries.Add(new LedgerEntry
                            {
                                UserId = userId,
                                PeriodId = period.Id,
                                ConceptId = feeConcept.Id,
                                AccountId = accountId,
                                Direction = EntryDirection.Out,
                                Status = isPaid ? EntryStatus.Paid : row.ClassifiedStatus,
                                DueDate = DueFor(row),
                                ValueDate = isPaid ? SettledOn(row) : null,
                                ForecastAmount = row.Fee,
                                ActualAmount = isPaid ? row.Fee : null,
                                Description = $"Comisión: {row.RawDescription}",
                                ImportRowId = row.Id,
                                Fingerprint = feeFingerprint
                            });
                        }
                    }

                    row.Status = ImportRowStatus.Accepted;
                    if (row.PasanacoParticipantId is not null && row.Amount > 0m) pasanacoRows.Add(row);
                    applied++;
                    continue;
                }

                var concept = concepts[conceptId!.Value];
                var match = isPaid && matchByRowId.TryGetValue(row.Id, out var plannedMatch) ? plannedMatch : null;
                var forecastEntry = match is null ? null : match.Entry ?? ruleEntryByRowId[row.Id];
                if (match is not null && forecastEntry is not null)
                {
                    if (forecastEntry.Status is EntryStatus.Paid or EntryStatus.Skipped)
                    {
                        return new(
                            false,
                            0,
                            batchId,
                            "La previsión coincidente ya no está disponible. Actualiza la revisión del archivo antes de aplicar.",
                            Conflict: true);
                    }

                    matchedForecasts++;
                    forecastEntry.Status = EntryStatus.Paid;
                    forecastEntry.ActualAmount = amount;
                    forecastEntry.ValueDate = SettledOn(row);
                    forecastEntry.AccountId = accountId;
                    forecastEntry.IsTransfer = concepts[match.ConceptId].Kind == ConceptKind.Transfer;
                    forecastEntry.ImportRowId = row.Id;
                    forecastEntry.Fingerprint = row.Fingerprint;
                    forecastEntry.Description = row.RawDescription;
                    forecastEntry.UpdatedAt = DateTime.UtcNow;
                    row.LedgerEntryId = forecastEntry.Id;
                    settledForecasts.Add(forecastEntry);
                    AddTransferMirror(forecastEntry, mirrorAccountByConcept);
                    if (!forecastEntry.IsTransfer)
                        settlementCandidates.Add(new(forecastEntry.Id, row.RawDescription, row.Amount, row.ValueDate));

                    // El saldo inicial es el real del banco en la fecha de apertura: un movimiento
                    // anterior ya está incluido en él, así que emparejarlo no debe modificarlo.
                    if (row.Fee != 0m && feeConcept is not null)
                    {
                        var feeFingerprint = CreateFeeFingerprint(row.Fingerprint);
                        if (existingFingerprints.Add(feeFingerprint))
                        {
                            var period = periods[(match.DueDate.Year, match.DueDate.Month)];
                            _db.LedgerEntries.Add(new LedgerEntry
                            {
                                UserId = userId,
                                PeriodId = period.Id,
                                ConceptId = feeConcept.Id,
                                AccountId = accountId,
                                Direction = EntryDirection.Out,
                                Status = EntryStatus.Paid,
                                DueDate = match.DueDate,
                                ValueDate = SettledOn(row),
                                ForecastAmount = row.Fee,
                                ActualAmount = row.Fee,
                                Description = $"Comisión: {row.RawDescription}",
                                ImportRowId = row.Id,
                                Fingerprint = feeFingerprint
                            });
                        }
                    }
                }
                else
                {
                    var period = periods[MonthOf(row)];
                    var passLinks = isPaid && deductedRowIds.Contains(row.Id)
                        ? ImportPlannedLinks.Links(row).Where(link => allocatedPassEntryIds.Contains(link.PlannedEntryId)).ToList()
                        : new List<(Guid PlannedEntryId, decimal Amount)>();
                    foreach (var passLink in passLinks)
                    {
                        var passEntry = plannedById[passLink.PlannedEntryId];
                        passEntry.Status = EntryStatus.Paid;
                        passEntry.ActualAmount = passLink.Amount;
                        passEntry.ValueDate = SettledOn(row);
                        passEntry.AccountId = accountId;
                        passEntry.ImportRowId = row.Id;
                        passEntry.Notes = ImportPlannedLinks.AppendNote(
                            passEntry.Notes, $"Pagado con el movimiento «{row.RawDescription}».");
                        passEntry.UpdatedAt = DateTime.UtcNow;
                        settledForecasts.Add(passEntry);
                        amount -= passLink.Amount;
                    }
                    var importedEntry = new LedgerEntry
                    {
                        UserId = userId,
                        PeriodId = period.Id,
                        ConceptId = concept.Id,
                        AccountId = accountId,
                        Direction = row.Amount >= 0 ? EntryDirection.In : EntryDirection.Out,
                        IsTransfer = concept.Kind == ConceptKind.Transfer,
                        Status = isPaid ? EntryStatus.Paid : row.ClassifiedStatus,
                        DueDate = DueFor(row),
                        ValueDate = isPaid ? SettledOn(row) : null,
                        ForecastAmount = amount,
                        ActualAmount = isPaid ? amount : null,
                        Description = row.RawDescription,
                        ImportRowId = row.Id,
                        Fingerprint = row.Fingerprint
                    };
                    if (isPaid && deductedRowIds.Contains(row.Id))
                    {
                        var links = ImportPlannedLinks.Links(row).ToList();
                        importedEntry.Notes = row.PlannedAllocations.Count == 0
                            ? $"Descontado del previsto «{PlannedName(plannedById[links[0].PlannedEntryId], concepts)}»."
                            : ImportPlannedLinks.AppendNote(null, "Repartido entre " + string.Join("; ", links.Select(link =>
                                $"«{PlannedName(plannedById[link.PlannedEntryId], concepts)}» ({plannedById[link.PlannedEntryId].DueDate:dd/MM/yyyy}): {ImportPlannedLinks.Money(link.Amount)}")) + ".");
                        links = links.Except(passLinks).ToList();
                        bookedDeductions.AddRange(links);
                        deductionEntries.AddRange(links.Select(link => (link.PlannedEntryId, importedEntry)));
                        foreach (var link in links)
                        {
                            foreach (var stay in allocatedCareStays.Where(stay => stay.LedgerEntryId == link.PlannedEntryId))
                            {
                                stay.LedgerEntryId = importedEntry.Id;
                                stay.LedgerEntry = importedEntry;
                            }
                        }
                    }
                    _db.LedgerEntries.Add(importedEntry);
                    row.LedgerEntryId = importedEntry.Id;
                    AddTransferMirror(importedEntry, mirrorAccountByConcept);
                    if (isPaid && !ImportObligationLinks.HasLink(row) && !deductedRowIds.Contains(row.Id) &&
                        row.PasanacoParticipantId is null &&
                        (!importedEntry.IsTransfer || concept.Name == SharedExpenseImport.ConceptName))
                        settlementCandidates.Add(new(importedEntry.Id, row.RawDescription, row.Amount, row.ValueDate));

                    if (row.Fee != 0m && feeConcept is not null)
                    {
                        var feeFingerprint = CreateFeeFingerprint(row.Fingerprint);
                        if (existingFingerprints.Add(feeFingerprint))
                        {
                            _db.LedgerEntries.Add(new LedgerEntry
                            {
                                UserId = userId,
                                PeriodId = period.Id,
                                ConceptId = feeConcept.Id,
                                AccountId = accountId,
                                Direction = EntryDirection.Out,
                                IsTransfer = false,
                                Status = isPaid ? EntryStatus.Paid : row.ClassifiedStatus,
                                DueDate = DueFor(row),
                                ValueDate = isPaid ? SettledOn(row) : null,
                                ForecastAmount = row.Fee,
                                ActualAmount = isPaid ? row.Fee : null,
                                Description = $"Comisión: {row.RawDescription}",
                                ImportRowId = row.Id,
                                Fingerprint = feeFingerprint
                            });
                        }
                    }
                }

                row.Status = ImportRowStatus.Accepted;
                if (ImportObligationLinks.HasLink(row)) bookedObligations.Add(row);
                if (row.PasanacoParticipantId is not null && row.Amount > 0m) pasanacoRows.Add(row);
                applied++;
            }

            await PasanacoImportQuotas.MarkPaidAsync(_db, userId, pasanacoRows, ct);

            // A covered planned entry is skipped (not paid): the rows already carry the real
            // amounts, so the month counts them once and nothing stays pending.
            var today = ReminderRules.LocalToday(DateTime.UtcNow);
            foreach (var deduction in bookedDeductions.GroupBy(item => item.PlannedEntryId))
            {
                var planned = plannedById[deduction.Key];
                var total = deduction.Sum(item => item.Amount);
                var count = deduction.Count();
                if (total < planned.ForecastAmount - ImportPlannedLinks.CoverTolerance)
                {
                    planned.ForecastAmount -= total;
                    planned.Notes = ImportPlannedLinks.AppendNote(
                        planned.Notes,
                        $"Descontados {ImportPlannedLinks.Money(total)} de {ImportPlannedLinks.Movements(count)} " +
                        $"el {today.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture)}.");
                }
                else
                {
                    planned.Status = EntryStatus.Skipped;
                    planned.ActualAmount = null;
                    planned.ValueDate = null;
                    planned.Notes = ImportPlannedLinks.AppendNote(
                        planned.Notes,
                        $"Cubierto por {ImportPlannedLinks.Movements(count)} ({ImportPlannedLinks.Money(total)}).");
                    settledForecasts.Add(planned);
                }

                planned.UpdatedAt = DateTime.UtcNow;
            }

            await CarryTripLinksAsync(deductionEntries, plannedById, ct);

            await PasanacoImportQuotas.MarkQuotasPaidByMeAsync(_db, userId, settledForecasts, ct);

            obligationValidation = await ImportObligationLinks.ValidateAsync(
                _db, userId, bookedObligations, ct, includeBooked: true);
            if (obligationValidation.Error is { } finalObligationError)
                return new(false, 0, batchId, finalObligationError, Conflict: true);
            var settlementPayments = await ImportObligationLinks.ApplyAsync(
                _db, userId, bookedObligations, obligationValidation, DateTime.UtcNow, ct);
            // Transfers to or from a person with open settlements are booked there automatically.
            settlementPayments += await SettlementPaymentLinker.LinkAsync(
                _db, userId, settlementCandidates, DateTime.UtcNow, ct);

            var payrollBoundaryIds = new List<Guid>();
            foreach (var row in payrollRows.Where(row => row.Status == ImportRowStatus.Accepted && row.LedgerEntryId is not null))
            {
                var payrollEntry = _db.LedgerEntries.Local.First(entry => entry.Id == row.LedgerEntryId);
                var payrollPeriod = periods.Values.FirstOrDefault(period => period.Id == payrollEntry.PeriodId)
                    ?? await _db.MonthlyPeriods.FirstAsync(period => period.Id == payrollEntry.PeriodId, ct);
                try
                {
                    payrollBoundaryIds.Add((await _payroll.AddAsync(userId, payrollEntry, payrollPeriod, ct)).Id);
                }
                catch (BusinessRuleException ex)
                {
                    return new(false, 0, batchId, $"Fila {row.RowNumber}: {ex.Message}", Conflict: true);
                }
            }

            batch.AcceptedRows = batch.Rows.Count(row => row.Status == ImportRowStatus.Accepted);
            batch.DuplicateRows = batch.Rows.Count(row => row.Status == ImportRowStatus.Duplicate);
            batch.Status = ImportBatchStatus.Applied;
            batch.AppliedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);

            return new(
                true,
                applied,
                batch.Id,
                MatchedForecasts: matchedForecasts,
                SettlementPayments: settlementPayments,
                PayrollBoundaryIds: payrollBoundaryIds);
        }

        private static string SameDayQuestion(ImportRow row) =>
            $"La fila {row.RowNumber} es del mismo día que una nómina. Indica si fue antes o después de cobrarla.";

        public async Task<IReadOnlyList<ImportForecastPreview>> PreviewForecastMatchesAsync(
            Guid userId, ImportBatch batch, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(batch);
            if (batch.Status is ImportBatchStatus.Applied or ImportBatchStatus.Discarded || batch.AccountId is null)
                return Array.Empty<ImportForecastPreview>();

            // Mismo filtro que ApplyAsync: lo que ya está en el libro no se vuelve a emparejar.
            var fingerprints = batch.Rows.Select(row => row.Fingerprint).ToList();
            var existingFingerprints = (await _db.LedgerEntries
                    .AsNoTracking()
                    .Where(entry =>
                        entry.UserId == userId &&
                        entry.Fingerprint != null &&
                        fingerprints.Contains(entry.Fingerprint))
                    .Select(entry => entry.Fingerprint!)
                    .ToListAsync(ct))
                .ToHashSet(StringComparer.Ordinal);
            var (deductedRowIds, deductedEntryIds) = await FindValidLinksAsync(userId, batch, ct);
            var matches = await FindForecastMatchesAsync(
                userId,
                batch.AccountId.Value,
                batch.Rows.Where(row =>
                    row.Status == ImportRowStatus.Pending &&
                    EntersAsPaid(row) &&
                    row.Allocations.Count == 0 &&
                    !ImportObligationLinks.HasLink(row) &&
                    row.PasanacoParticipantId is null &&
                    !deductedRowIds.Contains(row.Id) &&
                    !existingFingerprints.Contains(row.Fingerprint)),
                deductedEntryIds,
                ct);

            return matches
                .Select(match => new ImportForecastPreview(
                    match.Row.Id,
                    match.DueDate,
                    match.ForecastAmount,
                    match.Entry?.Id,
                    match.Rule?.Id,
                    match.ConceptId))
                .ToList();
        }

        /// <summary>Rows with a still-valid planned link and the planned entries they deduct from.</summary>
        private async Task<(HashSet<Guid> RowIds, HashSet<Guid> EntryIds)> FindValidLinksAsync(
            Guid userId, ImportBatch batch, CancellationToken ct)
        {
            var linkedRows = batch.Rows
                .Concat(ImportSplitLinks.Project(batch.Rows).Select(link => link.Row))
                .Where(ImportPlannedLinks.Deducts)
                .ToList();
            if (linkedRows.Count == 0) return (new HashSet<Guid>(), new HashSet<Guid>());

            var ids = linkedRows.SelectMany(ImportPlannedLinks.Links)
                .Select(link => link.PlannedEntryId).Distinct().ToList();
            var entries = await _db.LedgerEntries
                .AsNoTracking()
                .Include(entry => entry.Concept)
                .Include(entry => entry.Period)
                .Where(entry => entry.UserId == userId && ids.Contains(entry.Id))
                .ToDictionaryAsync(entry => entry.Id, ct);
            var valid = linkedRows
                .Where(row => ImportPlannedLinks.IsValidLinks(row, entries))
                .ToList();
            return (
                valid.Select(row => row.Id).ToHashSet(),
                valid.SelectMany(ImportPlannedLinks.Links).Select(link => link.PlannedEntryId).ToHashSet());
        }

        private static string PlannedName(LedgerEntry planned, IReadOnlyDictionary<Guid, Concept> concepts) =>
            concepts.TryGetValue(planned.ConceptId, out var concept)
                ? concept.Name
                : string.IsNullOrWhiteSpace(planned.Description) ? "previsto" : planned.Description.Trim();

        /// <summary>
        /// Un movimiento descontado de un previsto de un viaje pasa a ese viaje, y el
        /// previsto que queda cubierto del todo sale del viaje.
        /// </summary>
        private async Task CarryTripLinksAsync(
            IReadOnlyCollection<(Guid PlannedEntryId, LedgerEntry Entry)> deductions,
            IReadOnlyDictionary<Guid, LedgerEntry> plannedById,
            CancellationToken ct)
        {
            if (deductions.Count == 0) return;

            var plannedIds = deductions.Select(item => item.PlannedEntryId).Distinct().ToList();
            var tripLinks = await _db.TripEntries
                .Where(link => plannedIds.Contains(link.LedgerEntryId))
                .ToListAsync(ct);
            if (tripLinks.Count == 0) return;

            var tripByPlanned = tripLinks.ToDictionary(link => link.LedgerEntryId, link => link.TripId);
            var linkedEntryIds = new HashSet<Guid>();
            foreach (var (plannedId, entry) in deductions)
            {
                if (!tripByPlanned.TryGetValue(plannedId, out var tripId) || !linkedEntryIds.Add(entry.Id)) continue;
                _db.TripEntries.Add(new TripEntry { LedgerEntryId = entry.Id, TripId = tripId, CreatedAt = DateTime.UtcNow });
            }

            _db.TripEntries.RemoveRange(tripLinks.Where(link =>
                plannedById.TryGetValue(link.LedgerEntryId, out var planned) && planned.Status == EntryStatus.Skipped));
        }

        /// <summary>
        /// Un traspaso hacia una cuenta sin extracto propio (la hucha) también
        /// mueve su saldo: se añade el asiento contrario en esa cuenta.
        /// </summary>
        private void AddTransferMirror(
            LedgerEntry source,
            IReadOnlyDictionary<Guid, Account> mirrorAccountByConcept)
        {
            if (mirrorAccountByConcept.TryGetValue(source.ConceptId, out var target) &&
                TransferMirror.ShouldMirror(source, target))
            {
                _db.LedgerEntries.Add(TransferMirror.Create(source, target.Id));
            }
        }

        private async Task<List<ForecastMatch>> FindForecastMatchesAsync(
            Guid userId,
            Guid accountId,
            IEnumerable<ImportRow> rows,
            IReadOnlySet<Guid> excludedEntryIds,
            CancellationToken ct)
        {
            var candidates = rows
                .Where(row => row.ConfirmedConceptId.HasValue || row.SuggestedConceptId.HasValue)
                .Where(row => ImportPendingRelevance.HasMeaningfulText(row.RawDescription))
                .ToList();
            if (candidates.Count == 0) return new();
            var reminders = await _db.Reminders.AsNoTracking()
                .Where(reminder => reminder.UserId == userId && !reminder.IsDone && reminder.Amount > 0m)
                .Select(reminder => new { reminder.Title, reminder.Amount, reminder.IsIncome }).ToListAsync(ct);
            candidates = candidates.Where(row => !reminders.Any(reminder =>
                reminder.IsIncome == (row.Amount > 0m) && reminder.Amount == Math.Abs(row.Amount) &&
                ImportPendingRelevance.HasIdentifier(row.RawDescription, reminder.Title))).ToList();
            if (candidates.Count == 0) return new();
            var settlementRowIds = await SettlementPaymentLinker.FindCandidateIdsAsync(
                _db,
                userId,
                candidates.Select(row => new SettlementPaymentCandidate(
                    row.Id, row.RawDescription, row.Amount, row.ValueDate)).ToList(),
                ct);
            candidates = candidates.Where(row => !settlementRowIds.Contains(row.Id)).ToList();
            if (candidates.Count == 0) return new();

            var firstDate = candidates.Min(row => row.ValueDate).AddDays(-ForecastMatchWindowDays);
            var lastDate = candidates.Max(row => row.ValueDate).AddDays(ForecastMatchWindowDays);
            var conceptIds = candidates
                .Select(row => row.ConfirmedConceptId ?? row.SuggestedConceptId!.Value)
                .ToHashSet();
            var directionByRow = candidates.ToDictionary(
                row => row.Id,
                row => row.Amount >= 0 ? EntryDirection.In : EntryDirection.Out);

            var existingEntries = await _db.LedgerEntries
                .Include(entry => entry.Concept)
                .Include(entry => entry.Period)
                .Where(entry =>
                    entry.UserId == userId &&
                    conceptIds.Contains(entry.ConceptId) &&
                    entry.Status != EntryStatus.Paid &&
                    entry.Status != EntryStatus.Skipped)
                .ToListAsync(ct);
            var availableEntries = existingEntries
                .Where(entry =>
                    entry.Status is not (EntryStatus.Paid or EntryStatus.Skipped) &&
                    entry.CashForecastAmount > 0m &&
                    !excludedEntryIds.Contains(entry.Id))
                .ToList();
            var rules = await _db.RecurringRules
                .Where(rule =>
                    rule.UserId == userId &&
                    rule.IsActive &&
                    rule.AccountId == accountId &&
                    conceptIds.Contains(rule.ConceptId))
                .ToListAsync(ct);
            // Lo que ya generó cada regla en esos meses, en la cuenta que sea: si la regla cambió
            // de cuenta o de día, la previsión de ese mes sigue siendo la que se generó entonces.
            var ruleIds = rules.Select(rule => (Guid?)rule.Id).ToList();
            var firstMonth = new DateOnly(firstDate.Year, firstDate.Month, 1);
            var afterLastMonth = new DateOnly(lastDate.Year, lastDate.Month, 1).AddMonths(1);
            var ruleOccurrences = ruleIds.Count == 0
                ? new List<LedgerEntry>()
                : await _db.LedgerEntries
                    .Where(entry =>
                        entry.UserId == userId &&
                        ruleIds.Contains(entry.RecurringRuleId) &&
                        entry.DueDate >= firstMonth &&
                        entry.DueDate < afterLastMonth)
                    .ToListAsync(ct);
            var otherConceptEntries = await _db.LedgerEntries
                .Include(entry => entry.Concept)
                .Include(entry => entry.Period)
                .Where(entry =>
                    entry.UserId == userId &&
                    entry.AccountId == accountId &&
                    entry.DueDate >= firstDate &&
                    entry.DueDate <= lastDate)
                .Where(ImportPlannedLinks.IsOpenExpression)
                .ToListAsync(ct);
            otherConceptEntries = otherConceptEntries
                .Where(entry =>
                    entry.CashForecastAmount > 0m &&
                    entry.Period?.Status != PeriodStatus.Closed &&
                    entry.Concept?.IsActive == true &&
                    entry.Concept.Kind != ConceptKind.Transfer &&
                    !excludedEntryIds.Contains(entry.Id))
                .ToList();
            var transferConceptIds = (await _db.Concepts
                    .Where(concept => conceptIds.Contains(concept.Id) && concept.Kind == ConceptKind.Transfer)
                    .Select(concept => concept.Id)
                    .ToListAsync(ct))
                .ToHashSet();
            var options = new List<ForecastMatch>();

            foreach (var row in candidates)
            {
                var conceptId = row.ConfirmedConceptId ?? row.SuggestedConceptId!.Value;
                var direction = directionByRow[row.Id];
                var earliest = row.ValueDate.AddDays(-ForecastMatchWindowDays);
                var latest = row.ValueDate.AddDays(ForecastMatchWindowDays);
                var amount = Math.Abs(row.Amount);
                // Un gasto de fin de mes es de ese mes: no se adelanta a la previsión del mes
                // siguiente. Un ingreso sí puede (la nómina del día 28 es la del mes que viene).
                var nextMonth = new DateOnly(row.ValueDate.Year, row.ValueDate.Month, 1).AddMonths(1);
                bool InAllowedMonth(DateOnly dueDate) => direction == EntryDirection.In || dueDate < nextMonth;

                options.AddRange(availableEntries
                    .Where(entry =>
                        entry.ConceptId == conceptId &&
                        entry.Direction == direction &&
                        ((entry.AccountId == accountId &&
                          Math.Abs(entry.DueDate.DayNumber - row.ValueDate.DayNumber) <= ForecastMatchWindowDays &&
                          InAllowedMonth(entry.DueDate) &&
                          amount == entry.CashForecastAmount) ||
                         (ImportPlannedLinks.IsOpen(entry) &&
                          entry.Period?.Status != PeriodStatus.Closed &&
                          entry.Concept?.IsActive == true &&
                          entry.DueDate <= row.ValueDate.AddDays(ImportPlannedLinks.CandidateWindowDays) &&
                          amount == entry.CashForecastAmount &&
                          ImportPendingRelevance.HasIdentifier(row.RawDescription,
                              $"{entry.Description} {entry.Concept?.Name}"))) &&
                        (entry.SettlementAllocatedAmount == 0m || amount <= entry.CashForecastAmount))
                    .Select(entry => new ForecastMatch(
                        row, conceptId, direction, entry.DueDate, entry.CashForecastAmount, entry, null)));

                foreach (var rule in rules.Where(rule =>
                             rule.ConceptId == conceptId &&
                             rule.Direction == direction &&
                             rule.StartDate <= latest &&
                             (rule.EndDate is null || rule.EndDate >= earliest) &&
                             amount == rule.ForecastAmount))
                {
                    for (var cursor = new DateOnly(earliest.Year, earliest.Month, 1);
                         cursor <= latest;
                         cursor = cursor.AddMonths(1))
                    {
                        if (!RecurrenceCalculator.OccursIn(rule, cursor.Year, cursor.Month)) continue;
                        var dueDate = RecurrenceCalculator.ResolveDueDate(rule.DayOfMonth, cursor.Year, cursor.Month);
                        if (Math.Abs(dueDate.DayNumber - row.ValueDate.DayNumber) > ForecastMatchWindowDays ||
                            !InAllowedMonth(dueDate))
                            continue;

                        var occurrence = ruleOccurrences.FirstOrDefault(entry =>
                            entry.RecurringRuleId == rule.Id &&
                            entry.DueDate.Year == dueDate.Year &&
                            entry.DueDate.Month == dueDate.Month);
                        if (occurrence is null)
                        {
                            options.Add(new ForecastMatch(
                                row, conceptId, direction, dueDate, rule.ForecastAmount, null, rule));
                        }
                        else if (occurrence.Status is not (EntryStatus.Paid or EntryStatus.Skipped) &&
                                 !excludedEntryIds.Contains(occurrence.Id) &&
                                 occurrence.ConceptId == conceptId &&
                                 occurrence.Direction == direction &&
                                 occurrence.CashForecastAmount > 0m &&
                                 amount == occurrence.CashForecastAmount &&
                                 (occurrence.SettlementAllocatedAmount == 0m || amount <= occurrence.CashForecastAmount) &&
                                 !options.Any(option => option.Row.Id == row.Id && option.Entry?.Id == occurrence.Id))
                        {
                            options.Add(new ForecastMatch(
                                row, conceptId, direction, occurrence.DueDate, occurrence.CashForecastAmount, occurrence, null));
                        }
                    }
                }

                if (transferConceptIds.Contains(conceptId) || options.Any(option => option.Row.Id == row.Id)) continue;
                var hasCents = amount != decimal.Truncate(amount);
                options.AddRange(otherConceptEntries
                    .Where(entry =>
                        entry.ConceptId != conceptId &&
                        entry.Direction == direction &&
                        amount == entry.CashForecastAmount &&
                        Math.Abs(entry.DueDate.DayNumber - row.ValueDate.DayNumber) <= ForecastMatchWindowDays &&
                        InAllowedMonth(entry.DueDate) &&
                        (hasCents || ImportPendingRelevance.HasIdentifier(row.RawDescription,
                            $"{entry.Description} {entry.Concept?.Name}")))
                    .Select(entry => new ForecastMatch(
                        row, entry.ConceptId, direction, entry.DueDate, entry.CashForecastAmount, entry, null, OtherConcept: true)));
            }

            // Reparto uno a uno: gana la pareja con el importe más parecido y, si empatan,
            // la de fecha más cercana. Lo que no encaje se importa como movimiento nuevo.
            var matches = new List<ForecastMatch>();
            var matchedRows = new HashSet<Guid>();
            var usedForecasts = new HashSet<string>(StringComparer.Ordinal);
            var ambiguousRows = options.GroupBy(option => option.Row.Id)
                .Where(group =>
                {
                    var best = group.OrderBy(option => option.Rank).ThenBy(option => option.AmountGap).ThenBy(option => option.DayGap).First();
                    return group.Count(option => option.Rank == best.Rank && option.AmountGap == best.AmountGap && option.DayGap == best.DayGap) > 1;
                })
                .Select(group => group.Key).ToHashSet();
            var ambiguousForecasts = options.GroupBy(option => option.Key)
                .Where(group =>
                {
                    var best = group.OrderBy(option => option.Rank).ThenBy(option => option.AmountGap).ThenBy(option => option.DayGap).First();
                    return group.Count(option => option.Rank == best.Rank && option.AmountGap == best.AmountGap && option.DayGap == best.DayGap) > 1;
                })
                .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var option in options
                         .OrderBy(option => option.Rank)
                         .ThenBy(option => option.AmountGap)
                         .ThenBy(option => option.DayGap)
                         .ThenBy(option => option.DueDate)
                         .ThenBy(option => option.Row.RowNumber)
                         .ThenBy(option => option.Key, StringComparer.Ordinal))
            {
                if (ambiguousRows.Contains(option.Row.Id) || ambiguousForecasts.Contains(option.Key) ||
                    matchedRows.Contains(option.Row.Id) ||
                    !usedForecasts.Add(option.Key)) continue;
                matchedRows.Add(option.Row.Id);
                matches.Add(option);
            }

            return matches;
        }

        /// <summary>El saldo se mueve el día que el banco liquida, no el de la compra.</summary>
        private static DateOnly SettledOn(ImportRow row) => row.SettledDate ?? row.ValueDate;

        /// <summary>
        /// Un pago que el banco aún tiene «pendiente» ya tiene el dinero apartado: entra como pagado,
        /// aunque la fila siga guardando que el banco no lo ha completado.
        /// </summary>
        internal static bool EntersAsPaid(ImportRow row) =>
            row.ClassifiedStatus is EntryStatus.Paid or EntryStatus.Pending;

        private static string CreateFeeFingerprint(string rowFingerprint)
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{rowFingerprint}|fee"));
            return Convert.ToHexString(bytes);
        }
    }
}
