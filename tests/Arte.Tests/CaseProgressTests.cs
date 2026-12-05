using Arte.Core.Cases;

namespace Arte.Tests;

/// <summary>Pure case-progress average (ARTE-22 / doc 39 §13) — no API / Docker.</summary>
public sealed class CaseProgressTests
{
    private static CaseService S(short percent, string status = CaseServiceStatuses.InProgress) => new()
    {
        Title = "t", ProgressPercent = percent, Status = status,
    };

    [Fact]
    public void Average_of_0_50_100_is_50()
    {
        Assert.Equal(50m, CaseProgress.AveragePercent([S(0), S(50), S(100)]));
    }

    [Fact]
    public void Unstarted_registered_counts_as_zero_in_denominator()
    {
        Assert.Equal(50m, CaseProgress.AveragePercent([
            S(0, CaseServiceStatuses.Registered),
            S(100, CaseServiceStatuses.Approved),
        ]));
    }

    [Fact]
    public void Cancelled_is_excluded_from_average()
    {
        Assert.Equal(100m, CaseProgress.AveragePercent([
            S(100, CaseServiceStatuses.Approved),
            S(0, CaseServiceStatuses.Cancelled),
        ]));
    }

    [Fact]
    public void No_active_services_is_zero()
    {
        Assert.Equal(0m, CaseProgress.AveragePercent(Array.Empty<CaseService>()));
        Assert.Equal(0m, CaseProgress.AveragePercent([S(80, CaseServiceStatuses.Cancelled)]));
    }

    [Fact]
    public void Tuple_overload_matches_entity_average()
    {
        var rows = new (string, short)[]
        {
            (CaseServiceStatuses.Registered, 0),
            (CaseServiceStatuses.InProgress, 50),
            (CaseServiceStatuses.Cancelled, 99),
        };
        Assert.Equal(25m, CaseProgress.AveragePercent(rows));
    }
}
