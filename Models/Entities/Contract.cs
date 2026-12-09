namespace PersonalFinance.Api.Models.Entities
{
    public sealed class Contract
    {
        public const int CompanyMaxLength = 150;
        public const int ServiceMaxLength = 150;
        public const int SenderDomainsMaxLength = 500;
        public const int CancellationMethodMaxLength = 300;
        public const int NotesMaxLength = 1000;

        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid UserId { get; set; }
        public string Company { get; set; } = string.Empty;
        public string? Service { get; set; }
        public string? SenderDomains { get; set; }
        public bool IsActive { get; set; } = true;
        public DateOnly? StartDate { get; set; }
        public DateOnly? EndDate { get; set; }
        public decimal? Price { get; set; }
        public string? BillingFrequency { get; set; }
        public DateOnly? CommitmentEndDate { get; set; }
        public string? RenewalType { get; set; }
        public string? CancellationMethod { get; set; }
        public int? CancellationNoticeDays { get; set; }
        public Guid? ConceptId { get; set; }
        public string? Notes { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? UpdatedAt { get; set; }
        public ICollection<ContractVersion> Versions { get; set; } = new List<ContractVersion>();
    }

    public static class ContractVersionStatus
    {
        public const string PendingMatch = "pending_match";
        public const string Stored = "stored";
        public const string PendingExplanation = "pending_explanation";
        public const string Explained = "explained";
        public const string Failed = "failed";
    }

    public sealed class ContractVersion
    {
        public const int SubjectMaxLength = 300;
        public const int SenderMaxLength = 300;
        public const int SummaryMaxLength = 2000;
        public const int ActionDescriptionMaxLength = 500;
        public const int ErrorMaxLength = 500;

        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid UserId { get; set; }
        public Guid? ContractId { get; set; }
        public Contract? Contract { get; set; }
        public string Source { get; set; } = "manual";
        public string? GmailMessageId { get; set; }
        public string? Subject { get; set; }
        public string? Sender { get; set; }
        public string? SuggestedCompany { get; set; }
        public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;
        public string ContentHash { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
        public string Status { get; set; } = ContractVersionStatus.Stored;
        public int Attempts { get; set; }
        public DateTime? RetryAt { get; set; }
        public string? LastError { get; set; }
        public string? DocumentType { get; set; }
        public string? Summary { get; set; }
        public string? ChangesJson { get; set; }
        public DateOnly? EffectiveDate { get; set; }
        public string MoneyImpact { get; set; } = "unknown";
        public decimal? ImpactAmount { get; set; }
        public string? ActionType { get; set; }
        public string? ActionDescription { get; set; }
        public DateOnly? ActionDeadline { get; set; }
        public DateTime? ExplainedAt { get; set; }
        public DateTime? ReadAt { get; set; }
        public Guid? ReminderId { get; set; }
        public DateTime? EmailedAt { get; set; }
        public int EmailAttempts { get; set; }
        public ICollection<ContractDocument> Documents { get; set; } = new List<ContractDocument>();
    }

    public sealed class ContractDocument
    {
        public const int FileNameMaxLength = 255;
        public const int MaxContentBytes = 5 * 1024 * 1024;

        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid VersionId { get; set; }
        public ContractVersion? Version { get; set; }
        public string Kind { get; set; } = "upload";
        public string FileName { get; set; } = string.Empty;
        public string ContentType { get; set; } = "application/octet-stream";
        public int Size { get; set; }
        public byte[] Content { get; set; } = [];
    }

    public sealed class GmailConnection
    {
        public const string DefaultLabel = "Contratos";
        public const int LabelMaxLength = 100;

        public Guid UserId { get; set; }
        public Guid Generation { get; set; } = Guid.NewGuid();
        public string? AccessToken { get; set; }
        public string? RefreshToken { get; set; }
        public DateTime? AccessTokenExpiresAt { get; set; }
        public string? Email { get; set; }
        public string Label { get; set; } = DefaultLabel;
        public DateTime? ConnectedAt { get; set; }
        public DateTime? LastSyncedAt { get; set; }
        public string? LastError { get; set; }
        public bool NeedsReconnect { get; set; }
        public int Attempts { get; set; }
        public DateTime? RetryAt { get; set; }
        public Guid? LeaseId { get; set; }
        public DateTime? LeaseUntil { get; set; }
    }

    public sealed class GmailAuthorization
    {
        public string StateHash { get; set; } = string.Empty;
        public Guid UserId { get; set; }
        public Guid ConnectionGeneration { get; set; }
        public string CodeVerifier { get; set; } = string.Empty;
        public DateTime ExpiresAt { get; set; }
    }

    public sealed class GmailProcessedMessage
    {
        public Guid UserId { get; set; }
        public string MessageId { get; set; } = string.Empty;
        public DateTime ProcessedAt { get; set; } = DateTime.UtcNow;
    }
}
