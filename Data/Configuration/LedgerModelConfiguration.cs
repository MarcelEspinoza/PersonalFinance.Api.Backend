using Microsoft.EntityFrameworkCore;
using PersonalFinance.Domain.Ledger.Entities;

namespace PersonalFinance.Api.Data.Configuration
{
    /// <summary>
    /// Mapeo del dominio contable. Vive aquí, y no en las entidades, para que
    /// el dominio no sepa nada de bases de datos.
    /// </summary>
    public static class LedgerModelConfiguration
    {
        private const string Money = "decimal(18,2)";
        private const string Rate = "decimal(9,6)";

        public static ModelBuilder ApplyLedgerModel(this ModelBuilder b)
        {
            ConfigureAccounts(b);
            ConfigureConcepts(b);
            ConfigurePeriods(b);
            ConfigureLedgerEntries(b);
            ConfigurePayrollBoundaries(b);
            ConfigureRecurringRules(b);
            ConfigureBudgets(b);
            ConfigureDebts(b);
            ConfigureCounterparties(b);
            ConfigureSavings(b);
            ConfigureImports(b);

            return b;
        }

        private static void ConfigureAccounts(ModelBuilder b) => b.Entity<Account>(e =>
        {
            e.ToTable("LedgerAccounts");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).IsRequired().HasMaxLength(120);
            e.Property(x => x.Currency).IsRequired().HasMaxLength(3);
            e.Property(x => x.OpeningBalance).HasColumnType(Money);

            e.HasOne<Concept>()
                .WithMany()
                .HasForeignKey(x => x.TransferConceptId)
                .OnDelete(DeleteBehavior.SetNull);

            e.HasIndex(x => new { x.UserId, x.Name }).IsUnique();
            e.HasIndex(x => x.UserId);
            e.HasIndex(x => x.TransferConceptId);
        });

        private static void ConfigureConcepts(ModelBuilder b)
        {
            b.Entity<ConceptGroup>(e =>
            {
                e.ToTable("ConceptGroups");
                e.HasKey(x => x.Id);
                e.Property(x => x.Name).IsRequired().HasMaxLength(120);

                e.HasIndex(x => new { x.UserId, x.Name }).IsUnique();
            });

            b.Entity<Concept>(e =>
            {
                e.ToTable("Concepts");
                e.HasKey(x => x.Id);
                e.Property(x => x.Name).IsRequired().HasMaxLength(120);
                e.Property(x => x.DefaultMonthlyBudget).HasColumnType(Money);

                e.HasOne(x => x.Group)
                    .WithMany(g => g.Concepts)
                    .HasForeignKey(x => x.GroupId)
                    .OnDelete(DeleteBehavior.Restrict);

                e.HasOne<Account>()
                    .WithMany()
                    .HasForeignKey(x => x.AccountId)
                    .OnDelete(DeleteBehavior.SetNull);

                e.HasIndex(x => new { x.UserId, x.GroupId, x.Name }).IsUnique();
                e.HasIndex(x => x.UserId);
            });
        }

        private static void ConfigurePeriods(ModelBuilder b) => b.Entity<MonthlyPeriod>(e =>
        {
            e.ToTable("MonthlyPeriods");
            e.HasKey(x => x.Id);
            e.Property(x => x.CarryOverAmount).HasColumnType(Money);
            e.Property(x => x.ClosingBalance).HasColumnType(Money);
            e.Ignore(x => x.FirstDay);

            // Un usuario sólo puede tener un periodo por mes: es la garantía de
            // que no se dupliquen cuadros mensuales por una llamada simultánea.
            e.HasIndex(x => new { x.UserId, x.Year, x.Month }).IsUnique();
        });

        private static void ConfigurePayrollBoundaries(ModelBuilder b) => b.Entity<PayrollBoundary>(e =>
        {
            e.ToTable("PayrollBoundaries");
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Period)
                .WithMany()
                .HasForeignKey(x => x.PeriodId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.PayrollEntry)
                .WithMany()
                .HasForeignKey(x => x.PayrollEntryId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.PeriodId).IsUnique();
            e.HasIndex(x => x.PayrollEntryId).IsUnique();
            e.HasIndex(x => new { x.UserId, x.ReceivedOn }).IsUnique();
        });

        private static void ConfigureLedgerEntries(ModelBuilder b) => b.Entity<LedgerEntry>(e =>
        {
            e.ToTable("LedgerEntries");
            e.HasKey(x => x.Id);
            e.Property(x => x.ForecastAmount).HasColumnType(Money);
            e.Property(x => x.SettlementAllocatedAmount).HasColumnType(Money).HasDefaultValue(0m);
            e.Property(x => x.SettlementSettledAmount).HasColumnType(Money).HasDefaultValue(0m);
            e.Property(x => x.ActualAmount).HasColumnType(Money);
            e.Property(x => x.Description).HasMaxLength(300);
            e.Property(x => x.Notes).HasMaxLength(500);
            e.Property(x => x.Fingerprint).HasMaxLength(64);

            e.Ignore(x => x.Remaining);
            e.Ignore(x => x.EffectiveAmount);
            e.Ignore(x => x.SignedEffectiveAmount);
            e.Ignore(x => x.CashForecastAmount);
            e.Ignore(x => x.IsSettled);

            e.HasOne(x => x.Period)
                .WithMany(p => p.Entries)
                .HasForeignKey(x => x.PeriodId)
                .OnDelete(DeleteBehavior.Cascade);

            e.HasOne(x => x.Concept)
                .WithMany(c => c.Entries)
                .HasForeignKey(x => x.ConceptId)
                .OnDelete(DeleteBehavior.Restrict);

            e.HasOne(x => x.Account)
                .WithMany(a => a.Entries)
                .HasForeignKey(x => x.AccountId)
                .OnDelete(DeleteBehavior.SetNull);

            e.HasOne(x => x.RecurringRule)
                .WithMany(r => r.Entries)
                .HasForeignKey(x => x.RecurringRuleId)
                .OnDelete(DeleteBehavior.SetNull);

            e.HasOne(x => x.DebtScheduleItem)
                .WithMany()
                .HasForeignKey(x => x.DebtScheduleItemId)
                .OnDelete(DeleteBehavior.SetNull);

            e.HasOne(x => x.PersonalLoan)
                .WithMany(l => l.Entries)
                .HasForeignKey(x => x.PersonalLoanId)
                .OnDelete(DeleteBehavior.SetNull);

            e.HasOne(x => x.SavingsGoal)
                .WithMany(s => s.Entries)
                .HasForeignKey(x => x.SavingsGoalId)
                .OnDelete(DeleteBehavior.SetNull);

            // Huella antiduplicados de la importación bancaria. MySQL admite
            // varios NULL en un índice único, que es justo lo que hace falta:
            // los asientos creados a mano no tienen huella y no deben chocar.
            e.HasIndex(x => new { x.UserId, x.Fingerprint }).IsUnique();

            e.HasIndex(x => new { x.UserId, x.PeriodId });
            e.HasIndex(x => new { x.UserId, x.DueDate });
            e.HasIndex(x => new { x.UserId, x.Status });
        });

        private static void ConfigureRecurringRules(ModelBuilder b) => b.Entity<RecurringRule>(e =>
        {
            e.ToTable("RecurringRules");
            e.HasKey(x => x.Id);
            e.Property(x => x.ForecastAmount).HasColumnType(Money);
            e.Property(x => x.Description).HasMaxLength(300);

            e.HasOne(x => x.Concept)
                .WithMany(c => c.Rules)
                .HasForeignKey(x => x.ConceptId)
                .OnDelete(DeleteBehavior.Restrict);

            e.HasOne(x => x.Account)
                .WithMany()
                .HasForeignKey(x => x.AccountId)
                .OnDelete(DeleteBehavior.SetNull);

            e.HasIndex(x => new { x.UserId, x.IsActive });
        });

        private static void ConfigureBudgets(ModelBuilder b) => b.Entity<MonthlyBudget>(e =>
        {
            e.ToTable("MonthlyBudgets");
            e.HasKey(x => x.Id);
            e.Property(x => x.LimitAmount).HasColumnType(Money);

            e.HasOne(x => x.Concept)
                .WithMany()
                .HasForeignKey(x => x.ConceptId)
                .OnDelete(DeleteBehavior.Cascade);

            e.HasIndex(x => new { x.UserId, x.ConceptId, x.Year, x.Month }).IsUnique();
        });

        private static void ConfigureDebts(ModelBuilder b)
        {
            b.Entity<Debt>(e =>
            {
                e.ToTable("Debts");
                e.HasKey(x => x.Id);
                e.Property(x => x.Name).IsRequired().HasMaxLength(120);
                e.Property(x => x.Lender).HasMaxLength(120);
                e.Property(x => x.Notes).HasMaxLength(500);
                e.Property(x => x.PrincipalAmount).HasColumnType(Money);
                e.Property(x => x.InstallmentAmount).HasColumnType(Money);
                e.Property(x => x.AnnualNominalRate).HasColumnType(Rate);
                e.Property(x => x.AnnualEquivalentRate).HasColumnType(Rate);

                e.HasOne(x => x.Concept)
                    .WithMany()
                    .HasForeignKey(x => x.ConceptId)
                    .OnDelete(DeleteBehavior.SetNull);

                e.HasOne(x => x.Account)
                    .WithMany()
                    .HasForeignKey(x => x.AccountId)
                    .OnDelete(DeleteBehavior.SetNull);

                e.HasIndex(x => new { x.UserId, x.Status });
            });

            b.Entity<DebtScheduleItem>(e =>
            {
                e.ToTable("DebtScheduleItems");
                e.HasKey(x => x.Id);
                e.Property(x => x.InstallmentAmount).HasColumnType(Money);
                e.Property(x => x.PrincipalPortion).HasColumnType(Money);
                e.Property(x => x.InterestPortion).HasColumnType(Money);
                e.Property(x => x.RemainingPrincipal).HasColumnType(Money);
                e.Property(x => x.PaidAmount).HasColumnType(Money);

                e.HasOne(x => x.Debt)
                    .WithMany(d => d.Schedule)
                    .HasForeignKey(x => x.DebtId)
                    .OnDelete(DeleteBehavior.Cascade);

                e.HasIndex(x => new { x.DebtId, x.InstallmentNumber }).IsUnique();
            });
        }

        private static void ConfigureCounterparties(ModelBuilder b)
        {
            b.Entity<Counterparty>(e =>
            {
                e.ToTable("Counterparties");
                e.HasKey(x => x.Id);
                e.Property(x => x.Name).IsRequired().HasMaxLength(120);
                e.Property(x => x.PhoneNumber).HasMaxLength(30);
                e.Property(x => x.BankName).HasMaxLength(120);
                e.Property(x => x.Notes).HasMaxLength(500);

                e.HasIndex(x => new { x.UserId, x.Name }).IsUnique();
            });

            b.Entity<PersonalLoan>(e =>
            {
                e.ToTable("PersonalLoans");
                e.HasKey(x => x.Id);
                e.Property(x => x.Description).HasMaxLength(300);
                e.Property(x => x.Notes).HasMaxLength(500);
                e.Property(x => x.PrincipalAmount).HasColumnType(Money);

                e.HasOne(x => x.Counterparty)
                    .WithMany(c => c.Loans)
                    .HasForeignKey(x => x.CounterpartyId)
                    .OnDelete(DeleteBehavior.Restrict);

                e.HasIndex(x => new { x.UserId, x.IsSettled });
            });
        }

        private static void ConfigureSavings(ModelBuilder b) => b.Entity<SavingsGoal>(e =>
        {
            e.ToTable("SavingsGoals");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).IsRequired().HasMaxLength(120);
            e.Property(x => x.TargetAmount).HasColumnType(Money);
            e.Property(x => x.OpeningBalance).HasColumnType(Money);

            e.HasOne(x => x.Counterparty)
                .WithMany()
                .HasForeignKey(x => x.CounterpartyId)
                .OnDelete(DeleteBehavior.SetNull);

            e.HasOne(x => x.Account)
                .WithMany()
                .HasForeignKey(x => x.AccountId)
                .OnDelete(DeleteBehavior.SetNull);

            e.HasIndex(x => new { x.UserId, x.IsActive });
        });

        private static void ConfigureImports(ModelBuilder b)
        {
            b.Entity<ImportBatch>(e =>
            {
                e.ToTable("ImportBatches");
                e.HasKey(x => x.Id);
                e.Property(x => x.FileName).HasMaxLength(260);
                e.Property(x => x.BankBalance).HasColumnType(Money);

                e.HasOne(x => x.Account)
                    .WithMany()
                    .HasForeignKey(x => x.AccountId)
                    .OnDelete(DeleteBehavior.SetNull);

                e.HasIndex(x => new { x.UserId, x.Status });
            });

            b.Entity<ImportRow>(e =>
            {
                e.ToTable("ImportRows");
                e.HasKey(x => x.Id);
                e.Property(x => x.Amount).HasColumnType(Money);
                e.Property(x => x.Fee).HasColumnType(Money);
                e.Property(x => x.Currency).HasMaxLength(3);
                e.Property(x => x.RawDescription).IsRequired().HasMaxLength(500);
                e.Property(x => x.NormalizedDescription).HasMaxLength(500);
                e.Property(x => x.Fingerprint).IsRequired().HasMaxLength(64);
                e.Property(x => x.SuggestionSource).HasMaxLength(40);
                e.Property(x => x.SuggestionConfidence).HasColumnType("decimal(5,4)");
                e.Property(x => x.PasanacoParticipantId).HasMaxLength(64);

                e.HasOne(x => x.Batch)
                    .WithMany(bt => bt.Rows)
                    .HasForeignKey(x => x.BatchId)
                    .OnDelete(DeleteBehavior.Cascade);

                e.HasOne(x => x.SuggestedConcept)
                    .WithMany()
                    .HasForeignKey(x => x.SuggestedConceptId)
                    .OnDelete(DeleteBehavior.SetNull);

                e.HasIndex(x => new { x.UserId, x.Fingerprint });
                e.HasIndex(x => new { x.BatchId, x.RowNumber }).IsUnique();
                e.HasIndex(x => x.PlannedEntryId);
                e.HasIndex(x => x.ReminderId);
                e.HasIndex(x => x.SettlementId);
            });

            b.Entity<ImportRowAllocation>(e =>
            {
                e.ToTable("ImportRowAllocations");
                e.HasKey(x => x.Id);
                e.Property(x => x.Amount).HasColumnType(Money);

                e.HasOne(x => x.ImportRow)
                    .WithMany(row => row.Allocations)
                    .HasForeignKey(x => x.ImportRowId)
                    .OnDelete(DeleteBehavior.Cascade);

                e.HasOne<Counterparty>()
                    .WithMany()
                    .HasForeignKey(x => x.CounterpartyId)
                    .OnDelete(DeleteBehavior.Restrict);

                e.HasOne(x => x.Concept)
                    .WithMany()
                    .HasForeignKey(x => x.ConceptId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            b.Entity<ImportRowPlannedAllocation>(e =>
            {
                e.ToTable("ImportRowPlannedAllocations");
                e.HasKey(x => x.Id);
                e.Property(x => x.Amount).HasColumnType(Money);
                e.HasOne(x => x.ImportRow)
                    .WithMany(row => row.PlannedAllocations)
                    .HasForeignKey(x => x.ImportRowId)
                    .OnDelete(DeleteBehavior.Cascade);
                e.HasOne<LedgerEntry>()
                    .WithMany()
                    .HasForeignKey(x => x.PlannedEntryId)
                    .OnDelete(DeleteBehavior.Restrict);
                e.HasIndex(x => new { x.ImportRowId, x.PlannedEntryId }).IsUnique();
            });

            b.Entity<ConceptMapping>(e =>
            {
                e.ToTable("ConceptMappings");
                e.HasKey(x => x.Id);
                e.Property(x => x.Pattern).IsRequired().HasMaxLength(200);

                e.HasOne(x => x.Concept)
                    .WithMany()
                    .HasForeignKey(x => x.ConceptId)
                    .OnDelete(DeleteBehavior.Cascade);

                e.HasOne(x => x.Account)
                    .WithMany()
                    .HasForeignKey(x => x.AccountId)
                    .OnDelete(DeleteBehavior.SetNull);

                e.HasIndex(x => new { x.UserId, x.AccountId, x.Pattern }).IsUnique();
            });

            b.Entity<PersonalFinance.Domain.Advice.Entities.AdviceNote>(e =>
            {
                e.ToTable("AdviceNotes");
                e.HasKey(x => x.Id);
                e.Property(x => x.InsightTitle).IsRequired().HasMaxLength(200);
                e.Property(x => x.UserMessage).IsRequired();
                e.Property(x => x.AssistantReply).IsRequired();

                e.HasIndex(x => new { x.UserId, x.Year, x.Month });
            });

            b.Entity<PersonalFinance.Domain.Advice.Entities.ServiceReview>(e =>
            {
                e.ToTable("ServiceReviews");
                e.HasKey(x => x.Id);
                e.Property(x => x.Status).IsRequired().HasMaxLength(20);
                e.Property(x => x.Summary).HasMaxLength(2000);
                e.Property(x => x.Error).HasMaxLength(500);
                e.Property(x => x.Model).HasMaxLength(100);

                e.HasIndex(x => new { x.UserId, x.StartedAt });
            });

            b.Entity<PersonalFinance.Domain.Advice.Entities.ServiceNote>(e =>
            {
                e.ToTable("ServiceNotes");
                e.HasKey(x => x.Id);
                e.Property(x => x.ServiceKey).IsRequired().HasMaxLength(200);
                e.Property(x => x.ServiceName).IsRequired().HasMaxLength(200);
                e.Property(x => x.Message).HasMaxLength(1000);

                e.HasIndex(x => new { x.UserId, x.ServiceKey }).IsUnique();
            });

            ConfigureSettlements(b);
        }

        private static void ConfigureSettlements(ModelBuilder b)
        {
            b.Entity<PersonalFinance.Domain.Settlements.Entities.Settlement>(e =>
            {
                e.ToTable("Settlements");
                e.HasKey(x => x.Id);
                e.Property(x => x.Title).IsRequired().HasMaxLength(200);
                e.Property(x => x.ClosingNote).HasMaxLength(500);
                e.Property(x => x.CarriedOverAmount).HasColumnType(Money);
                e.Property(x => x.LinkedLoanBalanceSnapshot).HasColumnType(Money);
                e.Property(x => x.Status).HasConversion<int>();

                e.HasOne<Counterparty>()
                    .WithMany()
                    .HasForeignKey(x => x.CounterpartyId)
                    .OnDelete(DeleteBehavior.Cascade);

                e.HasOne<PersonalFinance.Api.Models.Entities.Loan>()
                    .WithMany()
                    .HasForeignKey(x => x.LinkedLoanId)
                    .OnDelete(DeleteBehavior.SetNull);

                e.HasMany(x => x.Lines)
                    .WithOne(x => x.Settlement!)
                    .HasForeignKey(x => x.SettlementId)
                    .OnDelete(DeleteBehavior.Cascade);

                e.HasIndex(x => new { x.UserId, x.CounterpartyId, x.Status });
                e.HasIndex(x => x.LinkedLoanId);
            });

            b.Entity<PersonalFinance.Domain.Settlements.Entities.SettlementLine>(e =>
            {
                e.ToTable("SettlementLines");
                e.HasKey(x => x.Id);
                e.Property(x => x.Description).IsRequired().HasMaxLength(200);
                e.Property(x => x.Amount).HasColumnType(Money);
                e.Property(x => x.FullAmount).HasColumnType(Money);
                e.Property(x => x.Kind).HasConversion<int>();
                e.Ignore(x => x.SignedAmount);
                e.Ignore(x => x.IsShared);

                e.HasIndex(x => x.SettlementId);
                e.HasIndex(x => x.LedgerEntryId);
            });

            b.Entity<PersonalFinance.Domain.Settlements.Entities.CounterpartyRecurringLine>(e =>
            {
                e.ToTable("CounterpartyRecurringLines");
                e.HasKey(x => x.Id);
                e.Property(x => x.Description).IsRequired().HasMaxLength(200);
                e.Property(x => x.Amount).HasColumnType(Money);
                e.Property(x => x.Kind).HasConversion<int>();

                e.HasOne<Counterparty>()
                    .WithMany()
                    .HasForeignKey(x => x.CounterpartyId)
                    .OnDelete(DeleteBehavior.Cascade);

                e.HasOne<Concept>()
                    .WithMany()
                    .HasForeignKey(x => x.ConceptId)
                    .OnDelete(DeleteBehavior.SetNull);

                e.HasIndex(x => new { x.UserId, x.CounterpartyId });
                e.HasIndex(x => x.ConceptId);
            });
        }
    }
}
