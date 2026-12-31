using Arte.Api.Security;
using Arte.Api.Surveys;
using Arte.Core.Billing;
using Arte.Core.Cases;
using Arte.Core.Data;
using Arte.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Reports;

/// <summary>
/// Report hub (plan 50, phases 3–5). The older summary and workshop routes stay.
/// Purchase price and profit: the owner and a senior with report access (Membership.SeesCost). Staff pay stays visible to anyone with reports.view,
/// including the supervisor.
/// </summary>
public static class ReportV2Endpoints
{
    public static void MapReportV2(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/reports/overview", OverviewAsync).RequirePermission(Permissions.ReportsView);
        app.MapGet("/api/v1/reports/profit", ProfitAsync).RequirePermission(Permissions.ReportsView);
        app.MapGet("/api/v1/reports/losses", LossesAsync).RequirePermission(Permissions.ReportsView);
        app.MapGet("/api/v1/reports/work", WorkAsync).RequirePermission(Permissions.ReportsView);
        app.MapGet("/api/v1/reports/satisfaction", SatisfactionAsync).RequirePermission(Permissions.ReportsView);
        app.MapGet("/api/v1/reports/acquisition", AcquisitionAsync).RequirePermission(Permissions.ReportsView);
        app.MapGet("/api/v1/reports/deposits", DepositsAsync).RequirePermission(Permissions.ReportsView);
    }

    private static async Task<IResult> OverviewAsync(DateTimeOffset from, DateTimeOffset to, ArteDbContext db, RequestUser me, CancellationToken ct)
    {
        if (!ReportPeriod.TryNormalize(from, to, out from, out to, out var rangeError)) return rangeError!;
        var owner = SeesCost(me);
        var bundle = await LoadProfitAsync(db, from, to, ct);
        var openCount = await (
            from c in db.Cases
            join s in db.Stages on c.StageId equals s.Id
            where !s.IsTerminal && !c.IsSample
            select c.Id).CountAsync(ct);
        var deliveredIds = bundle.Sales.DeliveredCaseIds.ToList();
        var servicesCount = deliveredIds.Count == 0
            ? 0
            : await db.CaseServices.CountAsync(s => deliveredIds.Contains(s.CaseId) && s.Status != CaseServiceStatuses.Cancelled, ct);
        var survey = await SurveyEndpoints.BuildPeriodAsync(db, me.RequiredMembership.TenantId, from, to, ct);
        var losses = await LoadLossesAsync(db, from, to, bundle.Lines, ct);
        var profit = bundle.Profit;

        return Results.Ok(new
        {
            From = from, To = to,
            Profit = owner ? new
            {
                ApproximateProfitRials = profit.ApproximateProfitRials,
                SalesRials = profit.SalesRials,
                CostsRials = profit.PartsCostRials + profit.StaffPayRials + profit.ShopLossRials,
            } : null,
            Work = new { DeliveredCount = deliveredIds.Count, ServicesCount = servicesCount, OpenCount = openCount },
            Satisfaction = survey.Enabled ? new
            {
                SatisfiedPercent = survey.SatisfiedPercent,
                Average = survey.Average,
                LowUnanswered = survey.LowUnanswered,
                ResponseRatePercent = survey.ResponseRatePercent,
            } : null,
            Losses = new
            {
                TotalRials = losses.ShopLossCountedRials + (owner ? losses.CompensationCostRials : 0),
                CustomerDamageCount = losses.Damages.Count,
                ShopLossCount = losses.ShopLosses.Count(l => !l.LinkedToCompensation),
                CompensationCount = losses.CompensationLines.Count,
                ReturnCount = losses.Returns.Count,
            },
            ReceivedRials = await ReportPeriod.ReceivedAsync(db, from, to, ct),
            ReceivablesRials = await ReportPeriod.ReceivablesAsync(db, ct),
        });
    }

    private static async Task<IResult> ProfitAsync(DateTimeOffset from, DateTimeOffset to, int? page, int? pageSize, ArteDbContext db, RequestUser me, CancellationToken ct)
    {
        if (!ReportPeriod.TryNormalize(from, to, out from, out to, out var rangeError)) return rangeError!;
        var owner = SeesCost(me);
        var (p, size) = ReportPeriod.Page(page, pageSize);
        var bundle = await LoadProfitAsync(db, from, to, ct);
        var profit = bundle.Profit;
        var names = await CustomerNamesAsync(db, bundle.CaseMeta.Values.Select(c => c.CustomerId), ct);
        var rows = bundle.CaseMeta.Values
            .Select(c =>
            {
                var slice = PeriodProfit.ForCase(bundle.Lines.Where(i => i.CaseId == c.Id));
                return new
                {
                    c.Id, c.Number,
                    Customer = names.GetValueOrDefault(c.CustomerId),
                    SalesRials = slice.SalesRials,
                    CostRials = owner ? slice.CostRials : (long?)null,
                    ProfitRials = owner ? slice.ProfitRials : (long?)null,
                    SortProfit = slice.ProfitRials,
                };
            })
            .OrderBy(r => r.SortProfit).ThenBy(r => r.Number)
            .ToList();
        var pageRows = rows.Skip((p - 1) * size).Take(size).Select(r => new
        {
            CaseId = r.Id, r.Number, r.Customer, r.SalesRials, r.CostRials, r.ProfitRials,
        }).ToList();

        return Results.Ok(new
        {
            From = from, To = to,
            Note = PeriodProfit.FixedCostsNote,
            SalesRials = profit.SalesRials,
            LaborAndServicesRials = profit.LaborAndServicesRials,
            PartsSalesRials = profit.PartsSalesRials,
            PartsCostRials = owner ? profit.PartsCostRials : (long?)null,
            GrossProfitRials = owner ? profit.GrossProfitRials : (long?)null,
            StaffPayRials = profit.StaffPayRials,
            ShopLossRials = profit.ShopLossRials,
            ApproximateProfitRials = owner ? profit.ApproximateProfitRials : (long?)null,
            MissingPurchasePriceCount = owner ? profit.MissingPurchasePriceCount : (int?)null,
            DiscountRials = profit.DiscountRials,
            Cases = new { Total = rows.Count, Page = p, PageSize = size, Items = pageRows },
        });
    }

    /// <summary>New customers and first-delivery sales of the period, by how they found the shop.</summary>
    private static async Task<IResult> AcquisitionAsync(DateTimeOffset from, DateTimeOffset to, ArteDbContext db, CancellationToken ct)
    {
        if (!ReportPeriod.TryNormalize(from, to, out from, out to, out var rangeError)) return rangeError!;
        var added = await db.Customers.AsNoTracking()
            .Where(c => !c.IsSample && c.CreatedAt >= from && c.CreatedAt < to)
            .GroupBy(c => c.AcquisitionSource)
            .Select(g => new { Source = g.Key, Count = g.Count() })
            .ToListAsync(ct);
        var sales = await ReportPeriod.SalesAsync(db, from, to, ct);
        var caseIds = sales.Lines.Select(l => l.CaseId).Distinct().ToList();
        var sourceByCase = await (
            from c in db.Cases.AsNoTracking()
            join cu in db.Customers.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter]) on c.CustomerId equals cu.Id
            where c.DeletedAt == null && caseIds.Contains(c.Id)
            select new { c.Id, cu.AcquisitionSource }).ToDictionaryAsync(x => x.Id, x => x.AcquisitionSource, ct);
        // Same sales figure as the sales report: line totals after line discounts.
        var salesBySource = sales.Lines.Where(l => sourceByCase.ContainsKey(l.CaseId))
            .GroupBy(l => sourceByCase[l.CaseId] ?? "")
            .ToDictionary(g => g.Key, g => PeriodProfit.Compute(g.ToList(), 0, 0).SalesRials);
        var countBySource = added.ToDictionary(x => x.Source ?? "", x => x.Count);
        var items = countBySource.Keys.Union(salesBySource.Keys)
            .Select(k => new
            {
                Source = k.Length == 0 ? null : k,
                Customers = countBySource.GetValueOrDefault(k),
                SalesRials = salesBySource.GetValueOrDefault(k),
            })
            .OrderByDescending(x => x.Customers).ThenByDescending(x => x.SalesRials)
            .ToList();
        return Results.Ok(new { From = from, To = to, Items = items });
    }

    /// <summary>Money received before the vehicle was first delivered (بیعانه).</summary>
    private static async Task<IResult> DepositsAsync(DateTimeOffset from, DateTimeOffset to, ArteDbContext db, RequestUser me, CancellationToken ct)
    {
        if (!SeesCost(me)) return Results.Problem(statusCode: 403, title: "دسترسی لازم را ندارید.");
        if (!ReportPeriod.TryNormalize(from, to, out from, out to, out var rangeError)) return rangeError!;
        var rows = await (
            from p in db.Payments.AsNoTracking()
            join c in db.Cases on p.CaseId equals c.Id
            where p.PaidAt >= @from && p.PaidAt < to && c.DeletedAt == null && !c.IsSample
                  && (c.FirstDeliveredAt == null || p.PaidAt < c.FirstDeliveredAt)
            orderby p.PaidAt descending
            select new { CaseId = c.Id, c.Number, c.CustomerId, p.AmountRials, p.PaidAt, Delivered = c.FirstDeliveredAt != null })
            .ToListAsync(ct);
        var names = await CustomerNamesAsync(db, rows.Select(r => r.CustomerId), ct);
        return Results.Ok(new
        {
            From = from, To = to,
            TotalRials = rows.Sum(r => r.AmountRials),
            Items = rows.Take(200).Select(r => new
            {
                r.CaseId, r.Number, Customer = names.GetValueOrDefault(r.CustomerId), r.AmountRials, r.PaidAt, r.Delivered,
            }),
        });
    }

    private static async Task<IResult> LossesAsync(DateTimeOffset from, DateTimeOffset to, ArteDbContext db, RequestUser me, CancellationToken ct)
    {
        if (!ReportPeriod.TryNormalize(from, to, out from, out to, out var rangeError)) return rangeError!;
        var owner = SeesCost(me);
        var sales = await ReportPeriod.SalesAsync(db, from, to, ct);
        var losses = await LoadLossesAsync(db, from, to, sales.Lines, ct);
        var caseIds = losses.Damages.Select(d => d.CaseId)
            .Concat(losses.ShopLosses.Where(l => l.CaseId != null).Select(l => l.CaseId!.Value))
            .Concat(losses.CompensationLines.Select(i => i.CaseId))
            .Concat(losses.Returns.Select(r => r.Id))
            .Distinct().ToList();
        var cases = caseIds.Count == 0
            ? new Dictionary<Guid, (long Number, Guid CustomerId)>()
            : await db.Cases.AsNoTracking().Where(c => caseIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, c => (c.Number, c.CustomerId), ct);
        var names = await CustomerNamesAsync(db, cases.Values.Select(c => c.CustomerId), ct);
        var memberIds = losses.ShopLosses.Select(l => l.ResponsibleMembershipId)
            .Concat(losses.WarrantyBonuses.Select(b => b.MembershipId)).Distinct().ToList();
        var memberNames = memberIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Memberships.AsNoTracking().Include(m => m.User).Where(m => memberIds.Contains(m.Id))
                .ToDictionaryAsync(m => m.Id, m => m.DisplayName ?? m.User!.Mobile, ct);

        var credits = await CompensationCreditsAsync(db, losses.Damages.Select(d => d.Id).ToList(), ct);
        var damageRows = losses.Damages.Select(d =>
        {
            cases.TryGetValue(d.CaseId, out var c);
            var compensated = credits.GetValueOrDefault(d.Id);
            return new
            {
                d.Id, d.CaseId, Number = c.Number, Customer = names.GetValueOrDefault(c.CustomerId),
                PledgedRials = d.AmountRials, CompensatedRials = compensated,
                RemainingRials = Math.Max(0, d.AmountRials - compensated), d.CreatedAt,
            };
        }).ToList();

        var shopRows = losses.ShopLosses.Select(l =>
        {
            long? number = l.CaseId is { } id && cases.TryGetValue(id, out var c) ? c.Number : l.CaseNumber;
            return new
            {
                l.Id, l.CaseId, Number = number, l.AmountRials, l.CreatedAt, l.InternalNote,
                ResponsibleMembershipId = l.ResponsibleMembershipId,
                ResponsibleName = memberNames.GetValueOrDefault(l.ResponsibleMembershipId),
                l.LinkedToCompensation,
            };
        }).OrderBy(x => x.CreatedAt).ToList();

        var compRows = losses.CompensationLines.Select(i =>
        {
            cases.TryGetValue(i.CaseId, out var c);
            return new
            {
                i.Id, i.CaseId, Number = c.Number, i.Title,
                CostRials = owner ? i.LineCostRials : (long?)null,
            };
        }).ToList();

        return Results.Ok(new
        {
            From = from, To = to,
            PledgedIsNotShopLoss = true,
            CustomerDamages = new
            {
                Count = damageRows.Count,
                PledgedRials = damageRows.Sum(d => d.PledgedRials),
                CompensatedRials = damageRows.Sum(d => d.CompensatedRials),
                RemainingRials = damageRows.Sum(d => d.RemainingRials),
                Items = damageRows,
            },
            CompensationCost = new
            {
                TotalRials = owner ? losses.CompensationCostRials : (long?)null,
                Items = compRows,
            },
            ShopLosses = new
            {
                CountedInProfitRials = losses.ShopLossCountedRials,
                ListedRials = shopRows.Sum(x => x.AmountRials),
                ByResponsible = shopRows.Where(x => !x.LinkedToCompensation)
                    .GroupBy(x => new { x.ResponsibleMembershipId, x.ResponsibleName })
                    .Select(g => new { g.Key.ResponsibleMembershipId, g.Key.ResponsibleName, AmountRials = g.Sum(x => x.AmountRials), Count = g.Count() })
                    .OrderByDescending(x => x.AmountRials).ToList(),
                Items = shopRows,
            },
            Warranty = new
            {
                ReturnedCount = losses.Returns.Count,
                PayRials = losses.WarrantyPayRials,
                Returns = losses.Returns.Select(r => new
                {
                    CaseId = r.Id, r.Number, Customer = names.GetValueOrDefault(r.CustomerId),
                    r.ReturnReason, r.ReturnMarkedAt,
                }),
                Bonuses = losses.WarrantyBonuses.Select(b => new
                {
                    b.Id, b.MembershipId, Name = memberNames.GetValueOrDefault(b.MembershipId),
                    b.AmountRials, b.CaseId, b.Title,
                }),
            },
        });
    }

    private static async Task<IResult> WorkAsync(DateTimeOffset from, DateTimeOffset to, ArteDbContext db, RequestUser me, CancellationToken ct)
    {
        if (!ReportPeriod.TryNormalize(from, to, out from, out to, out var rangeError)) return rangeError!;
        var sales = await ReportPeriod.SalesAsync(db, from, to, ct);
        var opened = (await db.Cases.AsNoTracking()
            .Where(c => !c.IsSample && c.OpenedAt >= from && c.OpenedAt < to)
            .OrderByDescending(c => c.OpenedAt)
            .Select(c => new { c.Id, c.Number, c.CustomerId, At = (DateTimeOffset?)c.OpenedAt })
            .ToListAsync(ct)).Select(c => new CaseRow(c.Id, c.Number, c.CustomerId, c.At, null)).ToList();
        var deliveredIds = sales.DeliveredCaseIds.ToList();
        var delivered = deliveredIds.Count == 0
            ? []
            : (await db.Cases.AsNoTracking().Where(c => deliveredIds.Contains(c.Id))
                .OrderByDescending(c => c.FirstDeliveredAt)
                .Select(c => new { c.Id, c.Number, c.CustomerId, At = c.FirstDeliveredAt })
                .ToListAsync(ct)).Select(c => new CaseRow(c.Id, c.Number, c.CustomerId, c.At, null)).ToList();
        var open = (await (
            from c in db.Cases.AsNoTracking()
            join s in db.Stages.AsNoTracking() on c.StageId equals s.Id
            where !c.IsSample && !s.IsTerminal
            orderby c.OpenedAt descending
            select new { c.Id, c.Number, c.CustomerId, At = (DateTimeOffset?)c.OpenedAt, s.Name }).ToListAsync(ct))
            .Select(c => new CaseRow(c.Id, c.Number, c.CustomerId, c.At, c.Name)).ToList();
        var returned = (await db.Cases.AsNoTracking()
            .Where(c => !c.IsSample && c.ReturnMarkedAt >= from && c.ReturnMarkedAt < to)
            .OrderByDescending(c => c.ReturnMarkedAt)
            .Select(c => new { c.Id, c.Number, c.CustomerId, At = c.ReturnMarkedAt, c.ReturnReason })
            .ToListAsync(ct)).Select(c => new CaseRow(c.Id, c.Number, c.CustomerId, c.At, c.ReturnReason)).ToList();
        var cancelledIds = await db.CaseEvents.AsNoTracking()
            .Where(e => e.Type == CaseEventTypes.Cancelled && e.OccurredAt >= from && e.OccurredAt < to)
            .Select(e => e.CaseId).Distinct().ToListAsync(ct);
        var cancelled = cancelledIds.Count == 0
            ? []
            : (await db.Cases.AsNoTracking().Where(c => cancelledIds.Contains(c.Id) && !c.IsSample)
                .Select(c => new { c.Id, c.Number, c.CustomerId, At = c.ClosedAt })
                .ToListAsync(ct)).Select(c => new CaseRow(c.Id, c.Number, c.CustomerId, c.At, null)).ToList();

        var services = deliveredIds.Count == 0
            ? []
            : await db.CaseServices.AsNoTracking()
                .Where(s => deliveredIds.Contains(s.CaseId) && s.Status != CaseServiceStatuses.Cancelled)
                .Select(s => new { s.Id, s.CaseId, s.Title }).ToListAsync(ct);
        var serviceIds = services.Select(s => s.Id).ToList();
        var performers = serviceIds.Count == 0
            ? []
            : await db.CaseServicePerformers.AsNoTracking()
                .Where(p => serviceIds.Contains(p.CaseServiceId) && p.VoidedAt == null)
                .Select(p => new { p.CaseServiceId, p.MembershipId }).ToListAsync(ct);
        var performersByService = performers.GroupBy(p => p.CaseServiceId).ToDictionary(g => g.Key, g => g.Select(x => x.MembershipId).ToHashSet());

        var billable = sales.Lines.Where(i => i.Billable).ToList();
        var byService = services.GroupBy(s => s.Title).Select(g =>
        {
            var ids = g.Select(s => s.Id).ToHashSet();
            return new
            {
                Title = g.Key,
                Count = g.Count(),
                SalesRials = billable.Where(i => i.CaseServiceId is { } sid && ids.Contains(sid)).Sum(i => i.LineTotalRials),
                CaseIds = g.Select(s => s.CaseId).Distinct().ToList(),
            };
        }).OrderByDescending(x => x.Count).ThenByDescending(x => x.SalesRials).ToList();

        var payRows = (await StaffPayCalculator.BuildAsync(db, from, to, ct)).ToDictionary(r => r.MembershipId);
        var survey = await SurveyEndpoints.BuildPeriodAsync(db, me.RequiredMembership.TenantId, from, to, ct);
        var surveyByMember = survey.Staff.ToDictionary(s => s.MembershipId);
        var members = await db.Memberships.AsNoTracking().Include(m => m.User).OrderBy(m => m.CreatedAt).ToListAsync(ct);
        var byStaff = members.Select(m =>
        {
            var serviceCount = services.Count(s => performersByService.TryGetValue(s.Id, out var who) && who.Contains(m.Id));
            var casesDone = services.Where(s => performersByService.TryGetValue(s.Id, out var who) && who.Contains(m.Id))
                .Select(s => s.CaseId).Distinct().ToList();
            payRows.TryGetValue(m.Id, out var row);
            surveyByMember.TryGetValue(m.Id, out var sat);
            return new
            {
                MembershipId = m.Id,
                Name = m.DisplayName ?? m.User!.Mobile,
                m.Role,
                CompletedServices = serviceCount,
                CompletedCases = casesDone.Count,
                CaseIds = casesDone,
                SurveyResponses = sat?.Responses ?? 0,
                AverageScore = sat?.Average,
                SatisfiedPercent = sat?.SatisfiedPercent,
                IncomeRials = row?.IncomeRials ?? 0,
                CommissionRials = row?.CommissionRials ?? 0,
                FixedSalaryRials = row?.FixedSalaryRials ?? 0,
                BonusRials = row?.BonusRials ?? 0,
                DeductionRials = row?.DeductionRials ?? 0,
            };
        }).Where(x => x.CompletedServices > 0 || x.SurveyResponses > 0 || x.IncomeRials != 0 || x.CommissionRials != 0 || x.BonusRials != 0 || x.DeductionRials != 0)
            .OrderByDescending(x => x.CompletedServices).ThenBy(x => x.Name).ToList();

        var reported = (await db.Cases.AsNoTracking().Where(c => c.OpenedAt >= from && c.OpenedAt < to && !c.IsSample).Select(c => c.ReportedProblems).ToListAsync(ct))
            .SelectMany(x => x).GroupBy(x => x).Select(g => new { Title = g.Key, Count = g.Count() }).OrderByDescending(x => x.Count).Take(10).ToList();
        var found = (await db.CaseFindings.AsNoTracking().Where(f => f.CreatedAt >= from && f.CreatedAt < to).Select(f => f.Title).ToListAsync(ct))
            .GroupBy(t => t).Select(g => new { Title = g.Key, Count = g.Count() }).OrderByDescending(x => x.Count).Take(10).ToList();

        var names = await CustomerNamesAsync(db, opened.Concat(delivered).Concat(open).Concat(returned).Concat(cancelled).Select(c => c.CustomerId), ct);
        object Shape(IReadOnlyList<CaseRow> rows) => new
        {
            Total = rows.Count,
            Items = rows.Select(r => new { CaseId = r.Id, r.Number, Customer = names.GetValueOrDefault(r.CustomerId), At = r.At, r.Detail }),
        };

        return Results.Ok(new
        {
            From = from, To = to,
            Opened = opened.Count, Delivered = delivered.Count, Open = open.Count, Returned = returned.Count, Cancelled = cancelled.Count,
            OpenedCases = Shape(opened), DeliveredCases = Shape(delivered), OpenCases = Shape(open),
            ReturnedCases = Shape(returned), CancelledCases = Shape(cancelled),
            ByService = byService, ByStaff = byStaff,
            ReportedProblems = reported, FoundProblems = found,
        });
    }

    private static async Task<IResult> SatisfactionAsync(DateTimeOffset from, DateTimeOffset to, ArteDbContext db, RequestUser me, CancellationToken ct)
    {
        if (!ReportPeriod.TryNormalize(from, to, out from, out to, out var rangeError)) return rangeError!;
        var survey = await SurveyEndpoints.BuildPeriodAsync(db, me.RequiredMembership.TenantId, from, to, ct);
        return Results.Ok(new
        {
            From = from, To = to,
            survey.Enabled, survey.Sent, survey.Responses, survey.ResponseRatePercent,
            survey.Average, survey.SatisfiedPercent, survey.LowUnanswered,
            survey.Distribution, survey.Questions, survey.Staff, survey.Low,
        });
    }

    private static bool SeesCost(RequestUser me) => me.RequiredMembership.SeesCost;

    private sealed record ProfitBundle(PeriodSales Sales, IReadOnlyList<CaseItem> Lines, PeriodProfit.Result Profit, Dictionary<Guid, CaseMeta> CaseMeta);
    private sealed record CaseMeta(Guid Id, long Number, Guid CustomerId);

    private static async Task<ProfitBundle> LoadProfitAsync(ArteDbContext db, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var sales = await ReportPeriod.SalesAsync(db, from, to, ct);
        var pay = await StaffPayCalculator.BuildAsync(db, from, to, ct);
        var staffPay = pay.Sum(r => r.IncomeRials);
        var lossSlices = await StaffPayCalculator.LossesInRangeAsync(db, from, to, ct);
        var linked = await ReportPeriod.CompensationLossIdsAsync(db, ct);
        var shopLoss = lossSlices.Where(l => !linked.Contains(l.Id)).Sum(l => l.AmountRials);
        var profit = PeriodProfit.Compute(sales.Lines, staffPay, shopLoss);
        var caseIds = sales.Lines.Select(i => i.CaseId).Distinct().ToList();
        var meta = caseIds.Count == 0
            ? new Dictionary<Guid, CaseMeta>()
            : await db.Cases.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter]).AsNoTracking()
                .Where(c => caseIds.Contains(c.Id) && !c.IsSample)
                .Select(c => new CaseMeta(c.Id, c.Number, c.CustomerId))
                .ToDictionaryAsync(c => c.Id, ct);
        return new ProfitBundle(sales, sales.Lines, profit, meta);
    }

    private sealed record LossBundle(
        List<CustomerDamageReport> Damages,
        List<ShopLossView> ShopLosses,
        List<CaseItem> CompensationLines,
        long CompensationCostRials,
        long ShopLossCountedRials,
        List<ReturnView> Returns,
        long WarrantyPayRials,
        List<WarrantyBonusView> WarrantyBonuses);

    private sealed record ShopLossView(Guid Id, Guid ResponsibleMembershipId, long AmountRials, DateTimeOffset CreatedAt, Guid? CaseId, long? CaseNumber, string? InternalNote, bool LinkedToCompensation);
    private sealed record ReturnView(Guid Id, long Number, Guid CustomerId, string? ReturnReason, DateTimeOffset? ReturnMarkedAt);
    private sealed record WarrantyBonusView(Guid Id, Guid MembershipId, long AmountRials, Guid? CaseId, string Title);

    private static async Task<LossBundle> LoadLossesAsync(ArteDbContext db, DateTimeOffset from, DateTimeOffset to, IReadOnlyList<CaseItem> periodLines, CancellationToken ct)
    {
        var damages = await db.CustomerDamageReports.AsNoTracking()
            .Where(d => d.VoidedAt == null && d.CreatedAt >= from && d.CreatedAt < to)
            .OrderByDescending(d => d.CreatedAt).ToListAsync(ct);
        var linked = await ReportPeriod.CompensationLossIdsAsync(db, ct);
        var slices = await StaffPayCalculator.LossesInRangeAsync(db, from, to, ct);
        var shop = slices.Select(l => new ShopLossView(l.Id, l.ResponsibleMembershipId, l.AmountRials, l.CreatedAt, l.CaseId, l.CaseNumber, l.InternalNote, linked.Contains(l.Id))).ToList();
        var compensation = periodLines.Where(i => i.Billable && i.CustomerDamageId != null && i.Kind == ItemKinds.Part).ToList();
        var returns = await db.Cases.AsNoTracking()
            .Where(c => !c.IsSample && c.ReturnMarkedAt >= from && c.ReturnMarkedAt < to)
            .Select(c => new ReturnView(c.Id, c.Number, c.CustomerId, c.ReturnReason, c.ReturnMarkedAt))
            .ToListAsync(ct);
        var pay = await StaffPayCalculator.BuildAsync(db, from, to, ct);
        var bonuses = pay.SelectMany(r => r.Bonuses.Where(b => b.VoidedAt == null && b.Kind == StaffBonusKinds.Warranty)
            .Select(b => new WarrantyBonusView(b.Id, r.MembershipId, b.AmountRials, b.CaseId, b.Title))).ToList();
        return new LossBundle(
            damages, shop, compensation, compensation.Sum(i => i.LineCostRials),
            shop.Where(l => !l.LinkedToCompensation).Sum(l => l.AmountRials),
            returns, bonuses.Sum(b => b.AmountRials), bonuses);
    }

    private static async Task<Dictionary<Guid, long>> CompensationCreditsAsync(ArteDbContext db, List<Guid> damageIds, CancellationToken ct)
    {
        if (damageIds.Count == 0) return [];
        var rows = await db.CaseItems.AsNoTracking()
            .Where(i => i.CustomerDamageId != null && damageIds.Contains(i.CustomerDamageId.Value) && i.Status == ItemStatuses.Used)
            .Select(i => new { Id = i.CustomerDamageId!.Value, i.CompensationCreditRials })
            .ToListAsync(ct);
        return rows.GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.Sum(x => x.CompensationCreditRials));
    }

    private static async Task<Dictionary<Guid, string?>> CustomerNamesAsync(ArteDbContext db, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        if (list.Count == 0) return [];
        return await db.Customers.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter]).AsNoTracking()
            .Where(c => list.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => (string?)c.FullName, ct);
    }

    private sealed record CaseRow(Guid Id, long Number, Guid CustomerId, DateTimeOffset? At, string? Detail);
}
