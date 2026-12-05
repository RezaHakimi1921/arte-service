namespace Arte.Core.Cases;

/// <summary>
/// Case-level progress derived from service lines (doc 39 §13 / doc 40).
/// Equal arithmetic mean of non-cancelled services; not-started services count as 0%; no services → 0.
/// </summary>
public static class CaseProgress
{
    /// <summary>
    /// Mean of <see cref="CaseService.ProgressPercent"/> over non-cancelled, non-deleted services.
    /// Soft-deleted rows must already be excluded by the caller (or query filter). Cancelled are excluded here.
    /// </summary>
    public static decimal AveragePercent(IEnumerable<CaseService> services)
    {
        var active = services.Where(s => s.Status != CaseServiceStatuses.Cancelled).ToList();
        if (active.Count == 0) return 0m;
        return active.Average(s => (decimal)s.ProgressPercent);
    }

    /// <summary>Same as <see cref="AveragePercent"/> when only status + percent pairs are available.</summary>
    public static decimal AveragePercent(IEnumerable<(string Status, short ProgressPercent)> rows)
    {
        var active = rows.Where(r => r.Status != CaseServiceStatuses.Cancelled).ToList();
        if (active.Count == 0) return 0m;
        return active.Average(r => (decimal)r.ProgressPercent);
    }
}
