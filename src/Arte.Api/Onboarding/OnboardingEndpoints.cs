using System.Text.Json;
using Arte.Api.Security;
using Arte.Core.Billing;
using Arte.Core.Cases;
using Arte.Core.Common;
using Arte.Core.Customers;
using Arte.Core.Data;
using Arte.Core.Identity;
using Arte.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Onboarding;

/// <summary>
/// First-run experience: a fixed sample customer, vehicle and case (mid-repair, with a part, labor and a payment)
/// that the intro tour walks through. Sample rows are flagged, removable in one go (soft delete) and never real data.
/// RequestedServices on the sample come from offered catalog TitleFa labels compatible with the sample asset kind
/// (ARTE-19) — never invent unselected/incompatible services, and never invent AssetKind outside VehicleKinds.
/// </summary>
public static class OnboardingEndpoints
{
    public const string SampleMobile = "09000000000";

    public static void MapOnboarding(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/onboarding").RequireTenant();

        g.MapPost("/sample", async (RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct) =>
        {
            // Null caseId: tenant has no allowed vehicle kinds (e.g. experimental-only profile) — signup/tour still OK.
            var id = await EnsureSampleAsync(db, me.RequiredMembership, clock, ct);
            return Results.Ok(new { caseId = id });
        }).RequirePermission(Permissions.CasesCreate);

        g.MapDelete("/sample", async (RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct) =>
        {
            await SoftDeleteSamplesAsync(db, me.RequiredUserId, clock, ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.CasesCreate);

        g.MapPost("/tour-done", async (RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct) =>
        {
            var m = await db.Memberships.IgnoreQueryFilters([ArteDbContext.SupportFilter]).SingleAsync(x => x.Id == me.RequiredMembership.Id, ct);
            m.TourDoneAt ??= clock.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }

    /// <summary>
    /// Soft-deletes all sample cases/customers/assets for the current tenant. Never hard-deletes; never touches non-sample rows.
    /// </summary>
    public static async Task SoftDeleteSamplesAsync(ArteDbContext db, Guid actorUserId, IClock clock, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var cases = await db.Cases.Where(c => c.IsSample).ToListAsync(ct);
        var customers = await db.Customers.Include(c => c.Assets).Where(c => c.IsSample).ToListAsync(ct);
        foreach (var c in cases) { c.DeletedAt = now; c.DeletedBy = actorUserId; }
        foreach (var cu in customers)
        {
            cu.DeletedAt = now; cu.DeletedBy = actorUserId;
            foreach (var a in cu.Assets) { a.DeletedAt = now; a.DeletedBy = actorUserId; }
        }
        if (cases.Count > 0 || customers.Count > 0)
            await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Picks one asset kind from the tenant's allowed list for the intro sample.
    /// Empty list → no sample (experimental-only profile). Never invents a kind outside VehicleKinds.
    /// </summary>
    public static string? PickSampleAssetKind(string[]? kinds)
    {
        if (kinds is null || kinds.Length == 0) return null;
        var set = kinds.ToHashSet(StringComparer.Ordinal);
        string[] carFamily = [AssetKinds.Car, AssetKinds.Suv, AssetKinds.Van, AssetKinds.Pickup];
        var hasCarFamily = carFamily.Any(set.Contains);
        if (set.Contains(AssetKinds.Motorcycle) && !hasCarFamily) return AssetKinds.Motorcycle;
        foreach (var k in carFamily)
            if (set.Contains(k)) return k;
        if (set.Contains(AssetKinds.Motorcycle)) return AssetKinds.Motorcycle;
        return null;
    }

    /// <summary>
    /// Returns the live sample case id, creating the sample set if needed.
    /// Null when the tenant has no allowed vehicle kinds — no orphan sample asset is created.
    /// Soft-deletes a previous sample when VehicleKinds is empty, or when the live sample's asset kind /
    /// RequestedServices no longer match the current offered profile (ARTE-20), then rebuilds if allowed.
    /// </summary>
    public static async Task<Guid?> EnsureSampleAsync(ArteDbContext db, Membership owner, IClock clock, CancellationToken ct)
    {
        var tenant = await db.Tenants.Where(t => t.Id == owner.TenantId)
            .Select(t => new { t.VehicleKinds, t.OfferedServiceKeys })
            .SingleAsync(ct);
        var kind = PickSampleAssetKind(tenant.VehicleKinds);

        var existing = await db.Cases.Where(c => c.IsSample).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);
        if (kind is null)
        {
            if (existing is not null)
                await SoftDeleteSamplesAsync(db, owner.UserId, clock, ct);
            return null;
        }

        var offeredServices = ServiceCatalog.CompatibleOfferedForAsset(tenant.OfferedServiceKeys, kind);
        var expectedRequested = offeredServices.Select(s => s.TitleFa).ToArray();
        if (existing is { } id)
        {
            var snap = await (
                from sampleCase in db.Cases
                where sampleCase.Id == id
                join a in db.Assets on sampleCase.AssetId equals a.Id
                select new { a.Kind, sampleCase.RequestedServices }
            ).FirstAsync(ct);
            var compatible = snap.Kind == kind
                && snap.RequestedServices.SequenceEqual(expectedRequested, StringComparer.Ordinal);
            if (compatible) return id;
            await SoftDeleteSamplesAsync(db, owner.UserId, clock, ct);
        }
        // Minimal behaviour when fewer than two compatible offered services: use only what exists;
        // do not invent unselected catalog rows or intake free-text services (ARTE-19).
        var requested = expectedRequested;
        var servicePhrase = requested.Length == 0
            ? null
            : string.Join("، ", requested);

        var now = clock.UtcNow;
        var tenantId = owner.TenantId;
        var workflow = await db.Workflows.AsNoTracking().Include(w => w.Stages).SingleAsync(w => w.IsDefault, ct);
        var stages = workflow.Stages.Where(s => s.IsActive).OrderBy(s => s.Order).ToList();
        var first = stages.First(s => !s.IsTerminal);
        var repairing = stages.FirstOrDefault(s => s.Key == "repairing") ?? first;

        // A soft-deleted earlier sample keeps its customer row; bring it back rather than clash on the mobile.
        var customer = await db.Customers.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter]).Include(c => c.Assets)
            .SingleOrDefaultAsync(c => c.Mobile == SampleMobile, ct);
        if (customer is null)
        {
            customer = new Customer { TenantId = tenantId, Mobile = SampleMobile, FullName = "مشتری نمونه", CreatedAt = now, UpdatedAt = now };
            db.Customers.Add(customer);
        }
        customer.IsSample = true;
        customer.DeletedAt = null;
        customer.DeletedBy = null;
        customer.Notes = "این مشتری برای آشنایی با برنامه ساخته شده است.";

        var moto = kind == AssetKinds.Motorcycle;
        var asset = new Asset
        {
            TenantId = tenantId, CustomerId = customer.Id, Kind = kind,
            Title = moto ? "هوندا CG 125" : "پژو ۲۰۶", Identifier = moto ? "123-45678" : "12ب345-11", CreatedAt = now,
            Attributes = JsonSerializer.SerializeToDocument(new Dictionary<string, string> { ["year"] = "1402", ["color"] = "قرمز" }),
        };
        db.Assets.Add(asset);

        var number = (await db.Database
            .SqlQuery<long>($"UPDATE \"Tenants\" SET \"LastCaseNumber\" = \"LastCaseNumber\" + 1 WHERE \"Id\" = {tenantId} RETURNING \"LastCaseNumber\" AS \"Value\"")
            .ToListAsync(ct)).Single();

        var opened = now.AddHours(-3);
        var c = new Case
        {
            TenantId = tenantId, Number = number, CustomerId = customer.Id, AssetId = asset.Id, WorkflowId = workflow.Id,
            StageId = repairing.Id, AssigneeId = owner.Id, IsSample = true, TrackingCode = Arte.Api.Tracking.TrackingCodes.New(),
            Request = servicePhrase is null
                ? "این پروندهٔ نمونه برای آشنایی با برنامه است."
                : $"مشتری این خدمات را خواسته است: {servicePhrase}.",
            ReportedProblems = ["صدای غیرعادی"],
            RequestedServices = requested,
            Diagnosis = servicePhrase is null
                ? "عیب‌یابی نمونه برای آموزش."
                : $"بررسی نمونه برای {servicePhrase}.",
            OdometerKm = 12_400, FuelLevel = 2, BodyStatus = "ok",
            // Tomorrow 14:00 Tehran (10:30 UTC); built in UTC because Postgres stores only UTC offsets.
            PromisedAt = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).AddDays(1).AddHours(10.5),
            OpenedAt = opened, StageEnteredAt = now.AddHours(-1), OpenedBy = owner.UserId,
        };
        db.Cases.Add(c);

        // Educational money rows stay on the existing CaseItem/Payment contracts — not catalog prices.
        var laborTitle = servicePhrase is null ? "اجرت نمونه" : $"اجرت نمونه ({servicePhrase})";
        db.CaseItems.AddRange(
            new CaseItem
            {
                TenantId = tenantId, CaseId = c.Id, Kind = ItemKinds.Part, Title = moto ? "روغن موتور ۱ لیتری" : "روغن موتور ۴ لیتری",
                UnitCostRials = 3_000_000, UnitPriceRials = 3_800_000, WarrantyDays = 0, UsedAt = now, AddedBy = owner.UserId, AddedAt = now, UpdatedAt = now,
            },
            new CaseItem
            {
                TenantId = tenantId, CaseId = c.Id, Kind = ItemKinds.Labor, Title = laborTitle,
                UnitPriceRials = 2_500_000, UsedAt = now, PerformedBy = owner.Id, AddedBy = owner.UserId, AddedAt = now, UpdatedAt = now,
            });
        db.Payments.Add(new Payment
        {
            TenantId = tenantId, CaseId = c.Id, CustomerId = customer.Id, AmountRials = 2_000_000, Method = PaymentMethods.Card,
            PaidAt = now.AddHours(-2), RecordedBy = owner.UserId, Note = "بیعانه",
        });

        void Event(string type, DateTimeOffset at, object data) => db.CaseEvents.Add(new CaseEvent
        {
            TenantId = tenantId, CaseId = c.Id, Type = type, ActorUserId = owner.UserId, OccurredAt = at,
            Data = JsonSerializer.SerializeToDocument(data, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
        });
        Event(CaseEventTypes.Opened, opened, new { c.Number, Stage = first.Name });
        Event(CaseEventTypes.StageChanged, now.AddHours(-1), new { From = first.Name, To = repairing.Name, Action = "شروع تعمیر" });
        await db.SaveChangesAsync(ct);
        return c.Id;
    }
}
