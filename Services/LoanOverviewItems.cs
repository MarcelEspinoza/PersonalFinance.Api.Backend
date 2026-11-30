using Microsoft.EntityFrameworkCore;
using PersonalFinance.Api.Data;
using PersonalFinance.Api.Features.Settlements;
using PersonalFinance.Api.Models.Dtos;
using PersonalFinance.Api.Models.Entities;
using PersonalFinance.Api.Models.Enums;
using PersonalFinance.Domain.Settlements;

namespace PersonalFinance.Api.Services
{
    public static class LoanOverviewItems
    {
        public static bool IsActive(Loan loan) =>
            loan.ArchivedAt is null &&
            !loan.Status.Equals("paid", StringComparison.OrdinalIgnoreCase) &&
            !loan.Status.Equals("cancelled", StringComparison.OrdinalIgnoreCase) &&
            loan.OutstandingAmount > 0m;

        public static async Task<List<LoanOverviewItemDto>> LoadAsync(
            AppDbContext db, Guid userId, IReadOnlyCollection<Loan> loans, DateOnly today, CancellationToken ct)
        {
            var items = new List<LoanOverviewItemDto>();
            foreach (var loan in loans.Where(IsActive))
            {
                var bank = loan.Type == LoanType.Bank;
                var next = bank ? loan.NextPaymentDate : loan.DueDate;
                var nextDate = next.HasValue ? DateOnly.FromDateTime(next.Value.DateTime) : (DateOnly?)null;
                var completion = loan.DueDate.HasValue
                    ? DateOnly.FromDateTime(loan.DueDate.Value.DateTime) : (DateOnly?)null;
                if (completion < today) completion = null;
                var total = Math.Max(loan.PrincipalAmount, loan.OutstandingAmount);
                items.Add(new(
                    loan.Id, "loan", loan.Name, loan.Type == LoanType.Given ? "in" : "out",
                    loan.OutstandingAmount, nextDate,
                    bank ? loan.NextPaymentAmount : loan.OutstandingAmount,
                    completion, null, null, total, total - loan.OutstandingAmount));
            }

            var settlements = await db.Settlements.AsNoTracking()
                .Include(settlement => settlement.Lines)
                .Where(settlement => settlement.UserId == userId).ToListAsync(ct);
            var names = await db.Counterparties.AsNoTracking()
                .Where(person => person.UserId == userId && person.IsActive)
                .ToDictionaryAsync(person => person.Id, person => person.Name, ct);
            var forecast = SettlementForecast.Evaluate(settlements, names)
                .ToDictionary(state => state.SettlementId);
            foreach (var group in settlements.GroupBy(settlement => settlement.CounterpartyId))
            {
                if (!names.TryGetValue(group.Key, out var name)) continue;
                foreach (var settlement in SettlementForecast.Open(group))
                {
                    var remaining = SettlementForecast.Remaining(settlement);
                    var expected = forecast[settlement.Id].Expectation;
                    var completion = settlement.ExpectedDate >= today ? settlement.ExpectedDate : null;
                    var totals = SettlementMessageBuilder.Totals(settlement);
                    var paid = remaining > 0m ? totals.Payments : totals.PaymentsSent;
                    items.Add(new(
                        settlement.Id, "settlement", settlement.Title, remaining > 0m ? "in" : "out",
                        Math.Abs(remaining), expected?.Date, expected?.Amount,
                        completion, name, null, Math.Abs(remaining) + paid, paid));
                }
            }

            return items;
        }
    }
}
