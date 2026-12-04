using System.Globalization;
using Arte.Core.Common;

namespace Arte.Tests;

/// <summary>
/// Regression for UI↔API date contract: the staff form picks Jalali days but the API stores/returns
/// Gregorian ISO (YYYY-MM-DD). Fixtures must stay aligned with <c>web/src/jalali.ts</c> (jalaali family)
/// and <see cref="PersianCalendar"/> on the server.
/// </summary>
public sealed class JalaliDateContractTests
{
    private static readonly PersianCalendar Calendar = new();

    private static DateOnly JalaliDay(int year, int month, int day) =>
        DateOnly.FromDateTime(Calendar.ToDateTime(year, month, day, 0, 0, 0, 0));

    /// <summary>Known pairs the JalaliDateField must emit (and formatJalaliDate must reverse-display).</summary>
    public static TheoryData<int, int, int, string> KnownJalaliToGregorianIso => new()
    {
        { 1404, 1, 1, "2025-03-21" },
        { 1404, 1, 11, "2025-03-31" },
        { 1404, 10, 1, "2025-12-22" },
        { 1403, 12, 30, "2025-03-20" }, // 1403 leap → Esfand 30
        { 1402, 12, 29, "2024-03-19" }, // non-leap Esfand 29
    };

    [Theory]
    [MemberData(nameof(KnownJalaliToGregorianIso))]
    public void Jalali_day_maps_to_stable_gregorian_iso(int jy, int jm, int jd, string expectedIso)
    {
        var day = JalaliDay(jy, jm, jd);
        Assert.Equal(expectedIso, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

        var (y, m, d) = Jalali.Parts(day);
        Assert.Equal(jy, y);
        Assert.Equal(jm, m);
        Assert.Equal(jd, d);

        Assert.Equal(day, Jalali.Date(jy, jm, jd));
    }

    [Fact]
    public void Jalali_helpers_match_persian_calendar_for_today_tehran()
    {
        var today = Jalali.ToTehranDate(DateTimeOffset.UtcNow);
        var (y, m, d) = Jalali.Parts(today);
        Assert.Equal(today, Jalali.Date(y, m, d));
        Assert.InRange(Jalali.DaysInMonth(y, m), 29, 31);
    }
}
