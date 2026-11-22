using System.ComponentModel.DataAnnotations;
using PersonalFinance.Domain.Ledger.Enums;

namespace PersonalFinance.Api.Features.Ledger.Dtos
{
    public sealed class MarkPayrollDto
    {
        [Range(2000, 2100)]
        public int Year { get; set; }

        [Range(1, 12)]
        public int Month { get; set; }
    }

    public sealed class MoveEntriesDto
    {
        [Required]
        public List<Guid> EntryIds { get; set; } = new();
    }

    public sealed class SetPayrollOrderDto
    {
        public bool? After { get; set; }
    }

    public sealed record PayrollBoundaryDto(
        Guid Id,
        int Year,
        int Month,
        DateOnly ReceivedOn,
        Guid PayrollEntryId,
        string? PayrollDescription,
        decimal PayrollAmount);

    public sealed record PayrollReviewItemDto(
        Guid Id,
        string? Description,
        string? ConceptName,
        EntryDirection Direction,
        decimal Amount,
        DateOnly DueDate,
        DateOnly? ValueDate,
        bool SameDayAsPayroll,
        bool CanMove,
        string? Reason,
        int LinkedEntries);

    public sealed record PayrollReviewDto(
        PayrollBoundaryDto Boundary,
        int PreviousYear,
        int PreviousMonth,
        bool PreviousClosed,
        bool CurrentClosed,
        IReadOnlyList<PayrollReviewItemDto> ExpensesToMove,
        IReadOnlyList<PayrollReviewItemDto> PendingForecasts);
}
