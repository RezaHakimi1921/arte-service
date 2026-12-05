using Arte.Core.Cases;

namespace Arte.Tests;

/// <summary>Pure services-summary mapping (ARTE-22) — no API / Docker.</summary>
public sealed class CaseServiceSummaryTests
{
    [Theory]
    [InlineData(CaseServiceStatuses.Registered, CaseServiceSummaryKeys.NotStarted)]
    [InlineData(CaseServiceStatuses.Ready, CaseServiceSummaryKeys.ReadyToStart)]
    [InlineData(CaseServiceStatuses.InProgress, CaseServiceSummaryKeys.InProgress)]
    [InlineData(CaseServiceStatuses.AwaitingReview, CaseServiceSummaryKeys.AwaitingReview)]
    [InlineData(CaseServiceStatuses.WaitingPart, CaseServiceSummaryKeys.Waiting)]
    [InlineData(CaseServiceStatuses.WaitingCustomer, CaseServiceSummaryKeys.Waiting)]
    [InlineData(CaseServiceStatuses.Paused, CaseServiceSummaryKeys.Waiting)]
    [InlineData(CaseServiceStatuses.ReturnedForFix, CaseServiceSummaryKeys.NeedsFix)]
    public void Per_status_bucket_matches_documented_map(string status, string bucket)
    {
        Assert.Equal(bucket, CaseServiceSummary.BucketForStatus(status));
    }

    [Fact]
    public void Waiting_and_returned_are_never_ready_for_delivery()
    {
        Assert.Equal(CaseServiceSummaryKeys.Waiting,
            CaseServiceSummary.Aggregate([CaseServiceStatuses.WaitingPart, CaseServiceStatuses.Approved]));
        Assert.Equal(CaseServiceSummaryKeys.NeedsFix,
            CaseServiceSummary.Aggregate([CaseServiceStatuses.ReturnedForFix, CaseServiceStatuses.InProgress]));
        Assert.NotEqual(CaseServiceSummaryKeys.ReadyForDelivery,
            CaseServiceSummary.Aggregate([CaseServiceStatuses.Paused]));
    }

    [Fact]
    public void Cancelled_excluded_all_approved_is_ready_for_delivery_not_delivered()
    {
        Assert.Equal(CaseServiceSummaryKeys.None, CaseServiceSummary.Aggregate(Array.Empty<string>()));
        Assert.Equal(CaseServiceSummaryKeys.None,
            CaseServiceSummary.Aggregate([CaseServiceStatuses.Cancelled]));
        Assert.Equal(CaseServiceSummaryKeys.ReadyForDelivery,
            CaseServiceSummary.Aggregate([CaseServiceStatuses.Approved, CaseServiceStatuses.Cancelled]));
        Assert.Equal(CaseServiceSummaryKeys.ReadyForDelivery,
            CaseServiceSummary.Aggregate([CaseServiceStatuses.Approved, CaseServiceStatuses.Approved]));
    }

    [Fact]
    public void Mixed_incomplete_picks_highest_priority_bucket()
    {
        Assert.Equal(CaseServiceSummaryKeys.AwaitingReview,
            CaseServiceSummary.Aggregate([
                CaseServiceStatuses.Registered,
                CaseServiceStatuses.InProgress,
                CaseServiceStatuses.AwaitingReview,
            ]));
        Assert.Equal(CaseServiceSummaryKeys.InProgress,
            CaseServiceSummary.Aggregate([
                CaseServiceStatuses.Approved,
                CaseServiceStatuses.Registered,
                CaseServiceStatuses.InProgress,
            ]));
    }

    [Fact]
    public void LabelFa_covers_every_summary_key()
    {
        foreach (var key in CaseServiceSummaryKeys.All)
            Assert.False(string.IsNullOrWhiteSpace(CaseServiceSummary.LabelFa(key)));
    }
}
