using PersonalFinance.Domain.Ledger.Enums;

namespace PersonalFinance.Domain.Ledger.Entities
{
    /// <summary>
    /// Movimiento leído del fichero, en cuarentena hasta que el usuario lo acepta.
    /// El texto del extracto es dato no confiable: nunca se ejecuta ni se
    /// interpreta como instrucción al llamar al modelo.
    /// </summary>
    public class ImportRow
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid UserId { get; set; }

        public Guid BatchId { get; set; }
        public ImportBatch? Batch { get; set; }

        public int RowNumber { get; set; }

        public DateOnly ValueDate { get; set; }

        /// <summary>
        /// Día en que el banco liquidó el movimiento («Fecha de finalización»). Es el que
        /// mueve el saldo; <see cref="ValueDate"/> es el de la operación y decide el mes.
        /// Vacío si sigue pendiente o el extracto no lo trae.
        /// </summary>
        public DateOnly? SettledDate { get; set; }

        /// <summary>Importe con signo tal y como viene del extracto.</summary>
        public decimal Amount { get; set; }

        /// <summary>Comisión bancaria de la línea, si la hubo (siempre en positivo).</summary>
        public decimal Fee { get; set; }

        /// <summary>Estado que determinó el clasificador (Paid/Pending) al importar la fila.</summary>
        public EntryStatus ClassifiedStatus { get; set; } = EntryStatus.Paid;

        public string? Currency { get; set; }

        public string RawDescription { get; set; } = string.Empty;

        /// <summary>Descripción en mayúsculas y sin ruido, usada para casar con ConceptMapping.</summary>
        public string? NormalizedDescription { get; set; }

        public string Fingerprint { get; set; } = string.Empty;

        public ImportRowStatus Status { get; set; } = ImportRowStatus.Pending;

        /// <summary>Concepto propuesto por la cascada de categorización.</summary>
        public Guid? SuggestedConceptId { get; set; }
        public Concept? SuggestedConcept { get; set; }

        /// <summary>Concepto elegido por el usuario. Manda sobre la sugerencia.</summary>
        public Guid? ConfirmedConceptId { get; set; }

        /// <summary>Quién propuso el concepto: mapping, ai o user.</summary>
        public string? SuggestionSource { get; set; }

        /// <summary>Confianza de la sugerencia entre 0 y 1.</summary>
        public decimal? SuggestionConfidence { get; set; }

        /// <summary>Asiento creado al aplicar el lote.</summary>
        public Guid? LedgerEntryId { get; set; }

        /// <summary>
        /// Planned ledger entry this row is deducted from when the batch is applied
        /// (e.g. several travel payments against one travel budget). The row still books
        /// its own paid entry; the planned entry is reduced, or closed when covered.
        /// </summary>
        public Guid? PlannedEntryId { get; set; }
        public Guid? ReminderId { get; set; }
        public DateOnly? ReminderDueDate { get; set; }
        public Guid? SettlementId { get; set; }
        /// <summary>
        /// Pasanaco participant whose monthly quota this income row collects. The quota is
        /// marked as paid when the batch is applied.
        /// </summary>
        public string? PasanacoParticipantId { get; set; }
        /// <summary>First day of the month of the pasanaco quota collected by this row.</summary>
        public DateOnly? PasanacoQuotaMonth { get; set; }
        public DateOnly? PayrollPeriodMonth { get; set; }
        public bool? AfterPayrollOnSameDay { get; set; }
        /// <summary>
        /// The user answered that this payroll-concept income does not open a month
        /// (for example, an extra payment that belongs to the month it is received in).
        /// </summary>
        public bool PayrollDeclined { get; set; }
        public ICollection<ImportRowAllocation> Allocations { get; set; } = new List<ImportRowAllocation>();
        public ICollection<ImportRowPlannedAllocation> PlannedAllocations { get; set; } = new List<ImportRowPlannedAllocation>();
    }
}
