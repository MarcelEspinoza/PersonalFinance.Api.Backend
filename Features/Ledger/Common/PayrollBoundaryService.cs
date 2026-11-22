using Microsoft.EntityFrameworkCore;
using PersonalFinance.Api.Common.Exceptions;
using PersonalFinance.Api.Common.Interfaces;
using PersonalFinance.Domain.Ledger.Entities;
using PersonalFinance.Domain.Ledger.Enums;

namespace PersonalFinance.Api.Features.Ledger.Common
{
    public sealed class PayrollBoundaryService
    {
        private readonly IAppDbContext _db;
        private readonly IClock _clock;

        public PayrollBoundaryService(IAppDbContext db, IClock clock)
        {
            _db = db;
            _clock = clock;
        }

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
            var boundaries = await _db.PayrollBoundaries
                .Include(boundary => boundary.Period)
                .Where(boundary => boundary.UserId == userId)
                .ToListAsync(ct);

            var existing = boundaries.SingleOrDefault(boundary => boundary.PeriodId == period.Id);
            if (existing is not null)
            {
                if (existing.PayrollEntryId == payroll.Id && existing.ReceivedOn == receivedOn)
                    return existing;

                throw new BusinessRuleException(
                    "Este mes financiero ya tiene una nómina confirmada. Revisa el inicio antes de cambiarlo.");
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
                PayrollEntryId = payroll.Id,
                ReceivedOn = receivedOn
            };
            _db.PayrollBoundaries.Add(result);
            return result;
        }

        public async Task<(int Year, int Month)> ResolveExpenseMonthAsync(
            Guid userId, DateOnly date, bool? afterPayrollOnSameDay, CancellationToken ct)
        {
            var boundaries = (await _db.PayrollBoundaries
                .AsNoTracking()
                .Include(boundary => boundary.Period)
                .Where(boundary => boundary.UserId == userId && boundary.ReceivedOn <= date)
                .OrderByDescending(boundary => boundary.ReceivedOn)
                .ToListAsync(ct))
                .Where(boundary => boundary.Period is null || date <= LastDayOf(boundary.Period))
                .ToList();

            var sameDay = boundaries.FirstOrDefault(boundary => boundary.ReceivedOn == date);
            if (sameDay is not null && afterPayrollOnSameDay is null)
                throw new BusinessRuleException(
                    "Indica si el gasto fue antes o después de cobrar la nómina de ese día.");

            var selected = sameDay is not null && afterPayrollOnSameDay == false
                ? boundaries.FirstOrDefault(boundary => boundary.ReceivedOn < date)
                : boundaries.FirstOrDefault();

            if (selected is null)
            {
                if (sameDay?.Period is { } period && afterPayrollOnSameDay == false)
                    return PeriodProvisioner.PreviousMonth(period.Year, period.Month);

                return (date.Year, date.Month);
            }

            if (selected.Period is null || selected.Period.UserId != userId)
                throw new BusinessRuleException("No se puede determinar el mes de la nómina. Revisa el inicio del mes financiero.");

            return (selected.Period.Year, selected.Period.Month);
        }

        private static DateOnly LastDayOf(MonthlyPeriod period) =>
            new DateOnly(period.Year, period.Month, DateTime.DaysInMonth(period.Year, period.Month));
    }
}
