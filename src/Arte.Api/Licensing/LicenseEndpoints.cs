using Arte.Api.Cases;
using Arte.Api.Platform;
using Arte.Api.Security;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Identity;
using Arte.Core.Licensing;
using Arte.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Licensing;

/// <summary>
/// The branch's own view of its subscription (owner/managers) and the platform admin panel
/// (businesses, licences, plans). Admin endpoints work across businesses, so they bypass the tenant filter
/// by name only (<see cref="ArteDbContext.TenantFilter"/>); soft-delete filtering stays on.
/// </summary>
public static class LicenseEndpoints
{
    public sealed record GrantLicense(string? Kind, Guid? PlanId, Guid? PackageId, int? Months, int? Days, long? PriceRials, string? Note);
    public sealed record UpdateBusiness(bool? IsActive, string? Reason, bool? SurveyEnabled = null, string[]? VehicleKinds = null,
        bool? ExcludeFromStats = null);
    public sealed record PlanInput(string? Name, int? Months, long? PriceRials, bool? IsActive, int? SortOrder);

    public static void MapLicensing(this IEndpointRouteBuilder app)
    {
        // ───────── the branch's own subscription ─────────
        app.MapGet("/api/v1/license", async (RequestUser me, ArteDbContext db, IClock clock, IConfiguration config, CancellationToken ct) =>
        {
            var tenantId = me.RequiredMembership.TenantId;
            var status = await LicenseService.StatusAsync(db, tenantId, clock.UtcNow, ct);
            var history = await db.Licenses.AsNoTracking().Where(l => l.TenantId == tenantId).OrderByDescending(l => l.EndsAt)
                .Select(l => new
                {
                    l.Id, l.Kind, l.StartsAt, l.EndsAt,
                    Plan = l.PlanName ?? db.Plans.Where(p => p.Id == l.PlanId).Select(p => p.Name).FirstOrDefault(),
                })
                .Take(50).ToListAsync(ct);
            var plans = await db.Plans.AsNoTracking().Where(p => p.IsActive).OrderBy(p => p.SortOrder)
                .Select(p => new { p.Id, p.Name, p.Months, p.PriceRials }).ToListAsync(ct);
            // Panel: every package active for purchase (site flag is only for the marketing page).
            var packages = await db.LicensePackages.AsNoTracking()
                .Where(p => p.IsActiveForPurchase)
                .OrderBy(p => p.SortOrder).ThenBy(p => p.Months)
                .ToListAsync(ct);
            var comparison = await db.LicenseComparisonRows.AsNoTracking()
                .Where(r => r.IsActive)
                .OrderBy(r => r.SortOrder).ThenBy(r => r.Title)
                .Select(r => new { r.Id, r.Title, r.SortOrder, r.FreeValue, r.CoreValue, r.FullValue })
                .ToListAsync(ct);
            return Results.Ok(new
            {
                Status = status,
                History = history,
                Plans = plans,
                Packages = packages.Select(PublicPricingEndpoints.PackagePublic),
                Comparison = comparison,
                SupportPhone = PlatformSettingsService.ShownPhone(await PlatformSettingsService.EnsureAsync(db, config, ct), config),
            });
        }).RequirePermission(Permissions.SettingsManage);

        // ───────── platform admin panel ─────────
        var admin = app.MapGroup("/api/v1/admin").RequirePlatformAdmin();

        admin.MapGet("/businesses", async (string? q, string? acquisitionSource, bool? excludeFromStats,
            ArteDbContext db, IClock clock, RequestUser me, CancellationToken ct) =>
        {
            var now = clock.UtcNow;
            // Across businesses: only the tenant filter is bypassed (by name); soft delete stays on.
            var allMembers = db.Memberships.IgnoreQueryFilters([ArteDbContext.TenantFilter]);
            var allCases = db.Cases.IgnoreQueryFilters([ArteDbContext.TenantFilter]);
            var tenants = db.Tenants.AsNoTracking();
            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim();
                var byOwner = allMembers
                    .Where(m => m.User!.Mobile.Contains(term) || (m.DisplayName != null && m.DisplayName.Contains(term)))
                    .Select(m => m.TenantId);
                tenants = tenants.Where(t => t.Name.Contains(term) || (t.Phone != null && t.Phone.Contains(term)) || byOwner.Contains(t.Id));
            }
            if (!string.IsNullOrWhiteSpace(acquisitionSource))
            {
                var src = acquisitionSource.Trim();
                if (AcquisitionSources.All.Contains(src))
                    tenants = tenants.Where(t => t.AcquisitionSource == src);
            }
            if (excludeFromStats is { } excl)
                tenants = tenants.Where(t => t.ExcludeFromStats == excl);

            var rows = await tenants.OrderByDescending(t => t.IsActive).ThenByDescending(t => t.CreatedAt).Take(300).Select(t => new
            {
                t.Id, t.Name, t.Phone, t.CreatedAt, t.IsActive, t.FoundingAt,
                t.ExcludeFromStats, t.AcquisitionSource, t.AcquisitionOther, t.UtmSource, t.UtmMedium, t.UtmCampaign, t.ReferrerHost,
                SmsParts = db.SmsWallets.Where(w => w.TenantId == t.Id).Select(w => (long?)w.BalanceParts).FirstOrDefault() ?? 0L,
                Brand = db.Organizations.Where(o => o.Id == t.OrganizationId).Select(o => o.Name).FirstOrDefault(),
                // The admin is a member here (owner or staff): the panel offers «ورود به شعبه».
                Mine = allMembers.Any(m => m.TenantId == t.Id && m.UserId == me.UserId && m.IsActive),
                Owner = allMembers
                    .Where(m => m.TenantId == t.Id && m.Role == Roles.Owner).OrderBy(m => m.CreatedAt)
                    .Select(m => new { m.DisplayName, m.User!.Mobile }).FirstOrDefault(),
                Staff = allMembers.Count(m => m.TenantId == t.Id && m.IsActive),
                Cases = allCases.Count(c => c.TenantId == t.Id && !c.IsSample),
                LastCaseAt = allCases.Where(c => c.TenantId == t.Id && !c.IsSample)
                    .Max(c => (DateTimeOffset?)c.OpenedAt),
                LiveLicense = db.Licenses.Where(l => l.TenantId == t.Id
                        && (l.Kind == LicenseKinds.Paid || l.Kind == LicenseKinds.Gift)
                        && l.StartsAt <= now && now < l.EndsAt)
                    .OrderByDescending(l => l.EndsAt)
                    .Select(l => new { l.Kind, l.EndsAt }).FirstOrDefault(),
                Periods = db.Licenses.Where(l => l.TenantId == t.Id
                        && (l.Kind == LicenseKinds.Paid || l.Kind == LicenseKinds.Gift) && l.EndsAt > now)
                    .Select(l => new { l.StartsAt, l.EndsAt }).ToList(),
                HadPaid = db.Licenses.IgnoreQueryFilters(new[] { ArteDbContext.SoftDeleteFilter })
                    .Any(l => l.TenantId == t.Id && (l.Kind == LicenseKinds.Paid || l.Kind == LicenseKinds.Gift)),
                TrialLicense = db.Licenses.Where(l => l.TenantId == t.Id && l.Kind == LicenseKinds.Trial)
                    .OrderByDescending(l => l.EndsAt)
                    .Select(l => new { l.Kind, l.EndsAt }).FirstOrDefault(),
            }).ToListAsync(ct);

            var salePricePerPartRial = await db.SmsSettings.AsNoTracking()
                .Where(s => s.Id == 1).Select(s => s.SalePricePerPartRial).SingleAsync(ct);
            return Results.Ok(rows.Select(r =>
            {
                var used = r.Cases;
                var limit = LicensePolicy.TrialCaseLimit;
                var left = Math.Max(0, limit - used);
                var show = r.LiveLicense ?? (r.HadPaid ? null : r.TrialLicense);
                var onTrial = !r.HadPaid && r.LiveLicense is null && show?.Kind == LicenseKinds.Trial;
                var until = r.LiveLicense is null
                    ? (DateTimeOffset?)null
                    : LicensePolicy.CoveredUntil(r.LiveLicense.EndsAt, r.Periods.Select(p => (p.StartsAt, p.EndsAt)));
                var (state, days) = r.LiveLicense is not null
                    ? LicensePolicy.StateOf(until, now)
                    : r.HadPaid
                        ? (LicenseStates.Expired, 0)
                        : LicensePolicy.StateOf(show?.EndsAt, now);
                if (onTrial && state != LicenseStates.Expired)
                {
                    if (used >= limit) { state = LicenseStates.Expired; days = 0; }
                    else if (left <= 3) state = LicenseStates.Expiring;
                }
                var smsValueRial = r.SmsParts * salePricePerPartRial;
                return new
                {
                    r.Id, r.Name, r.Phone, r.CreatedAt, r.IsActive, r.Brand, r.Mine, r.Owner, r.Staff, r.Cases, r.LastCaseAt,
                    r.FoundingAt,
                    r.ExcludeFromStats, r.AcquisitionSource, r.AcquisitionOther, r.UtmSource, r.UtmMedium, r.UtmCampaign, r.ReferrerHost,
                    r.SmsParts, SmsValueRial = smsValueRial, SalePricePerPartRial = salePricePerPartRial,
                    License = new LicenseStatus(state, days, until ?? show?.EndsAt, r.LiveLicense?.Kind ?? (r.HadPaid ? LicenseKinds.Paid : show?.Kind), used, limit, left, onTrial),
                };
            }));
        });

        admin.MapGet("/businesses/{id:guid}", async (Guid id, ArteDbContext db, IClock clock, RequestUser me, CancellationToken ct) =>
        {
            var t = await db.Tenants.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (t is null) return Results.NotFound();
            var licenses = await db.Licenses.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter]).AsNoTracking()
                .Where(l => l.TenantId == id).OrderByDescending(l => l.CreatedAt)
                .Select(l => new
                {
                    l.Id, l.Kind, l.StartsAt, l.EndsAt, l.PriceRials, l.Note, l.CreatedAt, Revoked = l.DeletedAt != null,
                    Plan = l.PlanName ?? db.Plans.Where(p => p.Id == l.PlanId).Select(p => p.Name).FirstOrDefault(),
                })
                .ToListAsync(ct);
            var members = await db.Memberships.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
                .Where(m => m.TenantId == id).OrderBy(m => m.CreatedAt)
                .Select(m => new { m.Role, m.IsActive, m.DisplayName, m.User!.Mobile, m.User.LastLoginAt }).ToListAsync(ct);
            return Results.Ok(new
            {
                t.Id, t.Name, t.Phone, t.Address, t.CreatedAt, t.IsActive, t.DeactivatedReason, t.SurveyEnabled, t.BusinessType, t.OtherActivityText, t.VehicleKinds,
                t.ExcludeFromStats, t.AcquisitionSource, t.AcquisitionOther, t.UtmSource, t.UtmMedium, t.UtmCampaign, t.ReferrerHost,
                t.FoundingAt, t.FestivalFreeMonths, t.FestivalDiscountPercent, t.FestivalDiscountUntil, t.FestivalDiscountUnlimited,
                BrandId = t.OrganizationId,
                Mine = await db.Memberships.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                    .AnyAsync(m => m.TenantId == id && m.UserId == me.UserId && m.IsActive, ct),
                Brand = await db.Organizations.Where(o => o.Id == t.OrganizationId).Select(o => o.Name).FirstOrDefaultAsync(ct),
                Status = await LicenseService.StatusAsync(db, id, clock.UtcNow, ct),
                Licenses = licenses, Members = members,
            });
        });

        // What a business does with Arte: counts, money and its latest cases (read-only).
        // Runs in a scope switched to that business, so the usual tenant-filtered queries and money rules apply.
        admin.MapGet("/businesses/{id:guid}/activity", async (Guid id, IServiceScopeFactory scopes, IClock clock, CancellationToken ct) =>
        {
            await using var scope = scopes.CreateAsyncScope();
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<ArteDbContext>();
            if (!await db.Tenants.AnyAsync(t => t.Id == id, ct)) return Results.NotFound();
            sp.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(id);

            var now = clock.UtcNow;
            var monthAgo = now.AddDays(-30);
            var cases = db.Cases.AsNoTracking().Where(c => !c.IsSample);
            var rows = await (from c in cases
                              join st in db.Stages on c.StageId equals st.Id
                              select new { c.Id, c.OpenedAt, st.IsTerminal, st.Key }).ToListAsync(ct);
            var delivered = rows.Where(r => r.Key == "delivered").Select(r => r.Id).ToList();
            var balances = await Arte.Api.Billing.BillingEndpoints.Balances(db, delivered, ct);
            var recent = await (from c in cases
                                join st in db.Stages on c.StageId equals st.Id
                                join cu in db.Customers on c.CustomerId equals cu.Id
                                join a in db.Assets on c.AssetId equals a.Id into aj
                                from a in aj.DefaultIfEmpty()
                                orderby c.OpenedAt descending
                                select new { c.Number, Customer = cu.FullName, Vehicle = a == null ? null : a.Title, Stage = st.Name, c.OpenedAt })
                .Take(15).ToListAsync(ct);

            return Results.Ok(new
            {
                Customers = await db.Customers.CountAsync(c => !c.IsSample, ct),
                Cases = rows.Count,
                OpenCases = rows.Count(r => !r.IsTerminal),
                Delivered = delivered.Count,
                CasesLast30Days = rows.Count(r => r.OpenedAt >= monthAgo),
                ReceivedLast30DaysRials = await db.Payments.Where(p => p.PaidAt >= monthAgo).SumAsync(p => (long?)p.AmountRials, ct) ?? 0,
                ReceivablesRials = balances.Values.Where(v => v > 0).Sum(),
                Recent = recent,
            });
        });

        // «ورود پشتیبانی»: the admin enters any branch with full access, recorded in the audit log. A real membership
        // there is used as it is; otherwise a hidden support membership is created (or switched back on).
        admin.MapPost("/businesses/{id:guid}/support", async (Guid id, RequestUser me, IServiceScopeFactory scopes, IClock clock,
            Audit audit, ArteDbContext db, CancellationToken ct) =>
        {
            // Allow support into deactivated shops too — the admin must still inspect them.
            if (!await db.Tenants.AnyAsync(t => t.Id == id, ct)) return Results.NotFound();
            var userId = me.RequiredUserId;
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(id);
            var tdb = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            var m = await tdb.Memberships.IgnoreQueryFilters([ArteDbContext.SupportFilter]).SingleOrDefaultAsync(x => x.UserId == userId, ct);
            if (m is null)
            {
                tdb.Memberships.Add(new Arte.Core.Identity.Membership
                {
                    UserId = userId, Role = Roles.Owner, Permissions = Roles.DefaultPermissions(Roles.Owner),
                    IsSupport = true, CreatedAt = clock.UtcNow, TourDoneAt = clock.UtcNow,
                    EmploymentStartedOn = Jalali.ToTehranDate(clock.UtcNow),
                });
            }
            else if (m.IsSupport && !m.IsActive) m.IsActive = true;
            else if (!m.IsSupport && !m.IsActive)
                return Results.Problem(statusCode: 409, title: "عضویت شما در این شعبه غیرفعال است.");
            await tdb.SaveChangesAsync(ct);
            audit.Record("admin.support_enter", id, userId, m is { IsSupport: false } ? "member" : "support");
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { TenantId = id });
        });

        admin.MapPatch("/businesses/{id:guid}", async (Guid id, UpdateBusiness req, RequestUser me, ArteDbContext db, Audit audit, CancellationToken ct) =>
        {
            var t = await db.Tenants.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (t is null) return Results.NotFound();
            if (req.Reason is { Length: > 300 })
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["reason"] = ["حداکثر ۳۰۰ حرف."] });
            if (req.IsActive is { } active && active != t.IsActive)
            {
                t.IsActive = active;
                t.DeactivatedReason = active ? null : string.IsNullOrWhiteSpace(req.Reason) ? null : req.Reason.Trim();
                audit.Record(active ? "admin.branch_activated" : "admin.branch_deactivated", id, me.RequiredUserId, t.DeactivatedReason);
            }
            if (req.SurveyEnabled is { } survey && survey != t.SurveyEnabled)
            {
                t.SurveyEnabled = survey;
                audit.Record(survey ? "admin.survey_enabled" : "admin.survey_disabled", id, me.RequiredUserId, null);
            }
            if (req.VehicleKinds is { } kinds)
            {
                if (kinds.Length == 0 || kinds.Length > 10 || kinds.Any(k => !Arte.Core.Customers.AssetKinds.All.Contains(k)))
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["vehicleKinds"] = ["حداقل یک نوع وسیله انتخاب کنید."] });
                t.VehicleKinds = kinds.Distinct().ToArray();
                audit.Record("admin.vehicle_kinds_changed", id, me.RequiredUserId, string.Join(",", t.VehicleKinds));
            }
            if (req.ExcludeFromStats is { } excl && excl != t.ExcludeFromStats)
            {
                t.ExcludeFromStats = excl;
                audit.Record(excl ? "admin.exclude_from_stats_on" : "admin.exclude_from_stats_off", id, me.RequiredUserId, null);
            }
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        admin.MapPost("/businesses/{id:guid}/licenses", async (Guid id, HttpRequest http, RequestUser me, ArteDbContext db, IClock clock,
            Audit audit, IConfiguration config, IHostEnvironment env, CancellationToken ct) =>
        {
            if (!await db.Tenants.AnyAsync(t => t.Id == id, ct)) return Results.NotFound();

            string kind;
            Guid? packageId = null;
            Guid? planId = null;
            int? monthsReq = null;
            int? daysReq = null;
            long? priceReq = null;
            string? note;
            IFormFile? file = null;

            if (http.HasFormContentType)
            {
                var form = await http.ReadFormAsync(ct);
                kind = form["kind"].ToString();
                if (Guid.TryParse(form["packageId"].ToString(), out var pid)) packageId = pid;
                if (Guid.TryParse(form["planId"].ToString(), out var plid)) planId = plid;
                if (int.TryParse(form["months"].ToString(), out var m)) monthsReq = m;
                if (int.TryParse(form["days"].ToString(), out var d)) daysReq = d;
                if (long.TryParse(form["priceRials"].ToString(), out var pr)) priceReq = pr;
                note = form["note"].ToString();
                file = form.Files.GetFile("file");
            }
            else
            {
                var req = await http.ReadFromJsonAsync<GrantLicense>(ct);
                if (req is null) return Results.Problem(statusCode: 400, title: "بدنهٔ درخواست نامعتبر است.");
                kind = req.Kind ?? LicenseKinds.Paid;
                packageId = req.PackageId;
                planId = req.PlanId;
                monthsReq = req.Months;
                daysReq = req.Days;
                priceReq = req.PriceRials;
                note = req.Note;
            }

            var errors = new Dictionary<string, string[]>();
            if (string.IsNullOrWhiteSpace(kind)) kind = LicenseKinds.Paid;
            if (kind is not (LicenseKinds.Paid or LicenseKinds.Gift)) errors["kind"] = ["نوع باید خرید یا هدیه باشد."];
            Plan? plan = null;
            LicensePackage? package = null;
            string[]? packageCodes = null;
            if (packageId is { } pkgId)
            {
                package = await db.LicensePackages.AsNoTracking().SingleOrDefaultAsync(p => p.Id == pkgId, ct);
                if (package is null) errors["packageId"] = ["پکیج پیدا نشد."];
                else
                    packageCodes = await (
                        from link in db.LicensePackageProducts.AsNoTracking()
                        join product in db.LicenseProducts.AsNoTracking() on link.ProductId equals product.Id
                        where link.PackageId == package.Id
                        select product.Code).ToArrayAsync(ct);
            }
            if (planId is { } pl)
            {
                plan = await db.Plans.AsNoTracking().SingleOrDefaultAsync(p => p.Id == pl, ct);
                if (plan is null) errors["planId"] = ["پلن پیدا نشد."];
            }
            if (kind == LicenseKinds.Paid && package is null && plan is null)
                errors["packageId"] = ["برای خرید، پکیج را انتخاب کنید."];
            var months = package?.Months ?? plan?.Months ?? monthsReq ?? 0;
            var days = package is not null || plan is not null ? 0 : daysReq ?? 0;
            if (package is null && plan is null && (months is < 0 or > 36 || days is < 0 or > 366 || months + days == 0))
                errors["months"] = ["مدت را مشخص کنید (تا ۳۶ ماه یا ۳۶۶ روز)."];
            var price = priceReq ?? (kind == LicenseKinds.Paid ? package?.FinalPriceRials ?? plan?.PriceRials ?? 0 : 0);
            if (price is < 0 or > 100_000_000_000) errors["priceRials"] = ["مبلغ نامعتبر است."];
            note = note?.Trim() ?? "";
            if (note.Length > 500) errors["note"] = ["یادداشت حداکثر ۵۰۰ حرف."];

            string? receiptRel = null;
            if (file is { Length: > 0 })
            {
                if (file.Length > AttachmentEndpoints.MaxBytes)
                    return Results.Problem(statusCode: 400, title: "حجم عکس حداکثر ۶ مگابایت است.");
                await using var buffer = new MemoryStream();
                await file.CopyToAsync(buffer, ct);
                var bytes = buffer.ToArray();
                if (AttachmentEndpoints.Sniff(bytes) is not { } media)
                    return Results.Problem(statusCode: 400, title: "فقط عکس JPG، PNG یا WebP قابل بارگذاری است.");
                var root = Path.GetFullPath(Path.Combine(AttachmentEndpoints.Root(config, env), "license-grants", id.ToString("N")));
                Directory.CreateDirectory(root);
                var name = $"{Guid.CreateVersion7():N}.{media.Ext}";
                await File.WriteAllBytesAsync(Path.Combine(root, name), bytes, ct);
                receiptRel = Path.Combine("license-grants", id.ToString("N"), name).Replace('\\', '/');
            }

            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var now = clock.UtcNow;
            var latest = await LicenseService.LatestPaidOrGiftAsync(db, id, ct);
            var start = LicensePolicy.NextStart(latest?.EndsAt, now);
            var label = package?.Name ?? plan?.Name ?? (kind == LicenseKinds.Gift ? $"هدیه {months}م{days}د" : null);
            var license = new License
            {
                TenantId = id, Kind = kind, PlanId = plan?.Id, PackageId = package?.Id,
                PlanName = label,
                Features = LicenseService.FeaturesForGrant(packageCodes, package is not null),
                StartsAt = start, EndsAt = start.AddMonths(months).AddDays(days),
                PriceRials = price, Note = string.IsNullOrWhiteSpace(note) ? null : note,
                ReceiptPath = receiptRel,
                CreatedBy = me.RequiredUserId, CreatedAt = now,
            };
            db.Licenses.Add(license);
            audit.Record("admin.license_granted", id, me.RequiredUserId, $"{kind} {label ?? $"{months}m{days}d"} → {license.EndsAt:yyyy-MM-dd}");
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/v1/admin/licenses/{license.Id}", new { license.Id, license.StartsAt, license.EndsAt });
        });

        // Revoke a wrong grant (soft delete); later licences are not moved.
        admin.MapDelete("/licenses/{id:guid}", async (Guid id, RequestUser me, ArteDbContext db, IClock clock, Audit audit, CancellationToken ct) =>
        {
            var l = await db.Licenses.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (l is null) return Results.NotFound();
            l.DeletedAt = clock.UtcNow;
            l.DeletedBy = me.RequiredUserId;
            audit.Record("admin.license_revoked", l.TenantId, me.RequiredUserId, $"{l.Kind} → {l.EndsAt:yyyy-MM-dd}");
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        admin.MapGet("/plans", async (ArteDbContext db, CancellationToken ct) =>
            Results.Ok(await db.Plans.AsNoTracking().OrderBy(p => p.SortOrder).ThenBy(p => p.Months).ToListAsync(ct)));

        admin.MapPost("/plans", async (PlanInput req, ArteDbContext db, IClock clock, CancellationToken ct) =>
        {
            if (Validate(req, creating: true) is { } problem) return problem;
            var now = clock.UtcNow;
            var plan = new Plan
            {
                Name = req.Name!.Trim(), Months = req.Months!.Value, PriceRials = req.PriceRials!.Value,
                IsActive = req.IsActive ?? true, SortOrder = req.SortOrder ?? req.Months!.Value, CreatedAt = now, UpdatedAt = now,
            };
            db.Plans.Add(plan);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/v1/admin/plans/{plan.Id}", plan);
        });

        admin.MapPatch("/plans/{id:guid}", async (Guid id, PlanInput req, ArteDbContext db, IClock clock, CancellationToken ct) =>
        {
            var plan = await db.Plans.SingleOrDefaultAsync(p => p.Id == id, ct);
            if (plan is null) return Results.NotFound();
            if (Validate(req, creating: false) is { } problem) return problem;
            if (req.Name is not null) plan.Name = req.Name.Trim();
            if (req.Months is { } months) plan.Months = months;
            if (req.PriceRials is { } price) plan.PriceRials = price;
            if (req.IsActive is { } active) plan.IsActive = active;
            if (req.SortOrder is { } order) plan.SortOrder = order;
            plan.UpdatedAt = clock.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.Ok(plan);
        });
    }

    private static IResult? Validate(PlanInput req, bool creating)
    {
        var errors = new Dictionary<string, string[]>();
        if ((creating || req.Name is not null) && (string.IsNullOrWhiteSpace(req.Name) || req.Name.Trim().Length > 60))
            errors["name"] = ["نام پلن لازم است (حداکثر ۶۰ حرف)."];
        if ((creating || req.Months is not null) && req.Months is not (>= 1 and <= 36)) errors["months"] = ["مدت بین ۱ تا ۳۶ ماه."];
        if ((creating || req.PriceRials is not null) && req.PriceRials is not (>= 0 and <= 100_000_000_000)) errors["priceRials"] = ["مبلغ نامعتبر است."];
        return errors.Count > 0 ? Results.ValidationProblem(errors) : null;
    }
}
