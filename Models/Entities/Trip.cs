using PersonalFinance.Domain.Ledger.Entities;

namespace PersonalFinance.Api.Models.Entities
{
    public sealed class Trip
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid UserId { get; set; }
        public string Name { get; set; } = "";
        public string? Destination { get; set; }
        public DateOnly StartDate { get; set; }
        public DateOnly EndDate { get; set; }
        public string? Notes { get; set; }
        public DateTime CreatedAt { get; set; }
        public List<TripEntry> Entries { get; set; } = [];
    }

    public sealed class TripEntry
    {
        public Guid LedgerEntryId { get; set; }
        public LedgerEntry? LedgerEntry { get; set; }
        public Guid TripId { get; set; }
        public Trip? Trip { get; set; }
        public DateTime CreatedAt { get; set; }
    }
}
