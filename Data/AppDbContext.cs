using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using PersonalFinance.Api.Common.Interfaces;
using PersonalFinance.Api.Data.Configuration;
using PersonalFinance.Api.Models.Entities;
using PersonalFinance.Domain.Ledger.Entities;

namespace PersonalFinance.Api.Data
{
    public class AppDbContext : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>, IAppDbContext
    {
        public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

        public new DbSet<User> Users => Set<User>();
        public DbSet<Income> Incomes { get; set; }
        public DbSet<Expense> Expenses { get; set; }
        public DbSet<Category> Categories { get; set; }
        public DbSet<Loan> Loans { get; set; }
        public DbSet<LoanPayment> LoanPayments { get; set; }
        public DbSet<SavingAccount> SavingAccounts { get; set; }
        public DbSet<SavingMovement> SavingMovements { get; set; }
        public DbSet<Pasanaco> Pasanacos { get; set; }
        public DbSet<Participant> Participants { get; set; }
        public DbSet<PasanacoPayment> PasanacoPayments { get; set; }
        public DbSet<Bank> Banks { get; set; }
        public DbSet<Reconciliation> Reconciliations { get; set; }
        public DbSet<FinancialCommitment> FinancialCommitments { get; set; }
        public DbSet<Reminder> Reminders { get; set; }
        public DbSet<Budget> Budgets { get; set; }
        public DbSet<ZeusHourPass> ZeusHourPasses => Set<ZeusHourPass>();
        public DbSet<ZeusHourUsage> ZeusHourUsages => Set<ZeusHourUsage>();
        public DbSet<ZeusCareStay> ZeusCareStays => Set<ZeusCareStay>();
        public DbSet<Trip> Trips => Set<Trip>();
        public DbSet<TripEntry> TripEntries => Set<TripEntry>();
        public DbSet<GoogleCalendarConnection> GoogleCalendarConnections => Set<GoogleCalendarConnection>();
        public DbSet<GoogleCalendarAuthorization> GoogleCalendarAuthorizations => Set<GoogleCalendarAuthorization>();
        public DbSet<GoogleSyncItem> GoogleSyncItems => Set<GoogleSyncItem>();
        public DbSet<Contract> Contracts => Set<Contract>();
        public DbSet<ContractVersion> ContractVersions => Set<ContractVersion>();
        public DbSet<ContractDocument> ContractDocuments => Set<ContractDocument>();
        public DbSet<GmailConnection> GmailConnections => Set<GmailConnection>();
        public DbSet<GmailAuthorization> GmailAuthorizations => Set<GmailAuthorization>();
        public DbSet<GmailProcessedMessage> GmailProcessedMessages => Set<GmailProcessedMessage>();

        // Modelo de dominio nuevo (ledger). Convive con el anterior hasta que
        // se porten controladores y servicios. Se expone vía IAppDbContext
        // para que los casos de uso no alcancen a las tablas legadas.
        public DbSet<Account> Accounts => Set<Account>();
        public DbSet<ConceptGroup> ConceptGroups => Set<ConceptGroup>();
        public DbSet<Concept> Concepts => Set<Concept>();
        public DbSet<MonthlyPeriod> MonthlyPeriods => Set<MonthlyPeriod>();
        public DbSet<PayrollBoundary> PayrollBoundaries => Set<PayrollBoundary>();
        public DbSet<LedgerEntry> LedgerEntries => Set<LedgerEntry>();
        public DbSet<RecurringRule> RecurringRules => Set<RecurringRule>();
        public DbSet<MonthlyBudget> MonthlyBudgets => Set<MonthlyBudget>();
        public DbSet<Debt> Debts => Set<Debt>();
        public DbSet<DebtScheduleItem> DebtScheduleItems => Set<DebtScheduleItem>();
        public DbSet<Counterparty> Counterparties => Set<Counterparty>();
        public DbSet<PersonalLoan> PersonalLoans => Set<PersonalLoan>();
        public DbSet<SavingsGoal> SavingsGoals => Set<SavingsGoal>();
        public DbSet<ImportBatch> ImportBatches => Set<ImportBatch>();
        public DbSet<ImportRow> ImportRows => Set<ImportRow>();
        public DbSet<ImportRowAllocation> ImportRowAllocations => Set<ImportRowAllocation>();
        public DbSet<ImportRowPlannedAllocation> ImportRowPlannedAllocations => Set<ImportRowPlannedAllocation>();
        public DbSet<ConceptMapping> ConceptMappings => Set<ConceptMapping>();
        public DbSet<PersonalFinance.Domain.Advice.Entities.AdviceNote> AdviceNotes =>
            Set<PersonalFinance.Domain.Advice.Entities.AdviceNote>();
        public DbSet<PersonalFinance.Domain.Advice.Entities.ServiceReview> ServiceReviews =>
            Set<PersonalFinance.Domain.Advice.Entities.ServiceReview>();
        public DbSet<PersonalFinance.Domain.Advice.Entities.ServiceNote> ServiceNotes =>
            Set<PersonalFinance.Domain.Advice.Entities.ServiceNote>();
        public DbSet<PersonalFinance.Domain.Settlements.Entities.Settlement> Settlements =>
            Set<PersonalFinance.Domain.Settlements.Entities.Settlement>();
        public DbSet<PersonalFinance.Domain.Settlements.Entities.SettlementLine> SettlementLines =>
            Set<PersonalFinance.Domain.Settlements.Entities.SettlementLine>();
        public DbSet<PersonalFinance.Domain.Settlements.Entities.CounterpartyRecurringLine> CounterpartyRecurringLines =>
            Set<PersonalFinance.Domain.Settlements.Entities.CounterpartyRecurringLine>();


        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<Category>()
                .Property(c => c.Id)
                .ValueGeneratedOnAdd(); // normal para usuarios

            modelBuilder.Entity<Category>().HasData(
                new Category
                {
                    Id = 100,
                    Name = "Préstamo personal",
                    Description = "Categoría de sistema",
                    UserId = Guid.Empty,
                    IsSystem = true,
                    IsActive = true,
                    CreatedAt = DateTime.SpecifyKind(new DateTime(2025, 1, 1, 0, 0, 0), DateTimeKind.Utc)
                },
                new Category
                {
                    Id = 101,
                    Name = "Préstamo bancario",
                    Description = "Categoría de sistema",
                    UserId = Guid.Empty,
                    IsSystem = true,
                    IsActive = true,
                    CreatedAt = DateTime.SpecifyKind(new DateTime(2025, 1, 1, 0, 0, 0), DateTimeKind.Utc)
                },
                new Category
                {
                    Id = 200,
                    Name = "Ahorro",
                    Description = "Categoría de sistema para registrar aportes de ahorro",
                    UserId = Guid.Empty,
                    IsSystem = true,
                    IsActive = true,
                    CreatedAt = DateTime.SpecifyKind(new DateTime(2025, 1, 1, 0, 0, 0), DateTimeKind.Utc)
                },
                new Category
                {
                    Id = 300,
                    Name = "Pasanaco",
                    Description = "Pagos mensuales del juego Pasanaco",
                    UserId = Guid.Empty,
                    IsSystem = true,
                    IsActive = true,
                    CreatedAt = DateTime.SpecifyKind(new DateTime(2025, 1, 1, 0, 0, 0), DateTimeKind.Utc)
                },
                new Category
                {
                    Id = 400,
                    Name = "Transferencia",
                    Description = "Categoría de sistema para traspasos internos",
                    UserId = Guid.Empty,
                    IsSystem = true,
                    IsActive = true,
                    CreatedAt = DateTime.SpecifyKind(new DateTime(2025, 1, 1, 0, 0, 0), DateTimeKind.Utc)
                }
            );


            modelBuilder.Entity<Expense>()
                .HasOne(e => e.Loan)
                .WithMany()
                .HasForeignKey(e => e.LoanId)
                .OnDelete(DeleteBehavior.Restrict); // no borra ni toca Expenses al borrar Loan

            modelBuilder.Entity<LoanPayment>()
                .HasOne(lp => lp.Loan)
                .WithMany(l => l.Payments)
                .HasForeignKey(lp => lp.LoanId)
                .OnDelete(DeleteBehavior.Cascade); // al borrar Loan, sí se borran sus pagos

            modelBuilder.Entity<LoanPayment>()
                .HasOne(lp => lp.Expense)
                .WithMany() // relación opcional y unidireccional
                .HasForeignKey(lp => lp.ExpenseId)
                .OnDelete(DeleteBehavior.Restrict); // 👈 evita cascadas múltiples

            modelBuilder.Entity<Pasanaco>()
                .HasIndex(p => p.UserId);

            modelBuilder.Entity<Pasanaco>()
                .HasMany(p => p.Participants)
                .WithOne(p => p.Pasanaco)
                .HasForeignKey(p => p.PasanacoId);

            modelBuilder.Entity<Pasanaco>()
                .HasMany(p => p.Payments)
                .WithOne(p => p.Pasanaco)
                .HasForeignKey(p => p.PasanacoId);

            modelBuilder.Entity<Participant>()
                .HasMany(p => p.Payments)
                .WithOne(p => p.Participant)
                .HasForeignKey(p => p.ParticipantId);

            modelBuilder.Entity<PasanacoPayment>()
                .HasOne(p => p.Participant)
                .WithMany(p => p.Payments)
                .HasForeignKey(p => p.ParticipantId);

            modelBuilder.Entity<PasanacoPayment>()
                .HasOne(p => p.Pasanaco)
                .WithMany(p => p.Payments)
                .HasForeignKey(p => p.PasanacoId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Participant>()
                .HasIndex(p => new { p.PasanacoId, p.AssignedNumber })
                .IsUnique();

            modelBuilder.Entity<Income>()
                .HasOne<Bank>(i => i.Bank)
                .WithMany() // si no quieres colección en Bank; o WithMany(b => b.Incomes) si la añades
                .HasForeignKey(i => i.BankId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<Expense>()
                .HasOne<Bank>(e => e.Bank)
                .WithMany()
                .HasForeignKey(e => e.BankId)
                .OnDelete(DeleteBehavior.SetNull);

            // index para consultas por BankId (opcional pero recomendable)
            modelBuilder.Entity<Income>().HasIndex(i => i.BankId);
            modelBuilder.Entity<Expense>().HasIndex(e => e.BankId);

            modelBuilder.Entity<FinancialCommitment>()
                .HasIndex(c => new { c.UserId, c.StartMonth });

            modelBuilder.Entity<Reminder>()
                .HasIndex(r => new { r.UserId, r.IsDone, r.DueDate });

            modelBuilder.Entity<Budget>()
                .HasIndex(b => new { b.UserId, b.CategoryId });

            modelBuilder.ApplyLedgerModel();
            modelBuilder.ApplyGoogleCalendar();
            modelBuilder.ApplyContracts();
            modelBuilder.Entity<ZeusHourPass>(entity =>
            {
                entity.ToTable("ZeusHourPasses");
                entity.HasKey(pass => pass.Id);
                entity.HasIndex(pass => new { pass.UserId, pass.PurchasedOn });
                entity.HasIndex(pass => pass.LedgerEntryId).IsUnique();
                entity.HasOne(pass => pass.LedgerEntry).WithMany()
                    .HasForeignKey(pass => pass.LedgerEntryId).OnDelete(DeleteBehavior.Restrict);
            });
            modelBuilder.Entity<ZeusHourUsage>(entity =>
            {
                entity.ToTable("ZeusHourUsages");
                entity.HasKey(usage => usage.Id);
                entity.Property(usage => usage.Note).HasMaxLength(300);
                entity.HasIndex(usage => new { usage.UserId, usage.Date });
            });
            modelBuilder.Entity<ZeusCareStay>(entity =>
            {
                entity.ToTable("ZeusCareStays");
                entity.HasKey(stay => stay.Id);
                entity.Property(stay => stay.Provider).HasMaxLength(20);
                entity.Property(stay => stay.Kind).HasMaxLength(10)
                    .HasConversion(
                        kind => kind == "cancellation" ? "cancel" : kind,
                        kind => kind == "cancel" ? "cancellation" : kind);
                entity.Property(stay => stay.Note).HasMaxLength(300);
                entity.Property(stay => stay.Amount).HasPrecision(18, 2);
                entity.HasIndex(stay => new { stay.UserId, stay.Provider, stay.Date });
                entity.HasOne(stay => stay.LedgerEntry).WithMany()
                    .HasForeignKey(stay => stay.LedgerEntryId).OnDelete(DeleteBehavior.Restrict);
            });
            modelBuilder.Entity<Trip>(entity =>
            {
                entity.ToTable("Trips");
                entity.HasKey(trip => trip.Id);
                entity.Property(trip => trip.Name).HasMaxLength(150).IsRequired();
                entity.Property(trip => trip.Destination).HasMaxLength(150);
                entity.Property(trip => trip.Notes).HasMaxLength(500);
                entity.HasIndex(trip => new { trip.UserId, trip.StartDate });
            });
            modelBuilder.Entity<TripEntry>(entity =>
            {
                entity.ToTable("TripEntries");
                entity.HasKey(link => link.LedgerEntryId);
                entity.HasIndex(link => new { link.TripId, link.LedgerEntryId }).IsUnique();
                entity.HasOne(link => link.Trip).WithMany(trip => trip.Entries)
                    .HasForeignKey(link => link.TripId).OnDelete(DeleteBehavior.Cascade);
                entity.HasOne(link => link.LedgerEntry).WithOne()
                    .HasForeignKey<TripEntry>(link => link.LedgerEntryId).OnDelete(DeleteBehavior.Cascade);
            });
        }


    }
}
