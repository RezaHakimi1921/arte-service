using Arte.Api.Auth;
using Arte.Api.Cases;
using Arte.Api.Security;
using Arte.Core.Billing;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Identity;
using Arte.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Staff;

public static class StaffEndpoints
{
    /// <summary>Username and password are optional: a person always signs in with an SMS code; with a password they can sign in with it too.</summary>
    public sealed record AddStaff(string? Mobile, string? DisplayName, string? Role, string? Username = null, string? Password = null, Guid? MentorId = null);

    /// <summary>The manager sets (or resets) another member's sign-in name and/or password.</summary>
    public sealed record SetCredentials(string? Username, string? NewPassword);

    public sealed record UpdateStaff(
        string? Role, string[]? Permissions, bool? IsActive,
        string? PayModel, decimal? CommissionPercent, long? FixedMonthlyRials,
        string? DisplayName, string? CommissionType, long? CommissionFixedRials, string? CommissionBase, bool? SurveyNotify = null,
        DateOnly? EmploymentStartedOn = null, DateOnly? EmploymentEndedOn = null, bool ClearEmploymentEndedOn = false,
        Guid? MentorId = null, bool ClearMentor = false);

    public sealed record UpsertWorkTypePay(string? CommissionType, decimal? CommissionPercent, long? CommissionFixedRials, string? CommissionBase);

    public static void MapStaff(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/staff").RequirePermission(Permissions.StaffManage);

        g.MapGet("/", async (ArteDbContext db, CancellationToken ct) =>
            Results.Ok(await db.Memberships.AsNoTracking()
                .OrderBy(m => m.CreatedAt)
                .Select(m => new
                {
                    m.Id, m.UserId, m.User!.Mobile, m.User!.Username, HasPassword = m.User!.PasswordHash != null, m.DisplayName, m.Role,
                    Permissions = m.Role == Roles.Owner ? Permissions.All.ToArray() : m.Permissions,
                    m.IsActive, m.PayModel, m.CommissionPercent, m.FixedMonthlyRials,
                    m.CommissionType, m.CommissionFixedRials, m.CommissionBase, m.SurveyNotify,
                    m.EmploymentStartedOn, m.EmploymentEndedOn, m.MentorId,
                })
                .ToListAsync(ct)));

        MapCredentials(g);
        MapWorkTypePays(g);

        g.MapPost("/", async (AddStaff req, RequestUser me, ArteDbContext db, Audit audit, IClock clock,
            TokenService tokens, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (!Mobile.TryNormalize(req.Mobile, out var mobile)) errors["mobile"] = ["شماره موبایل معتبر نیست."];
            var role = req.Role ?? Roles.Technician;
            if (role is not (Roles.Supervisor or Roles.Technician or Roles.Apprentice)) errors["role"] = ["نقش نامعتبر است."];
            var name = req.DisplayName?.Trim();
            if (name is { Length: > 80 }) errors["displayName"] = ["نام حداکثر ۸۰ حرف."];
            var username = CredentialRules.NormalizeUsername(req.Username);
            var password = string.IsNullOrEmpty(req.Password) ? null : req.Password;
            if (errors.ContainsKey("mobile") is false) CredentialRules.Validate(errors, username, password, mobile);
            if (req.MentorId is { } mentor) await CheckMentorAsync(db, errors, role, mentor, null, ct);
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var granted = Roles.DefaultPermissions(role);
            if (!CanGrant(me.RequiredMembership, granted))
                return Results.Problem(statusCode: 403, title: "نمی‌توانید دسترسی‌ای بیشتر از دسترسی خودتان بدهید.");

            var user = await db.Users.SingleOrDefaultAsync(u => u.Mobile == mobile, ct);
            var credentialsTouched = false;
            if (user is null)
            {
                if (username is not null && await db.Users.AnyAsync(u => u.Username == username, ct))
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["username"] = ["این نام کاربری گرفته شده است."] });
                user = new User
                {
                    Mobile = mobile, DisplayName = string.IsNullOrEmpty(name) ? null : name, CreatedAt = clock.UtcNow,
                    Username = username, PasswordHash = password is null ? null : PasswordHasher.Hash(password),
                };
                db.Users.Add(user);
            }
            else
            {
                // Same person can work in several shops: a manager here may set/reset their shared sign-in.
                var existing = await db.Memberships.IgnoreQueryFilters([ArteDbContext.SupportFilter]).SingleOrDefaultAsync(m => m.UserId == user.Id, ct);
                if (existing is { IsSupport: true })
                {
                    // Arte staff who were only visiting this branch (support access) can be added as real members:
                    // the hidden support membership becomes a normal one with the chosen role.
                    existing.IsSupport = false;
                    existing.IsActive = true;
                    existing.Role = role;
                    existing.Permissions = granted;
                    existing.DisplayName = string.IsNullOrEmpty(name) ? null : name;
                    existing.SurveyNotify = role == Roles.Supervisor;
                    existing.MentorId = req.MentorId;
                    if (!await TryApplyCredentialsAsync(user, username, password, db, errors, ct))
                        return Results.ValidationProblem(errors);
                    credentialsTouched = password is not null;
                    audit.Record("staff.added", me.RequiredMembership.TenantId, me.RequiredUserId,
                        $"{existing.Id} {role} (from support access){(credentialsTouched ? " with password" : "")}");
                    await db.SaveChangesAsync(ct);
                    if (password is not null) await tokens.RevokeAllForUserAsync(user.Id, "credentials_reset_by_manager", ct);
                    return Results.Created($"/api/v1/staff/{existing.Id}", new { existing.Id });
                }
                if (existing is not null)
                    return Results.Problem(statusCode: 409, title: "این شماره قبلاً در کارکنان ثبت شده است.");
                if (!await TryApplyCredentialsAsync(user, username, password, db, errors, ct))
                    return Results.ValidationProblem(errors);
                credentialsTouched = password is not null;
            }

            var membership = new Membership
            {
                UserId = user.Id, Role = role, Permissions = granted, CreatedAt = clock.UtcNow, TourDoneAt = clock.UtcNow,
                EmploymentStartedOn = Jalali.ToTehranDate(clock.UtcNow),
                // The name is this branch's own: an existing user's name from another branch is never read or reused here.
                DisplayName = string.IsNullOrEmpty(name) ? null : name,
                // Supervisors follow customer feedback by default; the manager can switch it per member.
                SurveyNotify = role == Roles.Supervisor,
                MentorId = req.MentorId,
            };
            db.Memberships.Add(membership);
            audit.Record("staff.added", me.RequiredMembership.TenantId, me.RequiredUserId,
                $"{membership.Id} {role}{(password is null ? "" : " with password")}");
            await db.SaveChangesAsync(ct);
            if (credentialsTouched && password is not null)
                await tokens.RevokeAllForUserAsync(user.Id, "credentials_reset_by_manager", ct);
            return Results.Created($"/api/v1/staff/{membership.Id}", new { membership.Id });
        });

        g.MapPatch("/{id:guid}", async (Guid id, UpdateStaff req, RequestUser me, ArteDbContext db, Audit audit,
            TokenService tokens, CancellationToken ct) =>
        {
            var target = await db.Memberships.Include(m => m.User).SingleOrDefaultAsync(m => m.Id == id, ct);
            if (target is null) return Results.NotFound();
            var touchesAccess = req.Role is not null || req.Permissions is not null || req.IsActive is not null;
            if (touchesAccess && target.Id == me.RequiredMembership.Id)
                return Results.Problem(statusCode: 403, title: "دسترسی خودتان را نمی‌توانید تغییر دهید.");
            if (touchesAccess && target.Role == Roles.Owner)
                return Results.Problem(statusCode: 403, title: "دسترسی مالک قابل تغییر نیست.");
            if (target.Id != me.RequiredMembership.Id && target.Role == Roles.Owner && me.RequiredMembership.Role != Roles.Owner)
                return Results.Problem(statusCode: 403, title: "اطلاعات مالک قابل تغییر نیست.");
            if (target.Id != me.RequiredMembership.Id && !CanGrant(me.RequiredMembership, target.Permissions))
                return Results.Problem(statusCode: 403, title: "این عضو دسترسی‌ای بیشتر از شما دارد.");

            var errors = new Dictionary<string, string[]>();
            if (req.Role is not null and not (Roles.Supervisor or Roles.Technician or Roles.Apprentice)) errors["role"] = ["نقش نامعتبر است."];
            if (req.Permissions is { } perms && (perms.Length > 20 || perms.Any(p => !Permissions.All.Contains(p))))
                errors["permissions"] = ["دسترسی نامعتبر است."];
            if (req.PayModel is not null && !PayModels.All.Contains(req.PayModel)) errors["payModel"] = ["مدل دستمزد نامعتبر است."];
            if (req.CommissionPercent is < 0 or > 100) errors["commissionPercent"] = ["درصد باید بین ۰ و ۱۰۰ باشد."];
            if (req.FixedMonthlyRials is < 0 or > 100_000_000_000) errors["fixedMonthlyRials"] = ["مبلغ نامعتبر است."];
            if (req.CommissionType is not null && !CommissionTypes.All.Contains(req.CommissionType)) errors["commissionType"] = ["نوع پورسانت نامعتبر است."];
            if (req.CommissionBase is not null && !CommissionBases.All.Contains(req.CommissionBase)) errors["commissionBase"] = ["مبنای پورسانت نامعتبر است."];
            if (req.CommissionFixedRials is < 0 or > 100_000_000_000) errors["commissionFixedRials"] = ["مبلغ نامعتبر است."];
            var displayName = req.DisplayName?.Trim();
            if (displayName is { Length: > 80 }) errors["displayName"] = ["نام حداکثر ۸۰ حرف."];
            if (req.EmploymentStartedOn is { } start && start.Year is < 1921 or > 2121)
                errors["employmentStartedOn"] = ["تاریخ شروع همکاری نامعتبر است."];
            if (req.EmploymentEndedOn is { } endDate && endDate.Year is < 1921 or > 2121)
                errors["employmentEndedOn"] = ["تاریخ پایان همکاری نامعتبر است."];
            if (req.ClearEmploymentEndedOn && req.EmploymentEndedOn is not null)
                errors["employmentEndedOn"] = ["پایان همکاری را یا پاک کنید یا تاریخ بدهید."];
            var effectiveStart = req.EmploymentStartedOn ?? target.EmploymentStartedOn;
            var effectiveEnd = req.ClearEmploymentEndedOn ? null : req.EmploymentEndedOn ?? target.EmploymentEndedOn;
            if (effectiveEnd is { } end && end < effectiveStart)
                errors["employmentEndedOn"] = ["پایان همکاری نمی‌تواند قبل از شروع باشد."];
            if (req.MentorId is { } mentor) await CheckMentorAsync(db, errors, req.Role ?? target.Role, mentor, target.Id, ct);
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var newPermissions = req.Permissions?.Distinct().ToArray()
                                 ?? (req.Role is not null ? Roles.DefaultPermissions(req.Role) : null);
            if (newPermissions is not null && !CanGrant(me.RequiredMembership, newPermissions))
                return Results.Problem(statusCode: 403, title: "نمی‌توانید دسترسی‌ای بیشتر از دسترسی خودتان بدهید.");

            var securityChanged = false;
            if (req.Role is not null) target.Role = req.Role;
            if (newPermissions is not null)
            {
                securityChanged |= !newPermissions.ToHashSet().SetEquals(target.Permissions);
                target.Permissions = newPermissions;
            }
            if (req.IsActive is { } active && active != target.IsActive)
            {
                target.IsActive = active;
                securityChanged = true;
            }
            if (req.MentorId is not null) target.MentorId = req.MentorId;
            if (req.ClearMentor || target.Role != Roles.Apprentice) target.MentorId = null;
            if (req.PayModel is not null) target.PayModel = req.PayModel;
            if (req.CommissionPercent is not null) target.CommissionPercent = req.CommissionPercent;
            if (req.FixedMonthlyRials is not null) target.FixedMonthlyRials = req.FixedMonthlyRials == 0 ? null : req.FixedMonthlyRials;
            if (req.CommissionType is not null) target.CommissionType = req.CommissionType;
            if (req.CommissionFixedRials is not null) target.CommissionFixedRials = req.CommissionFixedRials == 0 ? null : req.CommissionFixedRials;
            if (req.CommissionBase is not null) target.CommissionBase = req.CommissionBase;
            if (req.SurveyNotify is { } notify) target.SurveyNotify = notify;
            if (displayName is not null) target.DisplayName = displayName.Length == 0 ? null : displayName;
            if (req.EmploymentStartedOn is { } startedOn) target.EmploymentStartedOn = startedOn;
            if (req.ClearEmploymentEndedOn) target.EmploymentEndedOn = null;
            else if (req.EmploymentEndedOn is { } endedOn) target.EmploymentEndedOn = endedOn;

            audit.Record("staff.updated", target.TenantId, me.RequiredUserId,
                $"{target.Id} role={target.Role} active={target.IsActive} perms={string.Join(',', target.Permissions)} mentor={target.MentorId}");
            await db.SaveChangesAsync(ct);

            if (securityChanged && !target.IsActive)
                await tokens.RevokeForTenantAsync(target.UserId, target.TenantId, ct);

            return Results.NoContent();
        });
    }

    private static async Task CheckMentorAsync(ArteDbContext db, Dictionary<string, string[]> errors, string role, Guid mentorId, Guid? selfId, CancellationToken ct)
    {
        if (role != Roles.Apprentice) errors["mentorId"] = ["مکانیک ارشد فقط برای کارآموز ثبت می‌شود."];
        else if (mentorId == selfId || !await db.Memberships.AnyAsync(m => m.Id == mentorId && m.IsActive && (m.Role == Roles.Owner || m.Role == Roles.Supervisor), ct))
            errors["mentorId"] = ["یک مکانیک ارشد فعال را انتخاب کنید."];
    }

    private static void MapWorkTypePays(RouteGroupBuilder g)
    {
        g.MapGet("/{id:guid}/work-type-pays", async (Guid id, ArteDbContext db, CancellationToken ct) =>
        {
            if (!await db.Memberships.AsNoTracking().AnyAsync(m => m.Id == id, ct)) return Results.NotFound();
            var rows = await db.MembershipWorkTypePays.AsNoTracking()
                .Where(x => x.MembershipId == id)
                .OrderBy(x => x.CatalogKey)
                .ToListAsync(ct);
            return Results.Ok(rows.Select(x => new
            {
                x.CatalogKey,
                TitleFa = ServiceCatalog.ByKey.TryGetValue(x.CatalogKey, out var s) ? s.TitleFa : x.CatalogKey,
                x.CommissionType, x.CommissionPercent, x.CommissionFixedRials, x.CommissionBase, x.UpdatedAt,
            }));
        });

        g.MapPut("/{id:guid}/work-type-pays/{catalogKey}", async (Guid id, string catalogKey, UpsertWorkTypePay req,
            RequestUser me, ArteDbContext db, Audit audit, IClock clock, CancellationToken ct) =>
        {
            var member = await db.Memberships.AsNoTracking().SingleOrDefaultAsync(m => m.Id == id, ct);
            if (member is null) return Results.NotFound();
            var key = CaseServicePay.NormalizeCatalogKey(catalogKey, out var keyErr);
            if (key is null)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["catalogKey"] = [keyErr ?? "نوع کار معتبر نیست."] });

            var offered = await db.Tenants.AsNoTracking()
                .Where(t => t.Id == me.RequiredMembership.TenantId)
                .Select(t => t.OfferedServiceKeys)
                .SingleAsync(ct);
            if (offered is { Length: > 0 } && !offered.Contains(key, StringComparer.Ordinal))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["catalogKey"] = ["این خدمت در پروفایل کاری مجموعه نیست."] });

            var type = req.CommissionType?.Trim() ?? CommissionTypes.None;
            if (!CaseServicePay.TryValidateTerms(type, req.CommissionPercent, req.CommissionFixedRials, req.CommissionBase,
                    out var terms, out var errors))
                return Results.ValidationProblem(errors);

            var now = clock.UtcNow;
            var row = await db.MembershipWorkTypePays.SingleOrDefaultAsync(x => x.MembershipId == id && x.CatalogKey == key, ct);
            if (row is null)
            {
                row = new MembershipWorkTypePay
                {
                    TenantId = me.RequiredMembership.TenantId,
                    MembershipId = id,
                    CatalogKey = key,
                };
                db.MembershipWorkTypePays.Add(row);
            }
            row.CommissionType = terms.Type;
            row.CommissionPercent = terms.Percent;
            row.CommissionFixedRials = terms.FixedRials;
            row.CommissionBase = terms.Base;
            row.UpdatedAt = now;
            audit.Record("staff.work_type_pay_upsert", me.RequiredMembership.TenantId, me.RequiredUserId, $"{id} {key} {terms.Type}");
            await db.SaveChangesAsync(ct);
            return Results.Ok(new
            {
                row.CatalogKey,
                TitleFa = ServiceCatalog.ByKey[key].TitleFa,
                row.CommissionType, row.CommissionPercent, row.CommissionFixedRials, row.CommissionBase, row.UpdatedAt,
            });
        });

        g.MapDelete("/{id:guid}/work-type-pays/{catalogKey}", async (Guid id, string catalogKey, RequestUser me,
            ArteDbContext db, Audit audit, CancellationToken ct) =>
        {
            var key = CaseServicePay.NormalizeCatalogKey(catalogKey, out var keyErr);
            if (key is null)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["catalogKey"] = [keyErr ?? "نوع کار معتبر نیست."] });
            var row = await db.MembershipWorkTypePays.SingleOrDefaultAsync(x => x.MembershipId == id && x.CatalogKey == key, ct);
            if (row is null) return Results.NotFound();
            db.MembershipWorkTypePays.Remove(row);
            audit.Record("staff.work_type_pay_delete", me.RequiredMembership.TenantId, me.RequiredUserId, $"{id} {key}");
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }

    private static void MapCredentials(RouteGroupBuilder g)
    {
        g.MapPut("/{id:guid}/credentials", async (Guid id, SetCredentials req, RequestUser me, ArteDbContext db, Audit audit,
            TokenService tokens, CancellationToken ct) =>
        {
            var target = await db.Memberships.Include(m => m.User).SingleOrDefaultAsync(m => m.Id == id, ct);
            if (target?.User is not { } user) return Results.NotFound();
            if (target.Id == me.RequiredMembership.Id)
                return Results.Problem(statusCode: 400, title: "رمز خودتان را از «حساب من» در تنظیمات تغییر دهید.");
            if (target.Role == Roles.Owner && me.RequiredMembership.Role != Roles.Owner)
                return Results.Problem(statusCode: 403, title: "رمز مالک را فقط خودش می‌تواند تغییر دهد.");
            if (!CanGrant(me.RequiredMembership, target.Permissions))
                return Results.Problem(statusCode: 403, title: "این عضو دسترسی‌ای بیشتر از شما دارد.");

            // Password is on the person, not the branch: a manager of any shop they belong to may set it,
            // same as the person can via «حساب من» or forgot-password. Other shops then use the new password too.

            var username = CredentialRules.NormalizeUsername(req.Username);
            var password = string.IsNullOrEmpty(req.NewPassword) ? null : req.NewPassword;
            if (username is null && password is null)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["newPassword"] = ["رمز جدید یا نام کاربری را وارد کنید."] });
            var errors = new Dictionary<string, string[]>();
            CredentialRules.Validate(errors, username, password, user.Mobile);
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            if (username is not null && username != user.Username)
            {
                if (await db.Users.AnyAsync(u => u.Username == username && u.Id != user.Id, ct))
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["username"] = ["این نام کاربری گرفته شده است."] });
                user.Username = username;
            }
            if (password is not null)
            {
                user.PasswordHash = PasswordHasher.Hash(password);
                user.FailedPasswordAttempts = 0;
                user.PasswordLockedUntil = null;
            }

            // Never log the password itself.
            audit.Record("staff.credentials_set", target.TenantId, me.RequiredUserId,
                $"{target.Id}{(username is null ? "" : " username")}{(password is null ? "" : " password")}");
            await db.SaveChangesAsync(ct);
            // The old password may be what leaked: every session of that person ends.
            if (password is not null) await tokens.RevokeAllForUserAsync(user.Id, "credentials_reset_by_manager", ct);
            return Results.NoContent();
        }).RequireRateLimiting("auth");
    }

    /// <summary>Nobody can hand out a permission they do not hold themselves.</summary>
    private static bool CanGrant(Membership granter, IEnumerable<string> permissions) =>
        permissions.All(granter.Has);

    /// <summary>Applies optional username/password onto a shared User (may already belong to other shops).</summary>
    private static async Task<bool> TryApplyCredentialsAsync(
        User user, string? username, string? password, ArteDbContext db,
        Dictionary<string, string[]> errors, CancellationToken ct)
    {
        if (username is null && password is null) return true;
        if (username is not null && username != user.Username)
        {
            if (await db.Users.AnyAsync(u => u.Username == username && u.Id != user.Id, ct))
            {
                errors["username"] = ["این نام کاربری گرفته شده است."];
                return false;
            }
            user.Username = username;
        }
        if (password is not null)
        {
            user.PasswordHash = PasswordHasher.Hash(password);
            user.FailedPasswordAttempts = 0;
            user.PasswordLockedUntil = null;
        }
        return true;
    }
}
