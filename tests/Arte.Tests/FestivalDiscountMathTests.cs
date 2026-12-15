using Arte.Core.Licensing;

namespace Arte.Tests;

public sealed class FestivalDiscountMathTests
{
    [Fact]
    public void Cut_rounds_half_away_from_zero()
    {
        Assert.Equal(0, FestivalDiscount.CutRials(0, 50));
        Assert.Equal(1, FestivalDiscount.CutRials(2, 50));
        Assert.Equal(2, FestivalDiscount.CutRials(3, 50));
        Assert.Equal(40_000_000, FestivalDiscount.CutRials(80_000_000, 50));
        Assert.Equal(80_000_000, FestivalDiscount.CutRials(80_000_000, 100));
    }

    [Fact]
    public void Window_respects_unlimited_and_end()
    {
        var now = DateTimeOffset.Parse("2026-06-01T00:00:00Z");
        Assert.False(FestivalDiscount.WindowOpen(now, null, now.AddDays(1), false));
        Assert.False(FestivalDiscount.WindowOpen(now, 0, now.AddDays(1), false));
        Assert.True(FestivalDiscount.WindowOpen(now, 50, now.AddDays(1), false));
        Assert.False(FestivalDiscount.WindowOpen(now, 50, now, false));
        Assert.True(FestivalDiscount.WindowOpen(now, 50, now.AddMinutes(-1), true));
    }

    [Fact]
    public void Excluded_product_blocks_the_order()
    {
        Assert.True(FestivalDiscount.ProductExcluded(["core", "media_survey"], ["media_survey"]));
        Assert.False(FestivalDiscount.ProductExcluded(["core"], ["media_survey"]));
    }
}
