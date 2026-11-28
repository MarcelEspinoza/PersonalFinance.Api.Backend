namespace PersonalFinance.Domain.Settlements.Entities
{
    /// <summary>
    /// Cargo fijo de una persona que se repite cada mes ("Seguro médico" 61 €).
    /// Se añade solo a cada liquidación nueva y, si tiene concepto, se une con el
    /// recibo pagado de ese concepto en el mes de la liquidación.
    /// </summary>
    public class CounterpartyRecurringLine
    {
        public Guid Id { get; set; } = Guid.NewGuid();

        public Guid UserId { get; set; }

        public Guid CounterpartyId { get; set; }

        public SettlementLineKind Kind { get; set; } = SettlementLineKind.Charge;

        public string Description { get; set; } = string.Empty;

        public decimal Amount { get; set; }

        /// <summary>Concepto del recibo con el que se une la línea cuando se paga.</summary>
        public Guid? ConceptId { get; set; }

        public bool IsActive { get; set; } = true;

        public int SortOrder { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? UpdatedAt { get; set; }
    }
}
