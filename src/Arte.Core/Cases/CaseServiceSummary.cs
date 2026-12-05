namespace Arte.Core.Cases;

/// <summary>
/// Display-only summary of case services (ARTE-22 owner decision).
/// Separate from operational <see cref="Case.StageId"/> — never writes Stage or auto-delivers.
/// </summary>
public static class CaseServiceSummaryKeys
{
    /// <summary>No non-cancelled service on the case.</summary>
    public const string None = "none";
    /// <summary>Every active service is still <see cref="CaseServiceStatuses.Registered"/>.</summary>
    public const string NotStarted = "not_started";
    /// <summary>At least one service is <see cref="CaseServiceStatuses.Ready"/>; none further along (except approved siblings).</summary>
    public const string ReadyToStart = "ready_to_start";
    /// <summary>Work is underway (<see cref="CaseServiceStatuses.InProgress"/>).</summary>
    public const string InProgress = "in_progress";
    /// <summary>
    /// Blocked / on hold: part wait, customer wait, or paused.
    /// Never treated as success or ready-for-delivery.
    /// </summary>
    public const string Waiting = "waiting";
    /// <summary>At least one service awaits supervisor review.</summary>
    public const string AwaitingReview = "awaiting_review";
    /// <summary>Approved work was returned for fix — not success.</summary>
    public const string NeedsFix = "needs_fix";
    /// <summary>
    /// Every non-cancelled service is approved. Case may be ready to deliver;
    /// does <em>not</em> mean Stage is delivered — delivery stays an explicit transition.
    /// </summary>
    public const string ReadyForDelivery = "ready_for_delivery";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        None, NotStarted, ReadyToStart, InProgress, Waiting, AwaitingReview, NeedsFix, ReadyForDelivery,
    };
}

/// <summary>
/// Maps <see cref="CaseServiceStatuses"/> → summary buckets and aggregates a case-level key.
/// </summary>
/// <remarks>
/// Per-service mapping (cancelled excluded from the set):
/// <list type="bullet">
/// <item><see cref="CaseServiceStatuses.Registered"/> → <see cref="CaseServiceSummaryKeys.NotStarted"/></item>
/// <item><see cref="CaseServiceStatuses.Ready"/> → <see cref="CaseServiceSummaryKeys.ReadyToStart"/></item>
/// <item><see cref="CaseServiceStatuses.InProgress"/> → <see cref="CaseServiceSummaryKeys.InProgress"/></item>
/// <item><see cref="CaseServiceStatuses.WaitingPart"/>, <see cref="CaseServiceStatuses.WaitingCustomer"/>,
///   <see cref="CaseServiceStatuses.Paused"/> → <see cref="CaseServiceSummaryKeys.Waiting"/> (not success)</item>
/// <item><see cref="CaseServiceStatuses.AwaitingReview"/> → <see cref="CaseServiceSummaryKeys.AwaitingReview"/></item>
/// <item><see cref="CaseServiceStatuses.ReturnedForFix"/> → <see cref="CaseServiceSummaryKeys.NeedsFix"/> (not success)</item>
/// <item><see cref="CaseServiceStatuses.Approved"/> → contributes only to the all-approved check</item>
/// </list>
/// Case aggregate: if no active services → none; if all active approved → ready_for_delivery;
/// otherwise the highest-priority incomplete bucket among active services
/// (needs_fix &gt; waiting &gt; awaiting_review &gt; in_progress &gt; ready_to_start &gt; not_started).
/// Unknown statuses are treated as in_progress (incomplete work), never as ready_for_delivery.
/// </remarks>
public static class CaseServiceSummary
{
    /// <summary>Priority for mixed incomplete services (higher = more urgent / less “done”).</summary>
    private static readonly Dictionary<string, int> IncompletePriority = new(StringComparer.Ordinal)
    {
        [CaseServiceSummaryKeys.NeedsFix] = 60,
        [CaseServiceSummaryKeys.Waiting] = 50,
        [CaseServiceSummaryKeys.AwaitingReview] = 40,
        [CaseServiceSummaryKeys.InProgress] = 30,
        [CaseServiceSummaryKeys.ReadyToStart] = 20,
        [CaseServiceSummaryKeys.NotStarted] = 10,
    };

    public static string? BucketForStatus(string status) => status switch
    {
        CaseServiceStatuses.Cancelled => null,
        CaseServiceStatuses.Registered => CaseServiceSummaryKeys.NotStarted,
        CaseServiceStatuses.Ready => CaseServiceSummaryKeys.ReadyToStart,
        CaseServiceStatuses.InProgress => CaseServiceSummaryKeys.InProgress,
        CaseServiceStatuses.AwaitingReview => CaseServiceSummaryKeys.AwaitingReview,
        CaseServiceStatuses.Approved => CaseServiceSummaryKeys.ReadyForDelivery, // per-service “done”; case uses all-approved rule
        CaseServiceStatuses.WaitingPart or CaseServiceStatuses.WaitingCustomer or CaseServiceStatuses.Paused
            => CaseServiceSummaryKeys.Waiting,
        CaseServiceStatuses.ReturnedForFix => CaseServiceSummaryKeys.NeedsFix,
        _ => CaseServiceSummaryKeys.InProgress,
    };

    public static string LabelFa(string summaryKey) => summaryKey switch
    {
        CaseServiceSummaryKeys.None => "بدون خدمت فعال",
        CaseServiceSummaryKeys.NotStarted => "خدمات هنوز شروع نشده",
        CaseServiceSummaryKeys.ReadyToStart => "خدمات آمادهٔ شروع",
        CaseServiceSummaryKeys.InProgress => "خدمات در حال انجام",
        CaseServiceSummaryKeys.Waiting => "خدمات در انتظار یا متوقف",
        CaseServiceSummaryKeys.AwaitingReview => "خدمات منتظر بررسی",
        CaseServiceSummaryKeys.NeedsFix => "خدمات نیازمند اصلاح",
        CaseServiceSummaryKeys.ReadyForDelivery => "خدمات تأیید شده — آمادهٔ تحویل",
        _ => "خلاصهٔ خدمات",
    };

    /// <summary>Case-level summary key from service status strings (cancelled ignored).</summary>
    public static string Aggregate(IEnumerable<string> serviceStatuses)
    {
        var active = serviceStatuses.Where(s => s != CaseServiceStatuses.Cancelled).ToList();
        if (active.Count == 0) return CaseServiceSummaryKeys.None;
        if (active.All(s => s == CaseServiceStatuses.Approved)) return CaseServiceSummaryKeys.ReadyForDelivery;

        var bestKey = CaseServiceSummaryKeys.NotStarted;
        var bestPri = -1;
        foreach (var status in active)
        {
            if (status == CaseServiceStatuses.Approved) continue;
            var bucket = BucketForStatus(status) ?? CaseServiceSummaryKeys.InProgress;
            if (bucket == CaseServiceSummaryKeys.ReadyForDelivery) continue;
            var pri = IncompletePriority.GetValueOrDefault(bucket, 30);
            if (pri > bestPri)
            {
                bestPri = pri;
                bestKey = bucket;
            }
        }
        return bestKey;
    }

    public static string Aggregate(IEnumerable<CaseService> services) =>
        Aggregate(services.Select(s => s.Status));
}
