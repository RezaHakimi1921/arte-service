using Arte.Api.Security;
using Arte.Core.Cases;
using Arte.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Cases;

/// <summary>
/// «کارها بر اساس فرد» (doc 45 §3): open services across all open cases, with who picked each one up.
/// Supervisors (cases.create / cases.assign) see everyone and may filter by person; anyone else sees only
/// the services assigned to them. No prices here: the list is about who does what.
/// </summary>
public static class ServiceWorkEndpoints
{
    public static void MapServiceWork(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/v1/service-work", ListAsync).RequireTenant();

    private static async Task<IResult> ListAsync(Guid? membershipId, RequestUser me, ArteDbContext db, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var all = CaseServiceAccess.CanManageServices(m);
        if (!all && membershipId is { } other && other != m.Id)
            return Results.Problem(statusCode: 403, title: "فقط کارهای خودتان را می‌بینید.");
        var who = all ? membershipId : m.Id;

        var openCases = db.Cases.AsNoTracking()
            .Where(c => !db.Stages.Any(s => s.Id == c.StageId && s.IsTerminal));
        var services = db.CaseServices.AsNoTracking()
            .Where(s => s.Status != CaseServiceStatuses.Cancelled && s.Status != CaseServiceStatuses.Approved)
            .Where(s => openCases.Any(c => c.Id == s.CaseId));

        var activeAssignments = db.CaseServiceAssignments.AsNoTracking().Where(a => a.UnassignedAt == null);
        if (who is { } id)
        {
            var mine = activeAssignments.Where(a => a.MembershipId == id).Select(a => a.CaseServiceId);
            services = services.Where(s => mine.Contains(s.Id));
        }

        var rows = await services
            .OrderBy(s => s.CreatedAt)
            .Take(500)
            .Select(s => new { s.Id, s.Title, s.Status, s.ProgressPercent, s.CaseId, s.UpdatedAt })
            .ToListAsync(ct);
        if (rows.Count == 0) return Results.Ok(Array.Empty<object>());

        var serviceIds = rows.Select(r => r.Id).ToList();
        var caseIds = rows.Select(r => r.CaseId).Distinct().ToList();
        var cases = await db.Cases.AsNoTracking().Where(c => caseIds.Contains(c.Id))
            .Select(c => new { c.Id, c.Number, c.AssetId })
            .ToDictionaryAsync(c => c.Id, ct);
        var assetIds = cases.Values.Where(c => c.AssetId != null).Select(c => c.AssetId!.Value).Distinct().ToList();
        var assets = await db.Assets.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter]).AsNoTracking()
            .Where(a => assetIds.Contains(a.Id))
            .Select(a => new { a.Id, a.Title, a.Identifier })
            .ToDictionaryAsync(a => a.Id, ct);
        var assignments = await activeAssignments.Where(a => serviceIds.Contains(a.CaseServiceId))
            .Select(a => new { a.CaseServiceId, a.MembershipId, a.AssignedAt })
            .ToListAsync(ct);
        var memberIds = assignments.Select(a => a.MembershipId).Distinct().ToList();
        var names = await db.Memberships.AsNoTracking().Where(x => memberIds.Contains(x.Id))
            .Select(x => new { x.Id, Name = x.DisplayName ?? x.User!.Mobile })
            .ToDictionaryAsync(x => x.Id, x => x.Name, ct);

        return Results.Ok(rows.Select(r =>
        {
            var c = cases[r.CaseId];
            var asset = c.AssetId is { } aid && assets.TryGetValue(aid, out var a) ? a : null;
            return new
            {
                r.Id, r.Title, r.Status, r.ProgressPercent, r.CaseId, CaseNumber = c.Number,
                Vehicle = asset?.Title, Plate = asset?.Identifier, r.UpdatedAt,
                Assignees = assignments.Where(x => x.CaseServiceId == r.Id).Select(x => new
                {
                    x.MembershipId, Name = names.GetValueOrDefault(x.MembershipId), x.AssignedAt,
                }),
            };
        }));
    }
}
