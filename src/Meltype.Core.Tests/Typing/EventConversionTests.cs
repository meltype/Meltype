// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion.Utility;
using Meltype.Input;
using static Meltype.DevTools.TypingHarness;

namespace Meltype.Tests;

public static class EventConversionTests
{
    // 同梱の表は催しの発表のたびに変わるので、日付で変わる候補は固定の表で確かめる
    private static readonly System.Collections.Immutable.ImmutableArray<EventConversion.Edition> Editions = EventConversion.Parse("""
        # コメント
        こみけ	C109	2026-12-29	2026-12-31	KEEP
        こみけ	C110	2027-08-14	2027-08-15	KEEP
        こみてぃあ comitia	COMITIA159	2027-03-14	2027-03-14
        としこし	年越し祭1	2027-12-31	2028-01-01
        """);

    private static List<string>? Candidates(string typed, int year, int month, int day) =>
        EventConversion.Candidates(typed, new DateOnly(year, month, day), Editions);

    [Fact]
    public static void BeforeTheOpeningDay_OffersTheEditionCountdownAndDates()
    {
        Assert.Equal(["C109", "C109まであと1日", "2026年12月29日(火)～12月31日(木)"], Candidates("こみけ", 2026, 12, 28));
        Assert.Equal(["COMITIA159", "COMITIA159まであと13日", "2027年3月14日(日)"], Candidates("comitia", 2027, 3, 1));
        Assert.Equal(["年越し祭1", "2027年12月31日(金)～2028年1月1日(土)"], Candidates("としこし", 2027, 12, 31));
    }

    [Fact]
    public static void CountdownStopsOnOpeningDayAndTheEditionChangesAfterTheLastDay()
    {
        foreach (var day in new[] { 29, 30, 31 })
            Assert.Equal(["C109", "2026年12月29日(火)～12月31日(木)"], Candidates("こみけ", 2026, 12, day));
        Assert.Equal(["C110", "C110まであと225日", "2027年8月14日(土)～8月15日(日)"], Candidates("こみけ", 2027, 1, 1));
        Assert.Null(Candidates("こみけ", 2027, 8, 16));
    }

    [Fact]
    public static void EditionName_OffersItsDatesAfterItEndedOnlyWhenKept()
    {
        Assert.Equal(["2026年12月29日(火)～12月31日(木)"], Candidates("c109", 2030, 1, 1));
        Assert.Null(Candidates("c111", 2030, 1, 1));
        Assert.Equal(["2027年3月14日(日)"], Candidates("comitia159", 2027, 3, 14));
        Assert.Null(Candidates("comitia159", 2027, 3, 15));
    }

    [Theory]
    [InlineData("c29")]
    [InlineData("C29")]
    public static void TypedEditionName_OffersItsDatesWithTheConvertKey(string typed)
    {
        var k = new Keyboard();
        k.Type(typed);
        k.Press(VirtualKeys.Convert);
        Assert.Equal(typed, k.Host.View!.Candidates[0]);
        Assert.Contains("1985年12月29日(日)", k.Host.View!.Candidates);
    }
}
