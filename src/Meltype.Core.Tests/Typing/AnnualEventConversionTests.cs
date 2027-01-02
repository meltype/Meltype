// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Globalization;
using Meltype.Input;
using static Meltype.DevTools.TypingHarness;

namespace Meltype.Tests;

public static class AnnualEventConversionTests
{
    private static DateTime Day(string date) => DateTime.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static IReadOnlyList<string> Candidates(string typed, DateTime now)
    {
        var k = new Keyboard(now: () => now);
        k.Type(typed);
        k.Press(VirtualKeys.Convert);
        return k.Host.View?.Candidates ?? [];
    }

    [Theory]
    [InlineData("kurisumasu", "クリスマスまであと14日")]
    [InlineData("christmas", "クリスマスまであと14日")]
    [InlineData("shougatsu", "正月まであと21日")]
    [InlineData("barentain", "バレンタインまであと65日")]
    [InlineData("howaitode-", "ホワイトデーまであと93日")]
    public static void EventName_OffersTheDaysLeftAfterTheOrdinaryCandidates(string typed, string expected)
    {
        // 日付だけで数えるので、日付が変わる直前でも 1 日減らない
        var candidates = Candidates(typed, Day("2026-12-11").AddHours(23).AddMinutes(59));
        Assert.Contains(expected, candidates);
        Assert.NotEqual(expected, candidates[0]);
    }

    /// <summary>当日と、その前日・翌日で、次の回が正しく選ばれる。日付は内閣府・国立天文台などの公表と暦の規則による。</summary>
    [Theory]
    [InlineData("seijinnnohi", "成人の日", "2027-01-11")]
    [InlineData("uminohi", "海の日", "2027-07-19")]
    [InlineData("supo-tunohi", "スポーツの日", "2027-10-11")]
    [InlineData("shunnbunnnohi", "春分の日", "2027-03-21")]
    [InlineData("hahanohi", "母の日", "2027-05-09")]
    [InlineData("titinohi", "父の日", "2027-06-20")]
    [InlineData("i-suta-", "イースター", "2027-03-28")]
    [InlineData("i-suta-", "イースター", "2028-04-16")]
    [InlineData("burakkufuraide-", "ブラックフライデー", "2027-11-26")]
    [InlineData("purogurama-nohi", "プログラマーの日", "2028-09-12")]
    [InlineData("setubunn", "節分", "2027-02-03")]
    [InlineData("setubunn", "節分", "2029-02-02")]
    [InlineData("hatijuuhatiya", "八十八夜", "2027-05-02")]
    [InlineData("rittou", "立冬", "2031-11-08")]
    [InlineData("kyuushougatu", "旧正月", "2027-02-07")]
    [InlineData("juugoya", "十五夜", "2027-09-15")]
    [InlineData("juusannya", "十三夜", "2027-10-12")]
    [InlineData("doyounoushinohi", "土用の丑の日", "2027-07-21")]
    [InlineData("doyounoushinohi", "土用の丑の日", "2027-08-02")]
    [InlineData("torinoiti", "酉の市", "2026-11-19")]
    [InlineData("torinoiti", "酉の市", "2027-11-02")]
    public static void EventDay_IsCelebratedAndThenTheNextOneIsCounted(string typed, string name, string date)
    {
        var day = Day(date);
        Assert.Contains($"{name}まであと1日", Candidates(typed, day.AddDays(-1)));
        Assert.Contains($"今日は{name}！", Candidates(typed, day));
        Assert.Contains(Candidates(typed, day.AddDays(1)), c => c.StartsWith($"{name}まであと", StringComparison.Ordinal));
    }

    [Fact]
    public static void EventOfSeveralDays_ShowsTheLastDayWhileItLasts()
    {
        Assert.Contains("正月まであと1日", Candidates("shougatu", Day("2026-12-31")));
        Assert.Contains("正月は1月3日まで", Candidates("shougatu", Day("2027-01-01")));
        Assert.Contains("正月は1月3日まで", Candidates("shougatu", Day("2027-01-03")));
        Assert.Contains("正月まであと362日", Candidates("shougatu", Day("2027-01-04")));
    }

    [Fact]
    public static void LeapDay_IsCounted()
    {
        Assert.Contains("ひな祭りまであと4日", Candidates("hinamaturi", Day("2028-02-28")));
        Assert.Contains("ひな祭りまであと3日", Candidates("hinamaturi", Day("2027-02-28")));
    }

    [Fact]
    public static void NameSharedByTwoEvents_OffersTheNearerFirst()
    {
        var candidates = Candidates("obonn", Day("2027-07-20"));
        Assert.Equal(["8月のお盆まであと24日", "7月のお盆まであと359日"], candidates.Where(c => c.Contains("まであと", StringComparison.Ordinal)));
    }

    [Fact]
    public static void DayOfMourning_IsNotCelebrated() =>
        Assert.Contains("今日は終戦の日", Candidates("shuusennnohi", Day("2027-08-15")));

    [Theory]
    [InlineData("touji")]
    [InlineData("juugoya")]
    public static void YearsWithoutCalendarData_OfferNoGuess(string typed) =>
        Assert.DoesNotContain(Candidates(typed, Day("2051-01-01")), c => c.Contains("まであと", StringComparison.Ordinal));

    [Fact]
    public static void NameInsideASentence_IsNotCounted() =>
        Assert.DoesNotContain(Candidates("kurisumasunoyoru", Day("2026-12-11")), c => c.Contains("まであと", StringComparison.Ordinal));
}
