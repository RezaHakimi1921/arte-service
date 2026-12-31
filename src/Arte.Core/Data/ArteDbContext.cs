using System.Linq.Expressions;
using Arte.Core.Billing;
using Arte.Core.Cases;
using Arte.Core.Common;
using Arte.Core.Customers;
using Arte.Core.Identity;
using Arte.Core.Messaging;
using Arte.Core.Surveys;
using Arte.Core.Tenancy;
using Arte.Core.Workflows;
using Arte.Core.Workshop;
using Arte.Core.Licensing;
using Arte.Core.Platform;
using Microsoft.EntityFrameworkCore;

namespace Arte.Core.Data;

public sealed class ArteDbContext(DbContextOptions<ArteDbContext> options, ITenantContext tenant) : DbContext(options)
{
    public const string TenantFilter = "tenant";
    public const string SoftDeleteFilter = "soft_delete";
    /// <summary>Hides Arte support memberships everywhere except sign-in and request resolution.</summary>
    public const string SupportFilter = "support";

    /// <summary>Read by the global query filters on every query, so it must stay a member of the context.</summary>
    public Guid? CurrentTenantId => tenant.TenantId;

    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<BusinessTypeRequest> BusinessTypeRequests => Set<BusinessTypeRequest>();
    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Membership> Memberships => Set<Membership>();
    public DbSet<CaseCommissionGrant> CaseCommissionGrants => Set<CaseCommissionGrant>();
    public DbSet<MembershipWorkTypePay> MembershipWorkTypePays => Set<MembershipWorkTypePay>();
    public DbSet<StaffBonus> StaffBonuses => Set<StaffBonus>();
    public DbSet<StaffDeduction> StaffDeductions => Set<StaffDeduction>();
    public DbSet<StaffPayAuditLog> StaffPayAuditLogs => Set<StaffPayAuditLog>();
    public DbSet<StaffPaySettlement> StaffPaySettlements => Set<StaffPaySettlement>();
    public DbSet<OtpChallenge> OtpChallenges => Set<OtpChallenge>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<Plan> Plans => Set<Plan>();
    public DbSet<License> Licenses => Set<License>();
    public DbSet<LicenseProduct> LicenseProducts => Set<LicenseProduct>();
    public DbSet<LicensePackage> LicensePackages => Set<LicensePackage>();
    public DbSet<LicensePackageProduct> LicensePackageProducts => Set<LicensePackageProduct>();
    public DbSet<LicenseComparisonRow> LicenseComparisonRows => Set<LicenseComparisonRow>();
    public DbSet<LicenseOrder> LicenseOrders => Set<LicenseOrder>();
    public DbSet<FestivalSettings> FestivalSettings => Set<FestivalSettings>();
    public DbSet<PlatformSettings> PlatformSettings => Set<PlatformSettings>();
    public DbSet<PlatformSmsText> PlatformSmsTexts => Set<PlatformSmsText>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Asset> Assets => Set<Asset>();
    public DbSet<CustomerSourceChange> CustomerSourceChanges => Set<CustomerSourceChange>();
    public DbSet<StaffDocument> StaffDocuments => Set<StaffDocument>();
    public DbSet<StaffDocumentEvent> StaffDocumentEvents => Set<StaffDocumentEvent>();
    public DbSet<Workflow> Workflows => Set<Workflow>();
    public DbSet<Stage> Stages => Set<Stage>();
    public DbSet<Transition> Transitions => Set<Transition>();
    public DbSet<Case> Cases => Set<Case>();
    public DbSet<CaseEvent> CaseEvents => Set<CaseEvent>();
    public DbSet<CaseItem> CaseItems => Set<CaseItem>();
    public DbSet<CaseService> CaseServices => Set<CaseService>();
    public DbSet<CaseServiceAssignment> CaseServiceAssignments => Set<CaseServiceAssignment>();
    public DbSet<CaseServicePerformer> CaseServicePerformers => Set<CaseServicePerformer>();
    public DbSet<CaseServiceEvent> CaseServiceEvents => Set<CaseServiceEvent>();
    public DbSet<CaseServiceWageGrant> CaseServiceWageGrants => Set<CaseServiceWageGrant>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<CatalogItem> CatalogItems => Set<CatalogItem>();
    public DbSet<CatalogPriceLog> CatalogPriceLogs => Set<CatalogPriceLog>();
    public DbSet<CaseAttachment> CaseAttachments => Set<CaseAttachment>();
    public DbSet<StandardItem> StandardItems => Set<StandardItem>();
    public DbSet<ServicePackage> ServicePackages => Set<ServicePackage>();
    public DbSet<ServicePackageLine> ServicePackageLines => Set<ServicePackageLine>();
    public DbSet<SurveyQuestion> SurveyQuestions => Set<SurveyQuestion>();
    public DbSet<SurveyInvite> SurveyInvites => Set<SurveyInvite>();
    public DbSet<SurveyAnswer> SurveyAnswers => Set<SurveyAnswer>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<NotificationRecipient> NotificationRecipients => Set<NotificationRecipient>();
    public DbSet<IntakeOption> IntakeOptions => Set<IntakeOption>();
    public DbSet<ChecklistTemplateItem> ChecklistTemplateItems => Set<ChecklistTemplateItem>();
    public DbSet<RequestTypeChecklistBinding> RequestTypeChecklistBindings => Set<RequestTypeChecklistBinding>();
    public DbSet<CaseChecklistItem> CaseChecklistItems => Set<CaseChecklistItem>();
    public DbSet<CaseFinding> CaseFindings => Set<CaseFinding>();
    public DbSet<CustomerDamageReport> CustomerDamageReports => Set<CustomerDamageReport>();
    public DbSet<ShopLossReport> ShopLossReports => Set<ShopLossReport>();
    public DbSet<PaymentTerminal> PaymentTerminals => Set<PaymentTerminal>();
    public DbSet<BankCard> BankCards => Set<BankCard>();
    public DbSet<CustomerReceipt> CustomerReceipts => Set<CustomerReceipt>();
    public DbSet<PushSubscription> PushSubscriptions => Set<PushSubscription>();
    public DbSet<SmsPlatformSettings> SmsSettings => Set<SmsPlatformSettings>();
    public DbSet<TenantSmsWallet> SmsWallets => Set<TenantSmsWallet>();
    public DbSet<SmsLedgerEntry> SmsLedger => Set<SmsLedgerEntry>();
    public DbSet<SmsTemplate> SmsTemplates => Set<SmsTemplate>();
    public DbSet<SmsTemplateChangeRequest> SmsTemplateChangeRequests => Set<SmsTemplateChangeRequest>();
    public DbSet<SmsChargeRequest> SmsChargeRequests => Set<SmsChargeRequest>();
    public DbSet<SmsOrder> SmsOrders => Set<SmsOrder>();
    public DbSet<SmsOrderPayment> SmsOrderPayments => Set<SmsOrderPayment>();
    public DbSet<SmsOutboundMessage> SmsOutboundMessages => Set<SmsOutboundMessage>();
    public DbSet<SmsSendLog> SmsSendLogs => Set<SmsSendLog>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Tenant>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(120);
            e.Property(x => x.Vertical).HasMaxLength(40);
            e.Property(x => x.Phone).HasMaxLength(20);
            e.Property(x => x.Address).HasMaxLength(300);
            e.Property(x => x.RequireFinalReview).HasDefaultValue(true);
        });

        // SMS credit (platform-managed, not tenant-filtered: every query names its TenantId).
        b.Entity<SmsPlatformSettings>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.PackagesJson).HasMaxLength(8000);
            e.Property(x => x.TaxRateBp).HasDefaultValue(SmsPackageCatalog.DefaultTaxRateBp);
            e.HasData(new SmsPlatformSettings
            {
                Id = 1,
                TaxRateBp = SmsPackageCatalog.DefaultTaxRateBp,
                PackagesJson = SmsPackageCatalog.DefaultPackagesJson,
                UpdatedAt = new DateTimeOffset(2026, 11, 7, 0, 0, 0, TimeSpan.Zero),
            });
        });
        b.Entity<TenantSmsWallet>(e =>
        {
            e.HasKey(x => x.TenantId);
            e.Property(x => x.TenantId).ValueGeneratedNever();
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<SmsLedgerEntry>(e =>
        {
            e.Property(x => x.Kind).HasMaxLength(20);
            e.Property(x => x.MessageKey).HasMaxLength(40);
            e.Property(x => x.Note).HasMaxLength(300);
            e.Property(x => x.SourceType).HasMaxLength(40);
            e.HasIndex(x => new { x.TenantId, x.CreatedAt });
            e.HasIndex(x => new { x.SourceType, x.SourceId })
                .IsUnique()
                .HasFilter("\"SourceType\" IS NOT NULL AND \"SourceId\" IS NOT NULL");
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<SmsSendLog>(e =>
        {
            e.Property(x => x.MessageKey).HasMaxLength(40);
            e.Property(x => x.Mobile).HasMaxLength(11);
            e.Property(x => x.Status).HasMaxLength(20);
            e.Property(x => x.Error).HasMaxLength(80);
            e.Property(x => x.Provider).HasMaxLength(20);
            e.Property(x => x.ProviderMessageId).HasMaxLength(80);
            e.Property(x => x.BodyText).HasMaxLength(SmsSendLog.MaxBody);
            e.Property(x => x.IdempotencyKey).HasMaxLength(120);
            e.HasIndex(x => new { x.TenantId, x.CreatedAt });
            e.HasIndex(x => new { x.CaseId, x.CreatedAt });
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<SmsTemplate>(e =>
        {
            e.HasKey(x => new { x.TenantId, x.MessageKey });
            e.Property(x => x.MessageKey).HasMaxLength(40);
            e.Property(x => x.DraftText).HasMaxLength(Arte.Core.Messaging.SmsTemplates.MaxLength);
            e.Property(x => x.ApprovedText).HasMaxLength(Arte.Core.Messaging.SmsTemplates.MaxLength);
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<SmsTemplateChangeRequest>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.MessageKey).HasMaxLength(40);
            e.Property(x => x.ProposedText).HasMaxLength(Arte.Core.Messaging.SmsTemplates.MaxLength);
            e.Property(x => x.Note).HasMaxLength(500);
            e.Property(x => x.Status).HasMaxLength(20);
            e.Property(x => x.ReviewNote).HasMaxLength(500);
            e.HasIndex(x => new { x.Status, x.CreatedAt });
            e.HasIndex(x => new { x.TenantId, x.MessageKey, x.CreatedAt });
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<SmsChargeRequest>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Status).HasMaxLength(20);
            e.Property(x => x.StoragePath).HasMaxLength(260);
            e.Property(x => x.ContentType).HasMaxLength(80);
            e.Property(x => x.Note).HasMaxLength(300);
            e.Property(x => x.ReviewNote).HasMaxLength(300);
            e.HasIndex(x => new { x.TenantId, x.Status, x.CreatedAt });
            e.HasIndex(x => new { x.Status, x.CreatedAt });
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<SmsOrder>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.PackageCode).HasMaxLength(40);
            e.Property(x => x.Status).HasMaxLength(20);
            e.Property(x => x.Note).HasMaxLength(300);
            e.Property(x => x.ReviewNote).HasMaxLength(300);
            e.HasIndex(x => x.ChargeRequestId).IsUnique().HasFilter("\"ChargeRequestId\" IS NOT NULL");
            e.HasIndex(x => new { x.TenantId, x.Status, x.CreatedAt });
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<SmsOrderPayment>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Method).HasMaxLength(20);
            e.Property(x => x.Status).HasMaxLength(20);
            e.Property(x => x.StoragePath).HasMaxLength(260);
            e.Property(x => x.ContentType).HasMaxLength(80);
            e.Property(x => x.ReceiptSha256).HasMaxLength(64);
            e.Property(x => x.Gateway).HasMaxLength(40);
            e.Property(x => x.GatewayRef).HasMaxLength(120);
            e.Property(x => x.GatewayTraceNo).HasMaxLength(80);
            e.Property(x => x.RawResultHash).HasMaxLength(64);
            e.HasIndex(x => x.ReceiptSha256)
                .IsUnique()
                .HasFilter("\"Status\" = 'succeeded' AND \"ReceiptSha256\" IS NOT NULL");
            e.HasIndex(x => x.GatewayRef).IsUnique().HasFilter("\"GatewayRef\" IS NOT NULL");
            e.HasIndex(x => new { x.OrderId, x.CreatedAt });
            e.HasOne<SmsOrder>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<SmsOutboundMessage>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.MessageKey).HasMaxLength(40);
            e.Property(x => x.Mobile).HasMaxLength(11);
            e.Property(x => x.TokensJson).HasMaxLength(4000);
            e.Property(x => x.ExtraJson).HasMaxLength(2000);
            e.Property(x => x.Status).HasMaxLength(20);
            e.Property(x => x.LastError).HasMaxLength(80);
            e.Property(x => x.ProviderMessageId).HasMaxLength(80);
            e.Property(x => x.IdempotencyKey).HasMaxLength(120);
            e.HasIndex(x => new { x.Status, x.NextAttemptAt, x.CreatedAt });
            e.HasIndex(x => new { x.TenantId, x.Status, x.CreatedAt });
            e.HasIndex(x => new { x.TenantId, x.IdempotencyKey })
                .IsUnique()
                .HasFilter("\"DeletedAt\" IS NULL AND \"Status\" <> 'cancelled'");
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<User>(e =>
        {
            e.Property(x => x.Mobile).HasMaxLength(11);
            e.HasIndex(x => x.Mobile).IsUnique();
            e.Property(x => x.DisplayName).HasMaxLength(80);
            e.Property(x => x.Username).HasMaxLength(40);
            e.HasIndex(x => x.Username).IsUnique().HasFilter("\"Username\" IS NOT NULL");
            e.Property(x => x.PasswordHash).HasMaxLength(200);
        });

        b.Entity<Membership>(e =>
        {
            e.HasIndex(x => new { x.TenantId, x.UserId }).IsUnique();
            e.HasIndex(x => x.UserId);
            e.Property(x => x.Role).HasMaxLength(20);
            e.Property(x => x.DisplayName).HasMaxLength(80);
            e.Property(x => x.PayModel).HasMaxLength(20);
            e.Property(x => x.CommissionPercent).HasPrecision(5, 2);
            e.Property(x => x.CommissionType).HasMaxLength(20).HasDefaultValue("none");
            e.Property(x => x.CommissionBase).HasMaxLength(30).HasDefaultValue("case_total");
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<OtpChallenge>(e =>
        {
            e.Property(x => x.Mobile).HasMaxLength(11);
            e.Property(x => x.CodeHash).HasMaxLength(64);
            e.Property(x => x.RequestIp).HasMaxLength(45);
            e.HasIndex(x => new { x.Mobile, x.CreatedAt });
            e.HasIndex(x => new { x.RequestIp, x.CreatedAt });
            e.Property(x => x.Version).IsRowVersion();
        });

        b.Entity<Plan>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(60);
            e.HasIndex(x => x.SortOrder);
        });
        b.Entity<License>(e =>
        {
            e.Property(x => x.Kind).HasMaxLength(16);
            e.Property(x => x.PlanName).HasMaxLength(80);
            e.Property(x => x.Note).HasMaxLength(500);
            e.Property(x => x.ReceiptPath).HasMaxLength(400);
            e.Property(x => x.Features).HasDefaultValueSql("'{core,media_survey}'::text[]");
            e.Property(x => x.GrantAllCurrentAndFutureFeatures).HasDefaultValue(false);
            e.HasIndex(x => new { x.TenantId, x.EndsAt });
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId);
            e.HasOne<Plan>().WithMany().HasForeignKey(x => x.PlanId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<LicensePackage>().WithMany().HasForeignKey(x => x.PackageId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<LicenseProduct>(e =>
        {
            e.Property(x => x.Code).HasMaxLength(40);
            e.Property(x => x.NameFa).HasMaxLength(80);
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => x.SortOrder);
        });
        b.Entity<LicensePackage>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(80);
            e.Property(x => x.ProductKey).HasMaxLength(80);
            e.HasIndex(x => new { x.ProductKey, x.Months }).IsUnique().HasFilter("\"IsActiveForPurchase\"");
            e.HasIndex(x => x.SortOrder);
            e.HasMany(x => x.Products).WithOne(x => x.Package!).HasForeignKey(x => x.PackageId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<LicensePackageProduct>(e =>
        {
            e.HasKey(x => new { x.PackageId, x.ProductId });
            e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<LicenseComparisonRow>(e =>
        {
            e.Property(x => x.Title).HasMaxLength(80);
            e.Property(x => x.FreeValue).HasMaxLength(40);
            e.Property(x => x.CoreValue).HasMaxLength(40);
            e.Property(x => x.FullValue).HasMaxLength(40);
            e.HasIndex(x => x.SortOrder);
        });
        b.Entity<LicenseOrder>(e =>
        {
            e.Property(x => x.Kind).HasMaxLength(20);
            e.Property(x => x.PackageName).HasMaxLength(80);
            e.Property(x => x.Status).HasMaxLength(16);
            e.Property(x => x.ReceiptPath).HasMaxLength(300);
            e.Property(x => x.ContentType).HasMaxLength(40);
            e.Property(x => x.ReceiptSha256).HasMaxLength(64);
            e.Property(x => x.RejectReason).HasMaxLength(500);
            e.Property(x => x.AffectedLicenseIds).HasMaxLength(2000);
            e.Property(x => x.FestivalDiscountRials).HasDefaultValue(0);
            e.HasIndex(x => x.TenantId).IsUnique().HasFilter("\"Status\" = 'pending'");
            e.HasIndex(x => x.ReceiptSha256)
                .IsUnique()
                .HasFilter("\"ReceiptSha256\" IS NOT NULL AND \"Status\" IN ('pending', 'approved')");
            e.HasIndex(x => x.CreatedAt);
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<LicensePackage>().WithMany().HasForeignKey(x => x.PackageId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<License>().WithMany().HasForeignKey(x => x.LicenseId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<FestivalSettings>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.CardTitle).HasMaxLength(120);
            e.Property(x => x.CardBody).HasMaxLength(400);
            e.Property(x => x.ExcludedProductCodes).HasDefaultValueSql("'{}'::text[]");
        });
        b.Entity<PlatformSettings>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.SupportPhone).HasMaxLength(20);
            e.Property(x => x.BankCardNumber).HasMaxLength(24);
            e.Property(x => x.BankCardHolderName).HasMaxLength(80);
            e.Property(x => x.SignupDigestMinutes).HasDefaultValue(30);
        });
        b.Entity<PlatformSmsText>(e =>
        {
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(64);
            e.Property(x => x.Text).HasMaxLength(400);
        });
        b.Entity<Tenant>().Property(x => x.IsActive).HasDefaultValue(true);
        b.Entity<Organization>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(120);
            e.Property(x => x.IsActive).HasDefaultValue(true);
        });
        b.Entity<Tenant>().HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Tenant>().HasIndex(x => x.OrganizationId);
        b.Entity<Tenant>().Property(x => x.BusinessType).HasMaxLength(32).HasDefaultValue(BusinessTypes.MotorcycleRepair);
        b.Entity<Tenant>().Property(x => x.PrimaryIntake).HasMaxLength(16).HasDefaultValue(PrimaryIntakes.Auto);
        b.Entity<Tenant>().Property(x => x.OtherActivityText).HasMaxLength(80);
        b.Entity<Tenant>().Property(x => x.VehicleKinds).HasDefaultValueSql("'{car,suv,van,pickup,motorcycle}'::text[]");
        b.Entity<Tenant>().Property(x => x.OfferedServiceKeys);
        b.Entity<BusinessTypeRequest>(e =>
        {
            e.Property(x => x.FromType).HasMaxLength(32);
            e.Property(x => x.ToType).HasMaxLength(32);
            e.Property(x => x.Note).HasMaxLength(200);
            e.Property(x => x.OtherActivityText).HasMaxLength(80);
            e.Property(x => x.Status).HasMaxLength(16);
            e.Property(x => x.DecisionNote).HasMaxLength(200);
            e.HasIndex(x => x.TenantId);
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.TenantId)
                .IsUnique()
                .HasFilter($"\"Status\" = '{BusinessTypeRequestStatuses.Pending}'");
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Cascade);
        });
        foreach (var flag in new[] { nameof(Tenant.SmsOnOpened), nameof(Tenant.SmsOnReady), nameof(Tenant.SmsOnDelivered),
                     nameof(Tenant.TrackShowStages), nameof(Tenant.TrackShowItems), nameof(Tenant.TrackShowAmounts) })
            b.Entity<Tenant>().Property<bool>(flag).HasDefaultValue(true);
        b.Entity<Tenant>().Property(x => x.DeactivatedReason).HasMaxLength(300);
        b.Entity<Tenant>().Property(x => x.SurveySendOn).HasDefaultValue(true);
        b.Entity<CaseAttachment>().Property(x => x.Purpose).HasMaxLength(16).HasDefaultValue(AttachmentPurposes.Photo);
        b.Entity<Tenant>().Property(x => x.SurveyDelayMinutes).HasDefaultValue(30);
        b.Entity<Tenant>().Property(x => x.SurveyAlertBelow).HasDefaultValue(3);
        b.Entity<Tenant>().Property(x => x.ExcludeFromStats).HasDefaultValue(false);
        b.Entity<Tenant>().Property(x => x.UtmSource).HasMaxLength(80);
        b.Entity<Tenant>().Property(x => x.UtmMedium).HasMaxLength(80);
        b.Entity<Tenant>().Property(x => x.UtmCampaign).HasMaxLength(120);
        b.Entity<Tenant>().Property(x => x.ReferrerHost).HasMaxLength(200);
        b.Entity<Tenant>().Property(x => x.AcquisitionSource).HasMaxLength(32);
        b.Entity<Tenant>().Property(x => x.AcquisitionOther).HasMaxLength(80);
        b.Entity<Tenant>().HasIndex(x => x.ExcludeFromStats);
        b.Entity<Tenant>().HasIndex(x => x.AcquisitionSource);
        b.Entity<Tenant>().HasIndex(x => x.FoundingAt);
        b.Entity<Tenant>().Property(x => x.FestivalExcludedProductCodes).HasDefaultValueSql("'{}'::text[]");
        b.Entity<Tenant>().Property(x => x.FestivalDiscountUnlimited).HasDefaultValue(false);

        // Shared starter catalog (platform admin). Seeded once; after that the admin panel edits it.
        b.Entity<StandardItem>(e =>
        {
            e.Property(x => x.Kind).HasMaxLength(20);
            e.Property(x => x.Title).HasMaxLength(120);
            e.Property(x => x.Category).HasMaxLength(40);
            e.Property(x => x.Brand).HasMaxLength(40);
            e.HasIndex(x => x.SortOrder);
            e.HasData(StandardCatalogSeed.Items);
        });
        b.Entity<ServicePackage>(e =>
        {
            e.Property(x => x.Title).HasMaxLength(80);
            e.Property(x => x.Description).HasMaxLength(200);
            e.HasData(StandardCatalogSeed.Packages);
        });
        b.Entity<ServicePackageLine>(e =>
        {
            e.Property(x => x.Quantity).HasPrecision(10, 2);
            e.HasIndex(x => new { x.PackageId, x.SortOrder });
            e.HasOne<ServicePackage>().WithMany().HasForeignKey(x => x.PackageId);
            e.HasOne<StandardItem>().WithMany().HasForeignKey(x => x.StandardItemId).OnDelete(DeleteBehavior.Restrict);
            e.HasData(StandardCatalogSeed.Lines);
        });
        b.Entity<CatalogItem>().HasIndex(x => new { x.TenantId, x.StandardItemId }).IsUnique().HasFilter("\"StandardItemId\" IS NOT NULL");
        b.Entity<CatalogItem>().HasOne<StandardItem>().WithMany().HasForeignKey(x => x.StandardItemId).OnDelete(DeleteBehavior.Restrict);

        b.Entity<SurveyQuestion>(e =>
        {
            e.Property(x => x.Text).HasMaxLength(200);
            e.HasIndex(x => new { x.TenantId, x.SortOrder });
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId);
            // The three questions every business starts with (the admin edits them in the admin panel).
            var seeded = new DateTimeOffset(2026, 10, 10, 0, 0, 0, TimeSpan.Zero);
            e.HasData(
                new SurveyQuestion { Id = new Guid("0199c9a0-0000-7000-8000-000000000001"), Text = "از کیفیت کاری که روی وسیله‌تان انجام شد چقدر راضی هستید؟", SortOrder = 1, CreatedAt = seeded, UpdatedAt = seeded },
                new SurveyQuestion { Id = new Guid("0199c9a0-0000-7000-8000-000000000002"), Text = "از برخورد و پاسخ‌گویی کارکنان چقدر راضی هستید؟", SortOrder = 2, CreatedAt = seeded, UpdatedAt = seeded },
                new SurveyQuestion { Id = new Guid("0199c9a0-0000-7000-8000-000000000003"), Text = "از زمان تحویل و شفافیت هزینه‌ها چقدر راضی هستید؟", SortOrder = 3, CreatedAt = seeded, UpdatedAt = seeded });
        });

        b.Entity<SurveyInvite>(e =>
        {
            e.HasIndex(x => x.CaseId).IsUnique();
            // The sender looks only at unsent, open invites.
            e.HasIndex(x => x.DueAt).HasFilter("\"SentAt\" IS NULL AND \"CancelledAt\" IS NULL AND \"AnsweredAt\" IS NULL");
            e.HasIndex(x => new { x.TenantId, x.AnsweredAt });
            e.Property(x => x.LastError).HasMaxLength(200);
            e.Property(x => x.Comment).HasMaxLength(500);
            e.Property(x => x.FollowUpNote).HasMaxLength(300);
            e.Property(x => x.Score).HasPrecision(3, 2);
            e.HasOne<Case>().WithMany().HasForeignKey(x => x.CaseId);
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<SurveyAnswer>(e =>
        {
            e.HasIndex(x => new { x.InviteId, x.QuestionId }).IsUnique();
            e.Property(x => x.QuestionText).HasMaxLength(200);
            e.HasOne<SurveyInvite>().WithMany().HasForeignKey(x => x.InviteId);
            e.HasOne<SurveyQuestion>().WithMany().HasForeignKey(x => x.QuestionId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Notification>(e =>
        {
            e.Property(x => x.Type).HasMaxLength(40);
            e.Property(x => x.Title).HasMaxLength(200);
            e.Property(x => x.Body).HasMaxLength(300);
            e.HasIndex(x => new { x.TenantId, x.CreatedAt });
        });

        b.Entity<NotificationRecipient>(e =>
        {
            e.HasKey(x => new { x.NotificationId, x.MembershipId });
            e.HasIndex(x => new { x.MembershipId, x.ReadAt });
            e.HasOne<Notification>().WithMany().HasForeignKey(x => x.NotificationId);
            e.HasOne<Membership>().WithMany().HasForeignKey(x => x.MembershipId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<RefreshToken>(e =>
        {
            e.Property(x => x.TokenHash).HasMaxLength(64);
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.FamilyId);
            e.Property(x => x.RevokedReason).HasMaxLength(40);
            e.Property(x => x.Version).IsRowVersion();
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<AuditEvent>(e =>
        {
            e.Property(x => x.Type).HasMaxLength(60);
            e.Property(x => x.Ip).HasMaxLength(45);
            e.Property(x => x.Detail).HasMaxLength(1000);
            e.HasIndex(x => new { x.TenantId, x.OccurredAt });
        });

        b.Entity<Customer>(e =>
        {
            e.Property(x => x.Mobile).HasMaxLength(11);
            e.Property(x => x.FullName).HasMaxLength(120);
            e.Property(x => x.Notes).HasMaxLength(2000);
            e.Property(x => x.AcquisitionSource).HasMaxLength(CustomerSourceOptions.MaxLength);
            e.HasIndex(x => new { x.TenantId, x.Mobile }).IsUnique().HasFilter("\"DeletedAt\" IS NULL");
            e.HasIndex(x => new { x.TenantId, x.CreatedAt });
            e.HasMany(x => x.Assets).WithOne().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<CustomerSourceChange>(e =>
        {
            e.Property(x => x.From).HasMaxLength(CustomerSourceOptions.MaxLength);
            e.Property(x => x.To).HasMaxLength(CustomerSourceOptions.MaxLength);
            e.HasIndex(x => new { x.TenantId, x.CustomerId, x.At });
        });
        b.Entity<StaffDocument>(e =>
        {
            e.Property(x => x.Kind).HasMaxLength(20);
            e.Property(x => x.Serial).HasMaxLength(40);
            e.Property(x => x.HandedTo).HasMaxLength(80);
            e.Property(x => x.ReturnedTo).HasMaxLength(80);
            e.Property(x => x.Note).HasMaxLength(500);
            e.Property(x => x.StoragePath).HasMaxLength(200);
            e.Property(x => x.ContentType).HasMaxLength(40);
            e.HasIndex(x => new { x.TenantId, x.MembershipId });
        });
        b.Entity<StaffDocumentEvent>(e =>
        {
            e.Property(x => x.Type).HasMaxLength(20);
            e.Property(x => x.Detail).HasMaxLength(500);
            e.HasIndex(x => new { x.TenantId, x.DocumentId, x.At });
        });

        b.Entity<Asset>(e =>
        {
            e.Property(x => x.Kind).HasMaxLength(40);
            e.Property(x => x.Title).HasMaxLength(120);
            e.Property(x => x.Identifier).HasMaxLength(60);
            e.HasIndex(x => new { x.TenantId, x.CustomerId });
            e.HasIndex(x => new { x.TenantId, x.Identifier });
        });

        b.Entity<Workflow>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(80);
            e.Property(x => x.SourceTemplateKey).HasMaxLength(60);
            e.HasIndex(x => x.TenantId);
            e.HasMany(x => x.Stages).WithOne().HasForeignKey(x => x.WorkflowId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Transitions).WithOne().HasForeignKey(x => x.WorkflowId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Stage>(e =>
        {
            e.Property(x => x.Key).HasMaxLength(40);
            e.Property(x => x.Name).HasMaxLength(60);
            e.Property(x => x.Category).HasMaxLength(20);
            e.Property(x => x.Color).HasMaxLength(20);
            e.HasIndex(x => new { x.WorkflowId, x.Key }).IsUnique();
        });

        b.Entity<Transition>(e =>
        {
            e.Property(x => x.Label).HasMaxLength(60);
            e.Property(x => x.RequiredPermission).HasMaxLength(40);
            e.Property(x => x.UnlessStageKey).HasMaxLength(40);
            e.HasIndex(x => new { x.WorkflowId, x.FromStageId });
            e.HasOne<Stage>().WithMany().HasForeignKey(x => x.FromStageId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Stage>().WithMany().HasForeignKey(x => x.ToStageId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Case>(e =>
        {
            e.HasIndex(x => new { x.TenantId, x.Number }).IsUnique();
            e.Property(x => x.TrackingCode).HasMaxLength(16);
            e.HasIndex(x => x.TrackingCode).IsUnique().HasFilter("\"TrackingCode\" IS NOT NULL");
            e.HasIndex(x => new { x.TenantId, x.StageId });
            e.HasIndex(x => new { x.TenantId, x.FirstDeliveredAt });
            e.HasIndex(x => new { x.TenantId, x.AssigneeId });
            e.HasIndex(x => new { x.TenantId, x.CustomerId });
            e.HasIndex(x => new { x.TenantId, x.AssetId });
            e.Property(x => x.Request).HasMaxLength(2000);
            e.Property(x => x.Flow).HasMaxLength(16).HasDefaultValue(CaseFlows.Full);
            e.Property(x => x.IdempotencyKey).HasMaxLength(64);
            e.HasIndex(x => new { x.TenantId, x.IdempotencyKey })
                .IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL AND \"DeletedAt\" IS NULL");
            e.Property(x => x.Diagnosis).HasMaxLength(4000);
            e.Property(x => x.CustodyStatus).HasMaxLength(20);
            e.Property(x => x.BodyStatus).HasMaxLength(20);
            e.Property(x => x.WaitReason).HasMaxLength(30);
            e.Property(x => x.BodyNotes).HasMaxLength(500);
            e.Property(x => x.Relation).HasMaxLength(20);
            e.Property(x => x.ReturnReason).HasMaxLength(500);
            e.Property(x => x.Version).IsRowVersion();
            e.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Asset>().WithMany().HasForeignKey(x => x.AssetId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Stage>().WithMany().HasForeignKey(x => x.StageId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Workflow>().WithMany().HasForeignKey(x => x.WorkflowId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Membership>().WithMany().HasForeignKey(x => x.AssigneeId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Case>().WithMany().HasForeignKey(x => x.ParentCaseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<CaseEvent>(e =>
        {
            e.Property(x => x.Type).HasMaxLength(60);
            e.HasIndex(x => new { x.TenantId, x.CaseId, x.Id });
            e.HasOne<Case>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<CaseItem>(e =>
        {
            e.Property(x => x.Kind).HasMaxLength(20);
            e.Property(x => x.Title).HasMaxLength(120);
            e.Property(x => x.Quantity).HasPrecision(10, 2);
            e.Property(x => x.Supplier).HasMaxLength(20);
            e.Property(x => x.Status).HasMaxLength(20);
            e.Ignore(x => x.Billable);
            e.Ignore(x => x.LineTotalRials);
            e.Ignore(x => x.LineCostRials);
            e.Ignore(x => x.AppliedDiscountRials);
            e.Ignore(x => x.IsPendingForProfit);
            e.Ignore(x => x.ExpectedTotalRials);
            e.Ignore(x => x.ExpectedCostRials);
            e.Ignore(x => x.ExpectedProfitRials);
            e.HasIndex(x => new { x.TenantId, x.CaseId });
            e.HasIndex(x => new { x.TenantId, x.PerformedBy });
            e.HasIndex(x => new { x.TenantId, x.UsedAt });
            e.HasOne<Case>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Membership>().WithMany().HasForeignKey(x => x.PerformedBy).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.CompensationExcessMode).HasMaxLength(20);
            e.HasOne<CatalogItem>().WithMany().HasForeignKey(x => x.CatalogItemId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<CustomerDamageReport>().WithMany().HasForeignKey(x => x.CustomerDamageId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<ShopLossReport>().WithMany().HasForeignKey(x => x.CompensationShopLossId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<CaseService>().WithMany().HasForeignKey(x => x.CaseServiceId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<CaseService>(e =>
        {
            e.Property(x => x.Title).HasMaxLength(120);
            e.Property(x => x.CatalogKey).HasMaxLength(40);
            e.Property(x => x.WorkflowTemplateKey).HasMaxLength(60);
            e.Property(x => x.Description).HasMaxLength(2000);
            e.Property(x => x.Status).HasMaxLength(30);
            e.Property(x => x.Version).IsRowVersion();
            e.HasIndex(x => new { x.TenantId, x.CaseId });
            e.HasIndex(x => new { x.CaseId, x.SortOrder });
            e.HasIndex(x => new { x.TenantId, x.CatalogKey });
            e.HasOne<Case>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<MembershipWorkTypePay>(e =>
        {
            e.Property(x => x.CatalogKey).HasMaxLength(40);
            e.Property(x => x.CommissionType).HasMaxLength(20).HasDefaultValue(CommissionTypes.None);
            e.Property(x => x.CommissionBase).HasMaxLength(30).HasDefaultValue(CommissionBases.CaseTotal);
            e.Property(x => x.CommissionPercent).HasPrecision(5, 2);
            e.HasIndex(x => new { x.TenantId, x.MembershipId, x.CatalogKey }).IsUnique();
            e.HasOne<Membership>().WithMany().HasForeignKey(x => x.MembershipId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<CaseServiceAssignment>(e =>
        {
            e.HasIndex(x => new { x.TenantId, x.CaseServiceId });
            e.HasIndex(x => new { x.TenantId, x.MembershipId });
            e.HasIndex(x => new { x.CaseServiceId, x.MembershipId })
                .IsUnique()
                .HasFilter("\"UnassignedAt\" IS NULL");
            e.HasOne<CaseService>().WithMany().HasForeignKey(x => x.CaseServiceId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Membership>().WithMany().HasForeignKey(x => x.MembershipId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<CaseServicePerformer>(e =>
        {
            e.Property(x => x.WorkNote).HasMaxLength(500);
            e.Property(x => x.VoidReason).HasMaxLength(500);
            e.Property(x => x.CommissionType).HasMaxLength(20).HasDefaultValue(CommissionTypes.None);
            e.Property(x => x.CommissionBase).HasMaxLength(30).HasDefaultValue(CommissionBases.CaseTotal);
            e.Property(x => x.CommissionPercent).HasPrecision(5, 2);
            e.HasIndex(x => new { x.TenantId, x.CaseServiceId });
            e.HasIndex(x => new { x.CaseServiceId, x.MembershipId })
                .IsUnique()
                .HasFilter("\"VoidedAt\" IS NULL");
            e.HasOne<CaseService>().WithMany().HasForeignKey(x => x.CaseServiceId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Membership>().WithMany().HasForeignKey(x => x.MembershipId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<CaseServiceWageGrant>(e =>
        {
            e.Property(x => x.CommissionType).HasMaxLength(20);
            e.Property(x => x.CommissionBase).HasMaxLength(30);
            e.Property(x => x.CommissionPercent).HasPrecision(5, 2);
            e.HasIndex(x => x.CaseServicePerformerId).IsUnique();
            e.HasIndex(x => new { x.TenantId, x.MembershipId, x.GrantedAt });
            e.HasIndex(x => new { x.TenantId, x.CaseId });
            e.HasOne<Case>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<CaseService>().WithMany().HasForeignKey(x => x.CaseServiceId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<CaseServicePerformer>().WithMany().HasForeignKey(x => x.CaseServicePerformerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Membership>().WithMany().HasForeignKey(x => x.MembershipId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<CaseServiceEvent>(e =>
        {
            e.Property(x => x.Type).HasMaxLength(60);
            e.HasIndex(x => new { x.TenantId, x.CaseServiceId, x.Id });
            e.HasIndex(x => new { x.TenantId, x.CaseId, x.Id });
            e.HasOne<CaseService>().WithMany().HasForeignKey(x => x.CaseServiceId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Case>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<CustomerDamageReport>(e =>
        {
            e.Property(x => x.InternalNote).HasMaxLength(500);
            e.Property(x => x.VoidReason).HasMaxLength(500);
            e.HasIndex(x => new { x.TenantId, x.CaseId });
            e.HasOne<Case>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<ShopLossReport>(e =>
        {
            e.Property(x => x.InternalNote).HasMaxLength(500);
            e.HasIndex(x => new { x.TenantId, x.CaseId });
            e.HasIndex(x => new { x.TenantId, x.CaseServiceId });
            e.HasIndex(x => new { x.TenantId, x.CreatedAt });
            e.HasOne<Case>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<CaseService>().WithMany().HasForeignKey(x => x.CaseServiceId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Membership>().WithMany().HasForeignKey(x => x.ResponsibleUserId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Payment>(e =>
        {
            e.Property(x => x.Method).HasMaxLength(20);
            e.Property(x => x.Note).HasMaxLength(300);
            e.Property(x => x.VoidReason).HasMaxLength(200);
            e.Property(x => x.IdempotencyKey).HasMaxLength(64);
            e.HasIndex(x => new { x.TenantId, x.CaseId });
            e.HasIndex(x => new { x.TenantId, x.PaidAt });
            // One active payment per client key; voided rows keep the key so history is readable but do not block reuse.
            e.HasIndex(x => new { x.TenantId, x.IdempotencyKey })
                .IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL AND \"DeletedAt\" IS NULL");
            e.HasOne<Case>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<CaseAttachment>(e =>
        {
            e.Property(x => x.StageKey).HasMaxLength(40);
            e.Property(x => x.ContentType).HasMaxLength(40);
            e.Property(x => x.StoragePath).HasMaxLength(200);
            e.Property(x => x.Caption).HasMaxLength(200);
            e.Property(x => x.ProcessingStatus).HasMaxLength(16);
            e.HasIndex(x => new { x.TenantId, x.CaseId });
            e.HasIndex(x => new { x.TenantId, x.DamageReportId });
            e.HasIndex(x => new { x.ProcessingStatus, x.ProcessingUpdatedAt })
                .HasFilter("\"ProcessingStatus\" IN ('processing', 'failed')");
            e.HasOne<Case>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<CustomerDamageReport>().WithMany().HasForeignKey(x => x.DamageReportId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<CatalogPriceLog>(e =>
        {
            e.Property(x => x.Source).HasMaxLength(12);
            e.Property(x => x.Quantity).HasPrecision(12, 3);
            e.HasIndex(x => new { x.CatalogItemId, x.RecordedAt });
            e.HasOne<CatalogItem>().WithMany().HasForeignKey(x => x.CatalogItemId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<CatalogItem>(e =>
        {
            e.Property(x => x.Kind).HasMaxLength(20);
            e.Property(x => x.Title).HasMaxLength(120);
            e.Property(x => x.Brand).HasMaxLength(40);
            e.HasIndex(x => new { x.TenantId, x.Kind, x.Title });
        });

        b.Entity<Case>().Property(x => x.MotorType).HasMaxLength(20);

        b.Entity<Tenant>().Property(x => x.TrackShowPhone).HasDefaultValue(true);
        foreach (var f in new[] { nameof(Tenant.InstagramId), nameof(Tenant.MapNeshanUrl), nameof(Tenant.MapGoogleUrl), nameof(Tenant.MapWazeUrl), nameof(Tenant.MapBaladUrl), nameof(Tenant.WebsiteUrl) })
            b.Entity<Tenant>().Property<string?>(f).HasMaxLength(f == nameof(Tenant.InstagramId) ? 60 : 300);
        b.Entity<Tenant>().Property(t => t.LogoPath).HasMaxLength(200);
        b.Entity<Payment>().HasIndex(x => x.TerminalId);
        b.Entity<PaymentTerminal>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(60);
            e.Property(x => x.Bank).HasMaxLength(60);
        });
        b.Entity<BankCard>(e =>
        {
            e.Property(x => x.CardNumber).HasMaxLength(16);
            e.Property(x => x.HolderName).HasMaxLength(80);
            e.Property(x => x.Bank).HasMaxLength(60);
            e.Property(x => x.Sheba).HasMaxLength(26);
            e.Property(x => x.ShowShebaOnTracking).HasDefaultValue(false);
        });
        b.Entity<CustomerReceipt>(e =>
        {
            e.Property(x => x.Status).HasMaxLength(12);
            e.Property(x => x.ReviewNote).HasMaxLength(200);
            e.HasIndex(x => new { x.CaseId, x.Status });
            // One payment per approved receipt — DB safety net if two approves race past the status check.
            e.HasIndex(x => x.PaymentId)
                .IsUnique()
                .HasFilter("\"PaymentId\" IS NOT NULL");
        });
        b.Entity<PushSubscription>(e =>
        {
            e.Property(x => x.Endpoint).HasMaxLength(600);
            e.Property(x => x.P256dh).HasMaxLength(200);
            e.Property(x => x.Auth).HasMaxLength(100);
            e.HasIndex(x => x.Endpoint).IsUnique();
            e.HasIndex(x => x.UserId);
        });

        b.Entity<IntakeOption>(e =>
        {
            e.Property(x => x.Kind).HasMaxLength(20);
            e.Property(x => x.Group).HasMaxLength(40);
            e.Property(x => x.Title).HasMaxLength(80);
            e.HasIndex(x => new { x.TenantId, x.Kind, x.SortOrder });
        });

        b.Entity<ChecklistTemplateItem>(e =>
        {
            e.Property(x => x.MotorType).HasMaxLength(20);
            e.Property(x => x.Group).HasMaxLength(40);
            e.Property(x => x.Title).HasMaxLength(80);
            e.HasIndex(x => new { x.TenantId, x.MotorType, x.SortOrder });
        });

        b.Entity<RequestTypeChecklistBinding>(e =>
        {
            e.Property(x => x.RequestTypeKey).HasMaxLength(40);
            e.Property(x => x.Source).HasMaxLength(40);
            e.HasIndex(x => new { x.TenantId, x.RequestTypeKey }).IsUnique();
        });

        b.Entity<CaseChecklistItem>(e =>
        {
            e.Property(x => x.Group).HasMaxLength(40);
            e.Property(x => x.Title).HasMaxLength(80);
            e.Property(x => x.Note).HasMaxLength(200);
            e.HasIndex(x => new { x.TenantId, x.CaseId, x.SortOrder });
            e.HasOne<Case>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<CaseFinding>(e =>
        {
            e.Property(x => x.Source).HasMaxLength(20);
            e.Property(x => x.Title).HasMaxLength(120);
            e.Property(x => x.Note).HasMaxLength(300);
            e.Property(x => x.MotorType).HasMaxLength(20);
            e.HasIndex(x => new { x.TenantId, x.CaseId });
            e.HasIndex(x => new { x.TenantId, x.CreatedAt });
            e.HasOne<Case>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<CaseCommissionGrant>(e =>
        {
            e.Property(x => x.CommissionType).HasMaxLength(20);
            e.Property(x => x.CommissionBase).HasMaxLength(30);
            e.Property(x => x.CommissionPercent).HasPrecision(5, 2);
            e.HasIndex(x => x.CaseId).IsUnique();
            e.HasIndex(x => new { x.TenantId, x.MembershipId, x.GrantedAt });
            e.HasOne<Case>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Membership>().WithMany().HasForeignKey(x => x.MembershipId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<StaffBonus>(e =>
        {
            e.Property(x => x.Title).HasMaxLength(200);
            e.Property(x => x.VoidReason).HasMaxLength(500);
            e.Property(x => x.Kind).HasMaxLength(20).HasDefaultValue(StaffBonusKinds.Manual);
            e.HasIndex(x => new { x.TenantId, x.MembershipId, x.JalaliYear, x.JalaliMonth });
            e.HasIndex(x => new { x.TenantId, x.CaseId }).HasFilter("\"CaseId\" IS NOT NULL");
            e.HasOne<Membership>().WithMany().HasForeignKey(x => x.MembershipId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Case>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<StaffDeduction>(e =>
        {
            e.Property(x => x.Category).HasMaxLength(32);
            e.Property(x => x.Reason).HasMaxLength(500);
            e.Property(x => x.VoidReason).HasMaxLength(500);
            e.HasIndex(x => new { x.TenantId, x.MembershipId, x.JalaliYear, x.JalaliMonth });
            e.HasOne<Membership>().WithMany().HasForeignKey(x => x.MembershipId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<ShopLossReport>().WithMany().HasForeignKey(x => x.ShopLossId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<StaffPayAuditLog>(e =>
        {
            e.Property(x => x.EntityType).HasMaxLength(20);
            e.Property(x => x.Action).HasMaxLength(20);
            e.Property(x => x.Reason).HasMaxLength(500);
            e.Property(x => x.BeforeJson).HasColumnType("text");
            e.Property(x => x.AfterJson).HasColumnType("text");
            e.HasIndex(x => new { x.TenantId, x.At });
            e.HasIndex(x => new { x.EntityType, x.EntityId });
        });
        b.Entity<StaffPaySettlement>(e =>
        {
            e.HasIndex(x => new { x.TenantId, x.MembershipId, x.JalaliYear, x.JalaliMonth }).IsUnique();
            e.HasOne<Membership>().WithMany().HasForeignKey(x => x.MembershipId).OnDelete(DeleteBehavior.Restrict);
        });

        ApplyTenantFilters(b);
        b.Entity<Membership>().HasQueryFilter(SupportFilter, m => !m.IsSupport);
    }

    /// <summary>
    /// Every ITenantOwned entity only ever returns rows of the current tenant.
    /// With no tenant selected the filter matches nothing. Bypassing it needs an explicit IgnoreQueryFilters().
    /// </summary>
    private void ApplyTenantFilters(ModelBuilder b)
    {
        foreach (var entity in b.Model.GetEntityTypes().Where(t => typeof(ITenantOwned).IsAssignableFrom(t.ClrType)))
        {
            var p = Expression.Parameter(entity.ClrType, "e");
            var rowTenant = Expression.Convert(Expression.Property(p, nameof(ITenantOwned.TenantId)), typeof(Guid?));
            var current = Expression.Property(Expression.Constant(this), nameof(CurrentTenantId));
            var body = Expression.Equal(rowTenant, current);
            b.Entity(entity.ClrType).HasQueryFilter(TenantFilter, Expression.Lambda(body, p));
        }

        foreach (var entity in b.Model.GetEntityTypes().Where(t => typeof(ISoftDeletable).IsAssignableFrom(t.ClrType)))
        {
            var p = Expression.Parameter(entity.ClrType, "e");
            var deletedAt = Expression.Property(p, nameof(ISoftDeletable.DeletedAt));
            var body = Expression.Equal(deletedAt, Expression.Constant(null, typeof(DateTimeOffset?)));
            b.Entity(entity.ClrType).HasQueryFilter(SoftDeleteFilter, Expression.Lambda(body, p));
        }
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        GuardTenantWrites();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken ct = default)
    {
        GuardTenantWrites();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);
    }

    /// <summary>
    /// New tenant rows get the current tenant; any write that touches another tenant's row is refused,
    /// even if a query bypassed the filter.
    /// </summary>
    private void GuardTenantWrites()
    {
        foreach (var entry in ChangeTracker.Entries<ITenantOwned>())
        {
            if (entry.State is EntityState.Unchanged or EntityState.Detached) continue;

            var current = CurrentTenantId
                ?? throw new TenantViolationException($"Write to {entry.Metadata.ClrType.Name} without a tenant.");

            if (entry.State == EntityState.Added && entry.Entity.TenantId == Guid.Empty)
                entry.Entity.TenantId = current;

            if (entry.Entity.TenantId != current)
                throw new TenantViolationException($"Write to {entry.Metadata.ClrType.Name} of another tenant.");

            if (entry.State == EntityState.Modified && entry.Property(nameof(ITenantOwned.TenantId)).IsModified)
                throw new TenantViolationException("TenantId cannot change.");
        }
    }
}
