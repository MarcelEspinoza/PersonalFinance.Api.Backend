using Microsoft.EntityFrameworkCore;
using PersonalFinance.Api.Models.Entities;

namespace PersonalFinance.Api.Data.Configuration
{
    public static class ContractsModelConfiguration
    {
        public static void ApplyContracts(this ModelBuilder builder)
        {
            builder.Entity<Contract>(entity =>
            {
                entity.ToTable("Contracts");
                entity.HasKey(item => item.Id);
                entity.Property(item => item.Company).HasMaxLength(Contract.CompanyMaxLength).IsRequired();
                entity.Property(item => item.Service).HasMaxLength(Contract.ServiceMaxLength);
                entity.Property(item => item.SenderDomains).HasMaxLength(Contract.SenderDomainsMaxLength);
                entity.Property(item => item.Price).HasPrecision(18, 2);
                entity.Property(item => item.BillingFrequency).HasMaxLength(20);
                entity.Property(item => item.RenewalType).HasMaxLength(20);
                entity.Property(item => item.CancellationMethod).HasMaxLength(Contract.CancellationMethodMaxLength);
                entity.Property(item => item.Notes).HasMaxLength(Contract.NotesMaxLength);
                entity.HasIndex(item => new { item.UserId, item.Company });
                entity.HasMany(item => item.Versions).WithOne(version => version.Contract)
                    .HasForeignKey(version => version.ContractId).OnDelete(DeleteBehavior.Cascade);
            });
            builder.Entity<ContractVersion>(entity =>
            {
                entity.ToTable("ContractVersions");
                entity.HasKey(item => item.Id);
                entity.Property(item => item.Source).HasMaxLength(10);
                entity.Property(item => item.GmailMessageId).HasMaxLength(100);
                entity.Property(item => item.Subject).HasMaxLength(ContractVersion.SubjectMaxLength);
                entity.Property(item => item.Sender).HasMaxLength(ContractVersion.SenderMaxLength);
                entity.Property(item => item.SuggestedCompany).HasMaxLength(Contract.CompanyMaxLength);
                entity.Property(item => item.ContentHash).HasMaxLength(64);
                entity.Property(item => item.Text).HasColumnType("longtext");
                entity.Property(item => item.Status).HasMaxLength(20);
                entity.Property(item => item.LastError).HasMaxLength(ContractVersion.ErrorMaxLength);
                entity.Property(item => item.DocumentType).HasMaxLength(150);
                entity.Property(item => item.Summary).HasMaxLength(ContractVersion.SummaryMaxLength);
                entity.Property(item => item.ChangesJson).HasColumnType("text");
                entity.Property(item => item.MoneyImpact).HasMaxLength(10);
                entity.Property(item => item.ImpactAmount).HasPrecision(18, 2);
                entity.Property(item => item.ActionType).HasMaxLength(10);
                entity.Property(item => item.ActionDescription).HasMaxLength(ContractVersion.ActionDescriptionMaxLength);
                entity.HasIndex(item => new { item.UserId, item.GmailMessageId }).IsUnique();
                entity.HasIndex(item => new { item.ContractId, item.ContentHash });
                entity.HasIndex(item => new { item.Status, item.RetryAt });
                entity.HasIndex(item => new { item.UserId, item.Status, item.ReadAt });
                entity.HasMany(item => item.Documents).WithOne(document => document.Version)
                    .HasForeignKey(document => document.VersionId).OnDelete(DeleteBehavior.Cascade);
            });
            builder.Entity<ContractDocument>(entity =>
            {
                entity.ToTable("ContractDocuments");
                entity.HasKey(item => item.Id);
                entity.Property(item => item.Kind).HasMaxLength(10);
                entity.Property(item => item.FileName).HasMaxLength(ContractDocument.FileNameMaxLength);
                entity.Property(item => item.ContentType).HasMaxLength(100);
                entity.Property(item => item.Content).HasColumnType("longblob");
            });
            builder.Entity<GmailConnection>(entity =>
            {
                entity.ToTable("GmailConnections");
                entity.HasKey(item => item.UserId);
                entity.Property(item => item.AccessToken).HasMaxLength(8192).HasColumnType("text");
                entity.Property(item => item.RefreshToken).HasMaxLength(8192).HasColumnType("text");
                entity.Property(item => item.Email).HasMaxLength(320);
                entity.Property(item => item.Label).HasMaxLength(GmailConnection.LabelMaxLength);
                entity.Property(item => item.LastError).HasMaxLength(500);
            });
            builder.Entity<GmailAuthorization>(entity =>
            {
                entity.ToTable("GmailAuthorizations");
                entity.HasKey(item => item.StateHash);
                entity.Property(item => item.StateHash).HasMaxLength(64);
                entity.Property(item => item.CodeVerifier).HasMaxLength(1024);
                entity.HasIndex(item => new { item.UserId, item.ExpiresAt });
            });
            builder.Entity<GmailProcessedMessage>(entity =>
            {
                entity.ToTable("GmailProcessedMessages");
                entity.HasKey(item => new { item.UserId, item.MessageId });
                entity.Property(item => item.MessageId).HasMaxLength(100);
            });
        }
    }
}
