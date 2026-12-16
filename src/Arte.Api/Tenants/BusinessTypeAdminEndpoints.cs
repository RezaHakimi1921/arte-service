using Arte.Api.Security;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Tenants;

public static class BusinessTypeAdminEndpoints
{
    public sealed record DecideInput(string? DecisionNote, string? OtherActivityText = null);
    public sealed record AdminSetTypeInput(string? BusinessType, string? OtherActivityText = null, string? Reason = null);

    public static void MapBusinessTypeAdmin(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/api/v1/admin").RequirePlatformAdmin();

        admin.MapGet("/type-requests", async (string? status, ArteDbContext db, CancellationToken ct) =>
        {
            var q = db.BusinessTypeRequests.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking().AsQueryable();
            if (!string.IsNullOrWhiteSpace(status))
            {
                var s = status.Trim();
                if (!BusinessTypeRequestStatuses.All.Contains(s))
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["status"] = ["وضعیت نامعتبر است."] });
                q = q.Where(r => r.Status == s);
            }
            else
                q = q.Where(r => r.Status == BusinessTypeRequestStatuses.Pending);

            var rows = await (
                from r in q
                join t in db.Tenants.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking() on r.TenantId equals t.Id
                orderby r.CreatedAt descending
                select new
                {
                    r.Id, r.TenantId, TenantName = t.Name, r.FromType, r.ToType, r.Note, r.OtherActivityText,
                    r.Status, r.CreatedAt, r.CreatedBy, r.DecidedAt, r.DecidedBy, r.DecisionNote,
                }).Take(200).ToListAsync(ct);
            return Results.Ok(rows);
        });

        admin.MapPost("/type-requests/{id:guid}/approve", async (Guid id, DecideInput req, RequestUser me,
            ArteDbContext db, IClock clock, Audit audit, TenantContext tenantContext, CancellationToken ct) =>
        {
            var row = await db.BusinessTypeRequests.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                .SingleOrDefaultAsync(r => r.Id == id, ct);
            if (row is null) return Results.NotFound();
            if (row.Status != BusinessTypeRequestStatuses.Pending)
                return Results.Problem(statusCode: 400, title: "این درخواست دیگر در انتظار نیست.");

            var tenant = await db.Tenants.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                .SingleOrDefaultAsync(t => t.Id == row.TenantId, ct);
            if (tenant is null) return Results.NotFound();

            var other = row.OtherActivityText ?? req.OtherActivityText;
            if (BusinessTypeService.ValidateOtherActivity(row.ToType, other, out var otherNorm) is { } err)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["otherActivityText"] = [err] });

            var note = req.DecisionNote?.Trim();
            if (note is { Length: > BusinessTypeService.RequestNoteMax })
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["decisionNote"] = [$"توضیح حداکثر {BusinessTypeService.RequestNoteMax} حرف."] });

            await BusinessTypeService.ApplyTypeAsync(db, tenant, row.ToType, otherNorm, me.RequiredUserId, clock, audit,
                "admin.business_type_approved", $"{row.FromType}→{row.ToType}", ct, tenantContext);
            row.Status = BusinessTypeRequestStatuses.Approved;
            row.DecidedAt = clock.UtcNow;
            row.DecidedBy = me.RequiredUserId;
            row.DecisionNote = string.IsNullOrWhiteSpace(note) ? null : note;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        admin.MapPost("/type-requests/{id:guid}/reject", async (Guid id, DecideInput req, RequestUser me,
            ArteDbContext db, IClock clock, Audit audit, CancellationToken ct) =>
        {
            var row = await db.BusinessTypeRequests.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                .SingleOrDefaultAsync(r => r.Id == id, ct);
            if (row is null) return Results.NotFound();
            if (row.Status != BusinessTypeRequestStatuses.Pending)
                return Results.Problem(statusCode: 400, title: "این درخواست دیگر در انتظار نیست.");

            var note = req.DecisionNote?.Trim() ?? "";
            if (note.Length == 0)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["decisionNote"] = ["دلیل رد را بنویسید."] });
            if (note.Length > BusinessTypeService.RequestNoteMax)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["decisionNote"] = [$"توضیح حداکثر {BusinessTypeService.RequestNoteMax} حرف."] });

            row.Status = BusinessTypeRequestStatuses.Rejected;
            row.DecidedAt = clock.UtcNow;
            row.DecidedBy = me.RequiredUserId;
            row.DecisionNote = note;
            audit.Record("admin.business_type_rejected", row.TenantId, me.RequiredUserId, $"{row.FromType}→{row.ToType}: {note}");
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        admin.MapPut("/tenants/{id:guid}/business-type", async (Guid id, AdminSetTypeInput req, RequestUser me,
            ArteDbContext db, IClock clock, Audit audit, TenantContext tenantContext, CancellationToken ct) =>
        {
            var tenant = await db.Tenants.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                .SingleOrDefaultAsync(t => t.Id == id, ct);
            if (tenant is null) return Results.NotFound();

            var toType = req.BusinessType?.Trim() ?? "";
            if (!BusinessTypes.IsValid(toType))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["businessType"] = ["نوع کسب‌وکار نامعتبر است."] });
            if (BusinessTypeService.ValidateOtherActivity(toType, req.OtherActivityText, out var otherNorm) is { } err)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["otherActivityText"] = [err] });

            var reason = req.Reason?.Trim() ?? "";
            if (reason.Length > BusinessTypeService.RequestNoteMax)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["reason"] = [$"دلیل حداکثر {BusinessTypeService.RequestNoteMax} حرف."] });

            var from = tenant.BusinessType;
            // Close any pending owner request for this tenant.
            var pending = await db.BusinessTypeRequests.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                .Where(r => r.TenantId == id && r.Status == BusinessTypeRequestStatuses.Pending)
                .ToListAsync(ct);
            foreach (var p in pending)
            {
                p.Status = BusinessTypeRequestStatuses.Rejected;
                p.DecidedAt = clock.UtcNow;
                p.DecidedBy = me.RequiredUserId;
                p.DecisionNote = "بسته شد؛ مدیر نوع را مستقیم تغییر داد";
            }

            await BusinessTypeService.ApplyTypeAsync(db, tenant, toType, otherNorm, me.RequiredUserId, clock, audit,
                "admin.business_type_set",
                string.IsNullOrEmpty(reason) ? $"{from}→{toType}" : $"{from}→{toType}: {reason}", ct, tenantContext);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new
            {
                tenant.Id, tenant.BusinessType, tenant.OtherActivityText, tenant.VehicleKinds, tenant.OfferedServiceKeys,
            });
        });
    }
}
