namespace PersonalFinance.Domain.Ledger.Entities
{
    public class PayrollBoundary
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid UserId { get; set; }
        public Guid PeriodId { get; set; }
        public MonthlyPeriod? Period { get; set; }
        public Guid PayrollEntryId { get; set; }
        public LedgerEntry? PayrollEntry { get; set; }
        public DateOnly ReceivedOn { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}
