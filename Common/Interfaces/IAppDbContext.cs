using Microsoft.EntityFrameworkCore;
using PersonalFinance.Domain.Ledger.Entities;

namespace PersonalFinance.Api.Common.Interfaces
{
    /// <summary>
    /// Puerto de persistencia. La capa de aplicación depende de esta interfaz,
    /// no del DbContext concreto, así que los casos de uso se pueden probar
    /// contra cualquier proveedor.
    /// </summary>
    public interface IAppDbContext
    {
        DbSet<Account> Accounts { get; }
        /// <summary>Tabla legada "Banco", mantenida en sincronía con Accounts para no romper Gastos/Ingresos/Compromisos/Conciliación.</summary>
        DbSet<PersonalFinance.Api.Models.Entities.Bank> Banks { get; }
        DbSet<ConceptGroup> ConceptGroups { get; }
        DbSet<Concept> Concepts { get; }
        DbSet<MonthlyPeriod> MonthlyPeriods { get; }
        DbSet<PayrollBoundary> PayrollBoundaries { get; }
        DbSet<LedgerEntry> LedgerEntries { get; }
        DbSet<RecurringRule> RecurringRules { get; }
        DbSet<MonthlyBudget> MonthlyBudgets { get; }
        DbSet<Debt> Debts { get; }
        DbSet<DebtScheduleItem> DebtScheduleItems { get; }
        DbSet<Counterparty> Counterparties { get; }
        DbSet<PersonalLoan> PersonalLoans { get; }
        DbSet<PersonalFinance.Api.Models.Entities.Loan> Loans { get; }
        DbSet<PersonalFinance.Api.Models.Entities.Pasanaco> Pasanacos { get; }
        DbSet<PersonalFinance.Api.Models.Entities.Participant> Participants { get; }
        DbSet<PersonalFinance.Api.Models.Entities.PasanacoPayment> PasanacoPayments { get; }
        DbSet<SavingsGoal> SavingsGoals { get; }
        DbSet<ImportBatch> ImportBatches { get; }
        DbSet<ImportRow> ImportRows { get; }
        DbSet<ImportRowAllocation> ImportRowAllocations { get; }
        DbSet<ImportRowPlannedAllocation> ImportRowPlannedAllocations { get; }
        DbSet<ConceptMapping> ConceptMappings { get; }
        DbSet<PersonalFinance.Domain.Advice.Entities.AdviceNote> AdviceNotes { get; }
        DbSet<PersonalFinance.Domain.Advice.Entities.ServiceReview> ServiceReviews { get; }
        DbSet<PersonalFinance.Domain.Advice.Entities.ServiceNote> ServiceNotes { get; }
        DbSet<PersonalFinance.Domain.Settlements.Entities.Settlement> Settlements { get; }
        DbSet<PersonalFinance.Domain.Settlements.Entities.SettlementLine> SettlementLines { get; }
        DbSet<PersonalFinance.Domain.Settlements.Entities.CounterpartyRecurringLine> CounterpartyRecurringLines { get; }
        DbSet<PersonalFinance.Api.Models.Entities.Reminder> Reminders { get; }
        DbSet<PersonalFinance.Api.Models.Entities.ZeusHourPass> ZeusHourPasses { get; }
        DbSet<PersonalFinance.Api.Models.Entities.ZeusHourUsage> ZeusHourUsages { get; }
        DbSet<PersonalFinance.Api.Models.Entities.ZeusCareStay> ZeusCareStays { get; }
        DbSet<PersonalFinance.Api.Models.Entities.Trip> Trips { get; }
        DbSet<PersonalFinance.Api.Models.Entities.TripEntry> TripEntries { get; }

        Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
    }
}
