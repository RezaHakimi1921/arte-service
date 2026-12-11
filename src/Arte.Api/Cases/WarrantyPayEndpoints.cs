using System.Text.Json;
using Arte.Api.Reports;
using Arte.Api.Security;
using Arte.Core.Billing;
using Arte.Core.Cases;
using Arte.Core.Common;
using Arte.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Cases;

/// <summary>
/// Warranty rework that is not charged to the customer is paid by an audited manual entry (a <see cref="StaffBonus"/> of kind
/// <see cref="StaffBonusKinds.Warranty"/>), never by a service wage grant and never by raising a service's wage cap (ARTE-21).
/// New customer-paid work on a returned case is an ordinary <see cref="CaseService"/> with its own price, performer and cap.
/// </summary>
public static class WarrantyPayEndpoints
{
    private const long MaxRials = 100_000_000_000;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public sealed record WarrantyPayInput(Guid MembershipId, long AmountRials, string? Reason, int? JalaliYear, int? JalaliMonth);

    public static void MapWarrantyPay(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/cases/{caseId:guid}/warranty-pays").RequireTenant();
        // Coordinator (assignee) may approve warranty pay without cases.create — checked in handlers.
        g.MapGet("/", ListAsync);
        g.MapPost("/", CreateAsync);
    }

    /// <summary>Warranty context: a returned case (has a parent), one marked as a return, or one still in warranty.</summary>
    private static bool IsWarrantyContext(Case c) => c.ParentCaseId is not null || c.ReturnMarkedAt is not null || c.WarrantyUntil is not null;

    private static async Task<IResult> ListAsync(Guid caseId, RequestUser me, ArteDbContext db, CancellationToken ct)
    {
        var c = await db.Cases.AsNoTracking().SingleOrDefaultAsync(x => x.Id == caseId, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, me.RequiredMembership, c, ct)) return Results.NotFound();
        if (!CaseServiceAccess.CanManageOnCase(me.RequiredMembership, c))
            return Results.Problem(statusCode: 403, title: "اجازه مشاهدهٔ پرداخت ضمانتی را ندارید.");
        var rows = await db.StaffBonuses.AsNoTracking()
            .Where(b => b.CaseId == caseId && b.Kind == StaffBonusKinds.Warranty)
            .OrderByDescending(b => b.CreatedAt)
            .Select(b => new
            {
                b.Id, b.MembershipId, Name = db.Memberships.Where(m => m.Id == b.MembershipId).Select(m => m.DisplayName ?? m.User!.Mobile).FirstOrDefault(),
                b.AmountRials, b.Title, b.JalaliYear, b.JalaliMonth, b.CreatedAt, b.VoidedAt, b.VoidReason,
            })
            .ToListAsync(ct);
        return Results.Ok(rows);
    }

    private static async Task<IResult> CreateAsync(Guid caseId, WarrantyPayInput req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var c = await db.Cases.AsNoTracking().SingleOrDefaultAsync(x => x.Id == caseId, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, me.RequiredMembership, c, ct)) return Results.NotFound();
        if (!CaseServiceAccess.CanManageOnCase(me.RequiredMembership, c))
            return Results.Problem(statusCode: 403, title: "اجازه ثبت پرداخت ضمانتی را ندارید.");

        var errors = new Dictionary<string, string[]>();
        var reason = req.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > 500) errors["reason"] = ["دلیل لازم است (حداکثر ۵۰۰ حرف)."];
        if (req.AmountRials is <= 0 or > MaxRials) errors["amountRials"] = ["مبلغ نامعتبر است."];
        var now = clock.UtcNow;
        var (year, month, _) = Jalali.Parts(Jalali.ToTehranDate(now));
        var y = req.JalaliYear ?? year;
        var mo = req.JalaliMonth ?? month;
        if (!Jalali.ValidMonth(y, mo)) errors["jalaliMonth"] = ["ماه شمسی نامعتبر است."];
        if (errors.Count > 0) return Results.ValidationProblem(errors);

        if (!IsWarrantyContext(c))
            return Results.Problem(statusCode: 409, title: "پرداخت ضمانتی فقط برای پروندهٔ برگشتی یا دارای ضمانت است.",
                extensions: new Dictionary<string, object?> { ["code"] = "not_warranty_case" });
        if (!await db.Memberships.AnyAsync(m => m.Id == req.MembershipId, ct)) return Results.NotFound();
        if (await StaffPayEndpoints.IsMonthLockedAsync(db, req.MembershipId, y, mo, ct))
            return Results.Problem(statusCode: 409, title: StaffPayEndpoints.MonthLockedMessage);

        var row = new StaffBonus
        {
            MembershipId = req.MembershipId,
            AmountRials = req.AmountRials,
            Kind = StaffBonusKinds.Warranty,
            CaseId = c.Id,
            Title = $"کار ضمانتی CASE-{c.Number}",
            JalaliYear = y,
            JalaliMonth = mo,
            CreatedBy = me.RequiredUserId,
            CreatedAt = now,
        };
        db.StaffBonuses.Add(row);
        StaffPayEndpoints.Audit(db, StaffPayEntityTypes.Bonus, row.Id, StaffPayActions.Create, null, StaffPayEndpoints.BonusSnap(row), reason, me.RequiredUserId, now);
        // The case timeline records that warranty pay was approved, never the amount (technicians read the timeline).
        db.CaseEvents.Add(new CaseEvent
        {
            TenantId = c.TenantId, CaseId = c.Id, Type = CaseEventTypes.Updated, ActorUserId = me.RequiredUserId, OccurredAt = now,
            Data = JsonSerializer.SerializeToDocument(new { warrantyPay = true }, JsonOptions),
        });
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/v1/cases/{caseId}/warranty-pays/{row.Id}",
            new { row.Id, row.Kind, row.CaseId, row.AmountRials, row.Title, row.JalaliYear, row.JalaliMonth });
    }
}
