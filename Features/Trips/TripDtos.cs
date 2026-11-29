using System.ComponentModel.DataAnnotations;
using PersonalFinance.Domain.Ledger.Enums;

namespace PersonalFinance.Api.Features.Trips
{
    public class SaveTripDto
    {
        [Required]
        [MaxLength(150)]
        public string Name { get; set; } = "";

        [MaxLength(150)]
        public string? Destination { get; set; }

        public DateOnly StartDate { get; set; }
        public DateOnly EndDate { get; set; }

        [MaxLength(500)]
        public string? Notes { get; set; }
    }

    public sealed class CreateTripDto : SaveTripDto
    {
        public List<Guid>? EntryIds { get; set; }
    }

    public sealed class LinkTripEntriesDto
    {
        public List<Guid> EntryIds { get; set; } = [];
    }

    public sealed record TripEntryDto(
        Guid Id, DateOnly DueDate, string Description, string ConceptName, decimal Amount, EntryStatus Status);

    public sealed record TripDto(
        Guid Id, string Name, string? Destination, DateOnly StartDate, DateOnly EndDate, string? Notes,
        decimal TotalAmount, decimal PaidAmount, decimal PendingAmount, int EntryCount,
        IReadOnlyList<TripEntryDto> Entries);

    public sealed record TripCandidateEntryDto(
        Guid Id, DateOnly DueDate, string Description, string ConceptName, decimal Amount, EntryStatus Status,
        Guid? TripId, string? TripName);
}
