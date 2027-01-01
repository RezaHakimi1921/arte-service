using System.Security.Cryptography;
using System.Text;
using Arte.Api.Options;
using Arte.Api.Security;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Identity;
using Arte.Core.Tenancy;
using Arte.Core.Workflows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Arte.Api.Tenants;

public static class TenantEndpoints
{
    public sealed record CreateTenant(
        string? Name, string? Phone, string? InviteCode, string? OwnerName, string? BusinessType = null, string? OtherActivityText = null,
        string[]? ServiceKeys = null,
        string? UtmSource = null, string? UtmMedium = null, string? UtmCampaign = null, string? ReferrerHost = null,
        string? AcquisitionSource = null, string? AcquisitionOther = null);
    public sealed record TypeRequestInput(string? ToType, string? Note, string? OtherActivityText = null);
    public sealed record BusinessSettings(string? Name, string? Phone, string? Address, bool? RequireAssigneeOnIntake,
        bool? RequireCustomerApproval, bool? RequireFinalReview, string? BusinessType = null, string[]? VehicleKinds = null,
        bool? CustomerSmsEnabled = null, bool? SmsOnOpened = null, bool? SmsOnReady = null, bool? SmsOnDelivered = null,
        bool? TrackShowStages = null, bool? TrackShowItems = null, bool? TrackShowAmounts = null, bool? PhotosVisibleByDefault = null,
        bool? SurveySendOn = null, int? SurveyDelayMinutes = null, int? SurveyAlertBelow = null, bool? RequireTransferReceipt = null,
        bool? RequirePaymentBeforeWork = null, bool? CarChecklistEnabled = null, bool? ChecklistsEnabled = null, bool? TrackShowPhone = null, string? InstagramId = null, string? MapNeshanUrl = null,
        string? MapGoogleUrl = null, string? MapWazeUrl = null, string? MapBaladUrl = null, string? WebsiteUrl = null, bool? SmsOnWaitingPart = null, bool? SmsToMasterOnFinished = null,
        string[]? OfferedServiceKeys = null, string? PrimaryIntake = null);

    /// <summary>Rejects obvious URL / long-digit patterns in a user-supplied shop name (SMS phishing).</summary>
    internal static bool ShopNameLooksLikePhishing(string name)
    {
        if (name.Contains("http://", StringComparison.OrdinalIgnoreCase)
            || name.Contains("https://", StringComparison.OrdinalIgnoreCase)
            || name.Contains("www.", StringComparison.OrdinalIgnoreCase))
            return true;
        var lower = name.ToLowerInvariant();
        if (lower.Contains(".com") || lower.Contains(".ir") || lower.Contains(".net"))
            return true;
        var run = 0;
        foreach (var c in name)
        {
            if (c is (>= '0' and <= '9') or (>= '\u06f0' and <= '\u06f9') or (>= '\u0660' and <= '\u0669'))
            {
                if (++run >= 8) return true;
            }
            else run = 0;
        }
        return false;
    }

    /// <summary>An https link on the app's own domain (or a subdomain), up to 300 characters: it is shown to customers, so nothing else is accepted.</summary>
    internal static bool ValidMapUrl(string url, string[] hosts) =>
        url.Length <= 300 && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
        && hosts.Any(h => u.Host.Equals(h, StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));

    /// <summary>Host-only (artepersia.com) or http(s) URL; normalized to https when saved.</summary>
    internal static bool ValidWebsiteUrl(string url)
    {
        if (!TryNormalizeWebsiteUrl(url, out var normalized)) return false;
        return normalized!.Length <= 300;
    }

    internal static bool TryNormalizeWebsiteUrl(string url, out string? normalized)
    {
        normalized = null;
        var raw = url.Trim();
        if (raw.Length == 0 || raw.Length > 300) return false;
        if (!raw.Contains("://", StringComparison.Ordinal))
            raw = "https://" + raw.TrimStart('/');
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var u) || string.IsNullOrEmpty(u.Host) || !u.Host.Contains('.'))
            return false;
        if (u.Scheme is not ("http" or "https")) return false;
        var builder = new UriBuilder(u) { Scheme = Uri.UriSchemeHttps, Port = -1 };
        normalized = builder.Uri.AbsoluteUri.TrimEnd('/');
        return normalized.Length <= 300;
    }

    /// <summary>The logo file for a stored relative path, or 404 when none is set or the file is missing.</summary>
    internal static IResult LogoFile(string? relative, IConfiguration config, IHostEnvironment env)
    {
        if (string.IsNullOrEmpty(relative)) return Results.NotFound();
        var root = Arte.Api.Cases.AttachmentEndpoints.Root(config, env);
        var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, relative));
        if (!full.StartsWith(rootWithSeparator, StringComparison.Ordinal) || !File.Exists(full)) return Results.NotFound();
        var type = Path.GetExtension(full).ToLowerInvariant() switch { ".png" => "image/png", ".webp" => "image/webp", _ => "image/jpeg" };
        return Results.File(full, type);
    }

    public static void MapTenants(this IEndpointRouteBuilder app)
    {
        // Platform catalog for signup / settings (keys are stable; not tenant-owned).
        app.MapGet("/api/v1/service-catalog", () => Results.Ok(ServiceCatalog.CatalogDto()))
            .RequireAuthorization();

        app.MapGet("/api/v1/me", async (RequestUser me, ArteDbContext db, IConfiguration config, IClock clock, CancellationToken ct) =>
        {
            var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == me.RequiredUserId, ct);
            var m = me.Membership;
            var tenant = m is null ? null : await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == m.TenantId, ct);
            return Results.Ok(new
            {
                user.Id,
                user.Mobile,
                DisplayName = m?.DisplayName ?? user.DisplayName,
                user.IsPlatformAdmin,
                // More than one branch: the app opens on the branches dashboard.
                BranchCount = await db.Memberships.IgnoreQueryFilters([ArteDbContext.TenantFilter]).CountAsync(x => x.UserId == user.Id && x.IsActive, ct),
                OpenMode = config.GetValue("Auth:OpenMode", false),
                Business = m is null || tenant is null ? null : new
                {
                    m.TenantId,
                    tenant.Name,
                    Brand = await (from t in db.Tenants where t.Id == m.TenantId
                                   join o in db.Organizations on t.OrganizationId equals o.Id
                                   select o.Name).FirstOrDefaultAsync(ct),
                    tenant.RequireAssigneeOnIntake,
                    tenant.CarChecklistEnabled,
                    tenant.ChecklistsEnabled,
                    tenant.PrimaryIntake,
                    tenant.BusinessType,
                    tenant.OtherActivityText,
                    tenant.VehicleKinds,
                    OfferedServiceKeys = tenant.OfferedServiceKeys,
                    ServiceProfile = ServiceCatalog.ProfileDto(tenant.OfferedServiceKeys),
                    m.Role,
                    Permissions = m.Role == Roles.Owner ? [.. Permissions.All] : m.Permissions,
                    tenant.IsActive,
                    // Arte support access: the app shows a banner.
                    Support = m.IsSupport,
                    tenant.SurveyEnabled,
                    License = await Arte.Api.Licensing.LicenseService.StatusAsync(db, m.TenantId, clock.UtcNow, ct),
                    TourDone = await db.Memberships.IgnoreQueryFilters([ArteDbContext.SupportFilter]).Where(x => x.Id == m.Id).Select(x => x.TourDoneAt != null).SingleAsync(ct),
                    // No current vehicle sample when VehicleKinds is empty (experimental-only profile) — even if an old IsSample row lingered.
                    SampleCaseId = tenant.VehicleKinds is { Length: > 0 }
                        ? await db.Cases.Where(c => c.IsSample).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct)
                        : null,
                },
            });
        }).RequireAuthorization();

        app.MapGet("/api/v1/settings/business", async (RequestUser me, ArteDbContext db, CancellationToken ct) =>
        {
            var t = await db.Tenants.AsNoTracking().Where(x => x.Id == me.RequiredMembership.TenantId).SingleAsync(ct);
            return Results.Ok(new
            {
                t.Name, t.Phone, t.Address, t.RequireAssigneeOnIntake, t.PrimaryIntake, t.RequireCustomerApproval, t.RequireFinalReview,
                t.BusinessType, t.OtherActivityText, t.VehicleKinds, t.OfferedServiceKeys, ServiceProfile = ServiceCatalog.ProfileDto(t.OfferedServiceKeys),
                PendingTypeRequest = await db.BusinessTypeRequests.AsNoTracking()
                    .Where(r => r.TenantId == t.Id && r.Status == BusinessTypeRequestStatuses.Pending)
                    .Select(r => new { r.Id, r.FromType, r.ToType, r.Note, r.CreatedAt })
                    .FirstOrDefaultAsync(ct),
                AllowedDomainKeys = BusinessTypes.DomainKeysFor(t.BusinessType),
                t.CustomerSmsEnabled, t.SmsOnOpened, t.SmsOnReady, t.SmsOnDelivered,
                t.TrackShowStages, t.TrackShowItems, t.TrackShowAmounts, t.PhotosVisibleByDefault,
                t.SurveyEnabled, t.SurveySendOn, t.SurveyDelayMinutes, t.SurveyAlertBelow, t.RequireTransferReceipt, t.RequirePaymentBeforeWork,
                t.CarChecklistEnabled, t.ChecklistsEnabled, t.TrackShowPhone, t.InstagramId, t.MapNeshanUrl, t.MapGoogleUrl, t.MapWazeUrl, t.MapBaladUrl, t.WebsiteUrl, t.SmsOnWaitingPart, t.SmsToMasterOnFinished, HasLogo = t.LogoPath != null,
            });
        }).RequirePermission(Permissions.SettingsManage);

        // The shop's logo: one small image, replaced or removed (the old file stays on disk, only the link is cleared).
        app.MapPost("/api/v1/settings/business/logo", async (HttpRequest request, RequestUser me, ArteDbContext db, Audit audit,
            IConfiguration config, IHostEnvironment env, CancellationToken ct) =>
        {
            if (!request.HasFormContentType) return Results.Problem(statusCode: 400, title: "فایلی ارسال نشده است.");
            var file = (await request.ReadFormAsync(ct)).Files.GetFile("file");
            if (file is null || file.Length == 0) return Results.Problem(statusCode: 400, title: "فایلی ارسال نشده است.");
            if (file.Length > 1_000_000) return Results.Problem(statusCode: 400, title: "حجم لوگو حداکثر ۱ مگابایت است.");
            await using var buffer = new MemoryStream();
            await file.CopyToAsync(buffer, ct);
            var bytes = buffer.ToArray();
            if (Arte.Api.Cases.AttachmentEndpoints.Sniff(bytes) is not { } kind)
                return Results.Problem(statusCode: 400, title: "لوگو باید عکس JPG، PNG یا WebP باشد.");
            var tenantId = me.RequiredMembership.TenantId;
            var relative = Path.Combine(tenantId.ToString("N"), $"logo-{Guid.CreateVersion7():N}.{kind.Ext}");
            var full = Path.Combine(Arte.Api.Cases.AttachmentEndpoints.Root(config, env), relative);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllBytesAsync(full, bytes, ct);
            var t = await db.Tenants.SingleAsync(x => x.Id == tenantId, ct);
            t.LogoPath = relative.Replace('\\', '/');
            audit.Record("settings.logo_changed", t.Id, me.RequiredUserId);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.SettingsManage);

        app.MapDelete("/api/v1/settings/business/logo", async (RequestUser me, ArteDbContext db, Audit audit, CancellationToken ct) =>
        {
            var t = await db.Tenants.SingleAsync(x => x.Id == me.RequiredMembership.TenantId, ct);
            t.LogoPath = null;
            audit.Record("settings.logo_removed", t.Id, me.RequiredUserId);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.SettingsManage);

        app.MapGet("/api/v1/settings/business/logo", async (RequestUser me, ArteDbContext db, IConfiguration config, IHostEnvironment env, CancellationToken ct) =>
        {
            var path = await db.Tenants.AsNoTracking().Where(t => t.Id == me.RequiredMembership.TenantId).Select(t => t.LogoPath).SingleAsync(ct);
            return LogoFile(path, config, env);
        }).RequireAuthorization();

        app.MapPut("/api/v1/settings/business", async (BusinessSettings req, RequestUser me, ArteDbContext db, Audit audit, IClock clock, CancellationToken ct) =>
        {
            // Business type: owner uses POST .../type-request; direct change is admin-only (doc 62 §4.5).
            if (req.BusinessType is not null)
                return Results.Problem(statusCode: 403, title: "برای تغییر نوع کسب‌وکار از «درخواست تغییر» استفاده کنید.");
            if (req.VehicleKinds is not null)
                return Results.Problem(statusCode: 403, title: "وسایل قابل پذیرش از روی خدمات ارائه‌شده تنظیم می‌شود.");
            var errors = new Dictionary<string, string[]>();
            if (req.Name is not null && (string.IsNullOrWhiteSpace(req.Name) || req.Name.Length > 120)) errors["name"] = ["نام ۱ تا ۱۲۰ حرف."];
            if (req.Phone is { Length: > 20 }) errors["phone"] = ["حداکثر ۲۰ کاراکتر."];
            if (req.Address is { Length: > 300 }) errors["address"] = ["حداکثر ۳۰۰ حرف."];
            IReadOnlyList<string>? offered = null;
            var experimentalRemoved = false;
            if (req.OfferedServiceKeys is not null)
            {
                var stripped = ServiceCatalog.StripExperimental(req.OfferedServiceKeys, out experimentalRemoved);
                offered = ServiceCatalog.NormalizeKeys(stripped, out var offeredErr);
                if (offeredErr is not null) errors["offeredServiceKeys"] = [offeredErr];
            }
            if (req.SurveyDelayMinutes is < Arte.Core.Surveys.SurveyRules.MinDelayMinutes or > Arte.Core.Surveys.SurveyRules.MaxDelayMinutes)
                errors["surveyDelayMinutes"] = ["زمان ارسال بین ۵ دقیقه تا ۷۲ ساعت بعد از تحویل."];
            if (req.SurveyAlertBelow is < Arte.Core.Surveys.SurveyRules.MinAlertBelow or > Arte.Core.Surveys.SurveyRules.MaxAlertBelow)
                errors["surveyAlertBelow"] = ["حد رضایت پایین بین ۲ تا ۵ ستاره."];
            if (req.InstagramId is { } ig && ig.Trim().TrimStart('@') is var igName && igName.Length > 0
                && (igName.Length > 30 || !System.Text.RegularExpressions.Regex.IsMatch(igName, @"^[A-Za-z0-9._]+$")))
                errors["instagramId"] = ["آیدی اینستاگرام فقط حرف انگلیسی، عدد، نقطه و _ دارد."];
            foreach (var (field, url, hosts) in new (string, string?, string[])[]
            {
                ("mapNeshanUrl", req.MapNeshanUrl, ["neshan.org", "nshn.ir"]), ("mapGoogleUrl", req.MapGoogleUrl, ["google.com", "goo.gl", "maps.app.goo.gl", "g.co"]),
                ("mapWazeUrl", req.MapWazeUrl, ["waze.com"]), ("mapBaladUrl", req.MapBaladUrl, ["balad.ir"]),
            })
                if (!string.IsNullOrWhiteSpace(url) && !ValidMapUrl(url.Trim(), hosts)) errors[field] = ["لینک معتبر (https) از همین برنامه وارد کنید."];
            string? websiteNormalized = null;
            if (req.WebsiteUrl is { } web && !string.IsNullOrWhiteSpace(web))
            {
                if (!TryNormalizeWebsiteUrl(web, out websiteNormalized))
                    errors["websiteUrl"] = ["آدرس سایت معتبر نیست (مثلاً artepersia.com)."];
            }
            var primaryIntake = req.PrimaryIntake?.Trim();
            if (req.PrimaryIntake is not null && (primaryIntake is null || !PrimaryIntakes.All.Contains(primaryIntake)))
                errors["primaryIntake"] = ["انتخاب دکمهٔ اصلی پذیرش نامعتبر است."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var t = await db.Tenants.SingleAsync(x => x.Id == me.RequiredMembership.TenantId, ct);
            if (offered is not null)
            {
                if (ServiceCatalog.ValidateKeysForBusinessType(t.BusinessType, offered) is { } typeErr)
                {
                    errors["offeredServiceKeys"] = [typeErr];
                    return Results.ValidationProblem(errors);
                }
            }
            if (req.Name is not null) t.Name = req.Name.Trim();
            if (req.Phone is not null) t.Phone = string.IsNullOrWhiteSpace(req.Phone) ? null : req.Phone.Trim();
            if (req.Address is not null) t.Address = string.IsNullOrWhiteSpace(req.Address) ? null : req.Address.Trim();
            if (req.RequireAssigneeOnIntake is { } r) t.RequireAssigneeOnIntake = r;
            if (primaryIntake is not null) t.PrimaryIntake = primaryIntake;
            if (req.RequireCustomerApproval is { } ca) t.RequireCustomerApproval = ca;
            if (req.RequireFinalReview is { } fr) t.RequireFinalReview = fr;
            if (offered is not null)
            {
                var previousKeys = t.OfferedServiceKeys ?? [];
                var keysChanged = previousKeys.Length != offered.Count
                    || !previousKeys.ToHashSet(StringComparer.Ordinal).SetEquals(offered);
                ApplyOfferedServices(t, offered);
                // ARTE-20: any real change to offered services retires the intro sample (soft delete) so a later
                // EnsureSample rebuilds Asset.Kind + RequestedServices from the current profile — not only when
                // VehicleKinds becomes empty (car↔moto / same-kind service edits otherwise left a stale sample live).
                if (keysChanged)
                    await Arte.Api.Onboarding.OnboardingEndpoints.SoftDeleteSamplesAsync(db, me.RequiredUserId, clock, ct);
            }
            if (req.CustomerSmsEnabled is { } sms) t.CustomerSmsEnabled = sms;
            if (req.SmsOnOpened is { } so) t.SmsOnOpened = so;
            if (req.SmsOnReady is { } sr) t.SmsOnReady = sr;
            if (req.SmsOnDelivered is { } sd) t.SmsOnDelivered = sd;
            if (req.TrackShowStages is { } ts) t.TrackShowStages = ts;
            if (req.TrackShowItems is { } ti) t.TrackShowItems = ti;
            if (req.TrackShowAmounts is { } ta) t.TrackShowAmounts = ta;
            if (req.PhotosVisibleByDefault is { } pv) t.PhotosVisibleByDefault = pv;
            // The survey add-on itself (SurveyEnabled) is switched by the platform admin only.
            if (req.SurveySendOn is { } ss) t.SurveySendOn = ss;
            if (req.SurveyDelayMinutes is { } sdm) t.SurveyDelayMinutes = sdm;
            if (req.SurveyAlertBelow is { } sab) t.SurveyAlertBelow = sab;
            if (req.RequireTransferReceipt is { } rr) t.RequireTransferReceipt = rr;
            if (req.RequirePaymentBeforeWork is { } rpw) t.RequirePaymentBeforeWork = rpw;
            if (req.ChecklistsEnabled is { } che) t.ChecklistsEnabled = che;
            if (req.CarChecklistEnabled is { } cce)
            {
                t.CarChecklistEnabled = cce;
                if (cce)
                    await Arte.Api.Workshop.WorkshopEndpoints.EnsureTemplateDefaultsAsync(db, Arte.Core.Workshop.MotorTypes.Car, clock.UtcNow, ct);
            }
            if (req.TrackShowPhone is { } tsp) t.TrackShowPhone = tsp;
            if (req.InstagramId is not null) t.InstagramId = string.IsNullOrWhiteSpace(req.InstagramId) ? null : req.InstagramId.Trim().TrimStart('@');
            if (req.MapNeshanUrl is not null) t.MapNeshanUrl = string.IsNullOrWhiteSpace(req.MapNeshanUrl) ? null : req.MapNeshanUrl.Trim();
            if (req.MapGoogleUrl is not null) t.MapGoogleUrl = string.IsNullOrWhiteSpace(req.MapGoogleUrl) ? null : req.MapGoogleUrl.Trim();
            if (req.MapWazeUrl is not null) t.MapWazeUrl = string.IsNullOrWhiteSpace(req.MapWazeUrl) ? null : req.MapWazeUrl.Trim();
            if (req.MapBaladUrl is not null) t.MapBaladUrl = string.IsNullOrWhiteSpace(req.MapBaladUrl) ? null : req.MapBaladUrl.Trim();
            if (req.WebsiteUrl is not null)
                t.WebsiteUrl = string.IsNullOrWhiteSpace(req.WebsiteUrl) ? null : websiteNormalized;
            if (req.SmsOnWaitingPart is { } swp) t.SmsOnWaitingPart = swp;
            if (req.SmsToMasterOnFinished is { } smf) t.SmsToMasterOnFinished = smf;
            audit.Record("settings.business_updated", t.Id, me.RequiredUserId);
            await db.SaveChangesAsync(ct);
            // Optional workflow steps follow the settings.
            await WorkflowUpgrader.UpgradeTenantAsync(db, t, ct);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new
            {
                t.Name, t.Phone, t.Address, t.RequireAssigneeOnIntake, t.PrimaryIntake, t.RequireCustomerApproval, t.RequireFinalReview,
                t.BusinessType, t.OtherActivityText, t.VehicleKinds, t.OfferedServiceKeys, ServiceProfile = ServiceCatalog.ProfileDto(t.OfferedServiceKeys),
                AllowedDomainKeys = BusinessTypes.DomainKeysFor(t.BusinessType),
                Notice = experimentalRemoved ? "خدمات حوزه‌های آزمایشی از فهرست حذف شدند." : null,
                t.CustomerSmsEnabled, t.SmsOnOpened, t.SmsOnReady, t.SmsOnDelivered,
                t.TrackShowStages, t.TrackShowItems, t.TrackShowAmounts, t.PhotosVisibleByDefault,
                    t.SurveyEnabled, t.SurveySendOn, t.SurveyDelayMinutes, t.SurveyAlertBelow, t.RequireTransferReceipt, t.RequirePaymentBeforeWork,
                    t.CarChecklistEnabled, t.ChecklistsEnabled, t.TrackShowPhone, t.InstagramId, t.MapNeshanUrl, t.MapGoogleUrl, t.MapWazeUrl, t.MapBaladUrl, t.WebsiteUrl, t.SmsOnWaitingPart, t.SmsToMasterOnFinished,
            });
        }).RequirePermission(Permissions.SettingsManage);

        app.MapPost("/api/v1/settings/business/type-request", async (TypeRequestInput req, RequestUser me, ArteDbContext db,
            Audit audit, IClock clock, CancellationToken ct) =>
        {
            var tenantId = me.RequiredMembership.TenantId;
            var toType = req.ToType?.Trim() ?? "";
            if (!BusinessTypes.IsValid(toType))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["toType"] = ["نوع کسب‌وکار نامعتبر است."] });
            var note = req.Note?.Trim() ?? "";
            if (note.Length > BusinessTypeService.RequestNoteMax)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["note"] = [$"توضیح حداکثر {BusinessTypeService.RequestNoteMax} حرف."] });
            if (BusinessTypeService.ValidateOtherActivity(toType, req.OtherActivityText, out var otherText) is { } otherErr)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["otherActivityText"] = [otherErr] });

            var t = await db.Tenants.SingleAsync(x => x.Id == tenantId, ct);
            if (t.BusinessType == toType && (toType != BusinessTypes.Other || t.OtherActivityText == otherText))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["toType"] = ["نوع انتخاب‌شده با نوع فعلی یکی است."] });

            var pending = await db.BusinessTypeRequests.AnyAsync(r => r.TenantId == tenantId && r.Status == BusinessTypeRequestStatuses.Pending, ct);
            if (pending)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["toType"] = ["یک درخواست در انتظار تأیید آرته دارید."] });

            var row = new BusinessTypeRequest
            {
                TenantId = tenantId,
                FromType = t.BusinessType,
                ToType = toType,
                Note = string.IsNullOrEmpty(note) ? null : note,
                OtherActivityText = otherText,
                Status = BusinessTypeRequestStatuses.Pending,
                CreatedAt = clock.UtcNow,
                CreatedBy = me.RequiredUserId,
            };
            db.BusinessTypeRequests.Add(row);
            audit.Record("business_type.request_created", tenantId, me.RequiredUserId, $"{t.BusinessType}→{toType}");
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/v1/settings/business/type-request", new { row.Id, row.FromType, row.ToType, row.Note, row.Status, row.CreatedAt });
        }).RequirePermission(Permissions.SettingsManage);

        app.MapDelete("/api/v1/settings/business/type-request", async (RequestUser me, ArteDbContext db, Audit audit, IClock clock, CancellationToken ct) =>
        {
            var tenantId = me.RequiredMembership.TenantId;
            var row = await db.BusinessTypeRequests
                .Where(r => r.TenantId == tenantId && r.Status == BusinessTypeRequestStatuses.Pending)
                .SingleOrDefaultAsync(ct);
            if (row is null) return Results.NotFound();
            // No hard delete (doc 62 §4.4): cancel keeps the row as rejected.
            row.Status = BusinessTypeRequestStatuses.Rejected;
            row.DecidedAt = clock.UtcNow;
            row.DecidedBy = me.RequiredUserId;
            row.DecisionNote = "لغو توسط مالک شعبه";
            audit.Record("business_type.request_cancelled", tenantId, me.RequiredUserId, row.Id.ToString());
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.SettingsManage);

        app.MapPost("/api/v1/tenants", async (CreateTenant req, RequestUser me, IServiceScopeFactory scopes,
            IOptions<SignupOptions> signup, ArteDbContext db, CancellationToken ct) =>
        {
            if (signup.Value.RequireInviteCode && !InviteCodeMatches(signup.Value.InviteCode, req.InviteCode))
                return Results.Problem(statusCode: 403, title: "کد دعوت معتبر نیست.");

            var errors = new Dictionary<string, string[]>();
            var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == me.RequiredUserId, ct);
            var ownerName = req.OwnerName?.Trim();
            if (string.IsNullOrEmpty(ownerName)) ownerName = user.DisplayName;
            if (string.IsNullOrEmpty(ownerName) || ownerName.Length < 2) errors["ownerName"] = ["نام و نام خانوادگی را بنویسید."];
            else if (ownerName.Length > 80) errors["ownerName"] = ["نام حداکثر ۸۰ حرف."];

            var offered = ServiceCatalog.NormalizeKeys(req.ServiceKeys, out var offeredErr);
            if (offeredErr is not null) errors["serviceKeys"] = [offeredErr];
            else if (offered is null) errors["serviceKeys"] = ["دست‌کم یک خدمت را انتخاب کنید."];

            var businessType = req.BusinessType?.Trim();
            if (string.IsNullOrEmpty(businessType))
                errors["businessType"] = ["نوع کسب‌وکار را انتخاب کنید."];
            else if (!BusinessTypes.IsValid(businessType))
                errors["businessType"] = ["نوع کسب‌وکار نامعتبر است."];
            else if (offered is not null && ServiceCatalog.ValidateKeysForBusinessType(businessType, offered) is { } typeKeyErr)
                errors["serviceKeys"] = [typeKeyErr];

            string? otherActivity = null;
            if (businessType is not null && BusinessTypes.IsValid(businessType)
                && BusinessTypeService.ValidateOtherActivity(businessType, req.OtherActivityText, out otherActivity) is { } otherErr)
                errors["otherActivityText"] = [otherErr];

            // The business name is optional at sign-up; it can be changed later in Settings.
            var name = req.Name?.Trim();
            if (!string.IsNullOrEmpty(name) && ShopNameLooksLikePhishing(name))
                errors["name"] = ["نام کسب‌وکار نباید لینک یا آدرس اینترنتی باشد."];
            // Empty → named from the offered-service domains + owner's family name; editable in Settings.
            if (string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(ownerName) && offered is not null)
                name = $"{ServiceCatalog.DefaultShopPrefix(offered)} {ownerName.Split(' ', StringSplitOptions.RemoveEmptyEntries)[^1]}";
            else if (string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(ownerName))
                name = $"{BusinessTypes.TitlesFa.GetValueOrDefault(businessType ?? "", "تعمیرگاه")} {ownerName.Split(' ', StringSplitOptions.RemoveEmptyEntries)[^1]}";
            if (string.IsNullOrEmpty(name) || name.Length > 120) errors["name"] = ["نام کسب‌وکار حداکثر ۱۲۰ حرف."];
            string? phone = null;
            if (!string.IsNullOrWhiteSpace(req.Phone))
            {
                phone = req.Phone.Trim();
                if (phone.Length > 20 || !phone.All(c => char.IsAsciiDigit(c) || c is '-' or ' ' or '+'))
                    errors["phone"] = ["شماره تلفن معتبر نیست."];
            }
            if (!SignupChannel.TryNormalizeAcquisition(req.AcquisitionSource, req.AcquisitionOther,
                    out var acquisitionSource, out var acquisitionOther, out var acquisitionError))
                errors["acquisitionSource"] = [acquisitionError!];

            if (errors.Count > 0) return Results.ValidationProblem(errors);
            // No phone given: the owner's mobile is the business phone (shown to customers; editable in Settings).
            phone ??= user.Mobile;

            // Sign-up makes the first business only; further branches are created by Arte (admin panel).
            if (await db.Memberships.IgnoreQueryFilters().AnyAsync(m => m.UserId == me.RequiredUserId && m.IsActive && !m.IsSupport, ct))
                return Results.Problem(statusCode: 403, title: "ساخت شعبه‌ی جدید با پشتیبانی آرته است.");

            var tenant = await ProvisionAsync(scopes, me.RequiredUserId, name!, phone, ownerName, ct,
                businessType!, organizationId: null, offeredServiceKeys: offered!.ToArray(),
                signupAlert: true, excludeFromStats: false,
                utmSource: SignupChannel.Clip(req.UtmSource, 80),
                utmMedium: SignupChannel.Clip(req.UtmMedium, 80),
                utmCampaign: SignupChannel.Clip(req.UtmCampaign, 120),
                referrerHost: SignupChannel.ReferrerHost(req.ReferrerHost),
                acquisitionSource: acquisitionSource,
                acquisitionOther: acquisitionOther,
                otherActivityText: otherActivity);

            var festivalRow = tenant.FoundingAt is null
                ? null
                : await db.FestivalSettings.AsNoTracking().Where(s => s.Id == 1)
                    .Select(s => new { s.Capacity, s.DiscountMonths }).FirstOrDefaultAsync(ct);
            return Results.Created($"/api/v1/tenants/{tenant.Id}", new
            {
                tenant.Id, tenant.Name,
                TrialCaseLimit = Arte.Core.Licensing.LicensePolicy.TrialCaseLimit,
                SignupSmsCreditParts = Arte.Core.Licensing.LicensePolicy.SignupSmsCreditParts,
                Founding = tenant.FoundingAt is not null,
                FoundingEndsAt = tenant.FoundingAt is { } at && tenant.FestivalFreeMonths is int freeMonths
                    ? at.AddMonths(freeMonths) : (DateTimeOffset?)null,
                tenant.FestivalFreeMonths,
                tenant.FestivalDiscountPercent,
                tenant.FestivalDiscountUntil,
                tenant.FestivalDiscountUnlimited,
                FoundingCapacity = festivalRow?.Capacity,
                FoundingDiscountMonths = tenant.FestivalDiscountUnlimited ? null : festivalRow?.DiscountMonths,
            });
        }).RequireAuthorization().RequireRateLimiting("auth");
    }

    internal static void ApplyOfferedServices(Tenant t, IReadOnlyList<string> keys)
    {
        t.OfferedServiceKeys = keys.ToArray();
        // Empty VehicleKinds when only experimental/profile keys — never invent motorcycle (doc 40).
        // BusinessType is chosen by the owner (doc 62); do not re-derive it from services.
        t.VehicleKinds = ServiceCatalog.VehicleKindsFor(keys);
    }

    /// <summary>Creates a business with the motorcycle workflow and makes the user its owner.</summary>
    /// <param name="excludeFromStats">
    /// Self sign-up is in platform stats (<c>false</c>). Admin-made and open-mode branches stay out (<c>true</c>).
    /// </param>
    public static async Task<Tenant> ProvisionAsync(IServiceScopeFactory scopes, Guid ownerUserId, string name,
        string? phone, string? ownerName, CancellationToken ct, string businessType = BusinessTypes.MotorcycleRepair,
        Guid? organizationId = null, string[]? offeredServiceKeys = null, bool signupAlert = false,
        bool excludeFromStats = true,
        string? utmSource = null, string? utmMedium = null, string? utmCampaign = null, string? referrerHost = null,
        string? acquisitionSource = null, string? acquisitionOther = null, string? otherActivityText = null)
    {
        // A fresh scope so the new tenant becomes the tenant of this unit of work only.
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var clock = sp.GetRequiredService<IClock>();
        var db = sp.GetRequiredService<ArteDbContext>();
        var tenant = new Tenant
        {
            Name = name, Phone = phone, Vertical = WorkflowTemplates.MotorcycleRepair, CreatedAt = clock.UtcNow,
            BusinessType = businessType, VehicleKinds = BusinessTypes.DefaultVehicleKinds(businessType),
            OtherActivityText = businessType == BusinessTypes.Other ? otherActivityText : null,
            OrganizationId = organizationId,
            // The free 14-day licence includes the customer survey; the platform admin can still switch it.
            SurveyEnabled = true,
            ExcludeFromStats = excludeFromStats,
            UtmSource = utmSource,
            UtmMedium = utmMedium,
            UtmCampaign = utmCampaign,
            ReferrerHost = referrerHost,
            AcquisitionSource = acquisitionSource,
            AcquisitionOther = acquisitionOther,
        };
        if (offeredServiceKeys is { Length: > 0 })
            ApplyOfferedServices(tenant, offeredServiceKeys);
        sp.GetRequiredService<TenantContext>().Set(tenant.Id);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.Tenants.Add(tenant);
        // Self sign-up may take a festival slot. Admin-made branches stay on the trial (excludeFromStats).
        Arte.Core.Licensing.License? festivalGift = null;
        if (!excludeFromStats)
            festivalGift = await Arte.Api.Licensing.FestivalService.TryClaimAsync(db, tenant, ownerUserId, clock.UtcNow, ct);
        // The intro tour opens by itself only for a person's very first business (their sign-up). Every later
        // membership starts as «tour done»; the tour stays available from Settings → راهنمای برنامه.
        var firstEver = !await db.Memberships.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AnyAsync(m => m.UserId == ownerUserId, ct);
        var owner = new Membership
        {
            TourDoneAt = firstEver ? null : clock.UtcNow,
            TenantId = tenant.Id,
            UserId = ownerUserId,
            Role = Roles.Owner,
            DisplayName = string.IsNullOrEmpty(ownerName) ? null : ownerName,
            Permissions = Roles.DefaultPermissions(Roles.Owner),
            CreatedAt = clock.UtcNow,
            EmploymentStartedOn = Jalali.ToTehranDate(clock.UtcNow),
            SurveyNotify = true,
        };
        db.Memberships.Add(owner);
        db.Licenses.Add(festivalGift ?? Arte.Api.Licensing.LicenseService.Trial(tenant.Id, clock.UtcNow));
        db.Workflows.Add(WorkflowTemplates.Instantiate(WorkflowTemplates.MotorcycleRepair, tenant.Id, tenant));
        await WorkflowUpgrader.EnsureQuickWorkflowAsync(db, tenant, ct);

        if (!string.IsNullOrEmpty(ownerName))
        {
            var user = await db.Users.SingleAsync(u => u.Id == ownerUserId, ct);
            // The user's own default name is set only once; a rename in one branch never rewrites another branch's name.
            user.DisplayName ??= ownerName;
        }
        sp.GetRequiredService<Audit>().Record("tenant.created", tenant.Id, ownerUserId, tenant.Name);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        // Starter SMS parts so trial cases can notify customers (fixed gift, not a toman conversion).
        // Integration tests fund wallets themselves and assert exact balances — skip the gift there.
        if (!sp.GetRequiredService<IHostEnvironment>().IsEnvironment("Testing"))
        {
            try
            {
                var wallet = sp.GetRequiredService<Arte.Api.Sms.SmsWalletService>();
                await wallet.CreditBranchAsync(tenant.Id, Arte.Core.Licensing.LicensePolicy.SignupSmsCreditParts, null,
                    "شارژ شروع ثبت‌نام", null, ct);
            }
            catch (Arte.Api.Sms.SmsWalletException ex)
            {
                sp.GetRequiredService<ILoggerFactory>().CreateLogger("TenantProvision")
                    .LogWarning(ex, "Could not grant signup SMS credit to {TenantId}: {Code}", tenant.Id, ex.Code);
            }
        }

        // Every new business starts with the sample case the intro tour walks through.
        if (sp.GetRequiredService<IConfiguration>().GetValue("Onboarding:SampleData", true))
            await Arte.Api.Onboarding.OnboardingEndpoints.EnsureSampleAsync(db, owner, clock, ct);

        // Doc 62 §3: no instant Arte-owner alert (digest job). Welcome to the owner when self sign-up.
        if (signupAlert)
        {
            var ownerMobile = await db.Users.AsNoTracking()
                .Where(u => u.Id == ownerUserId)
                .Select(u => u.Mobile)
                .SingleOrDefaultAsync(ct);
            if (!string.IsNullOrWhiteSpace(ownerMobile))
                await Arte.Api.Platform.SignupWelcome.TrySendAsync(sp, tenant, ownerName, ownerMobile, ct);
        }
        return tenant;
    }

    private static bool InviteCodeMatches(string expected, string? presented)
    {
        if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(presented)) return false;
        var a = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        var b = SHA256.HashData(Encoding.UTF8.GetBytes(presented.Trim()));
        return CryptographicOperations.FixedTimeEquals(a, b);
    }
}
