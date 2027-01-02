// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion;
using Meltype.Detection;

namespace Meltype.Tests;

/// <summary>
/// 区間分けのキャッシュの鍵 (<see cref="SegmentsCacheKey"/>) が、区間分けを決めるものだけで同じになること。
/// 打った単位の並びは、同じ入力でも読みの作り方によって別のインスタンスになるので、中身で比べる。
/// </summary>
public static class SegmentsCacheKeyTests
{
    private static List<CompositionUnit> Units(params (string Kana, string Raw)[] units) => [.. units.Select(u => new CompositionUnit(u.Kana, u.Raw))];

    private static SegmentsCacheKey Key(IReadOnlyList<CompositionUnit> units, string pending = "", string precedingText = "",
        bool? followingEnglish = null, bool endsWithEnglishAndSpace = false, bool precedingEnglishName = false,
        string symbolsKey = "s", bool effectiveManual = false, int learnedVersion = -1, int userWordsVersion = 0) =>
        new(units, pending, precedingText, followingEnglish, endsWithEnglishAndSpace, precedingEnglishName, symbolsKey, effectiveManual, learnedVersion, userWordsVersion);

    [Fact]
    public static void SameUnits_SameValue()
    {
        var units = Units(("きょ", "kyo"), ("う", "u"));
        var key = Key(units);

        Assert.True(key.Equals(Key(units)));
        Assert.Equal(key.GetHashCode(), Key(units).GetHashCode());
        Assert.Equal(key, Key(units));
        Assert.False(key.Equals(Key(Units(("きょ", "kyo"), ("う", "u")), pending: "k")));
    }

    [Fact]
    public static void DistinctInstancesWithSameContent_SameValue()
    {
        // 読みを作り直すと、同じ入力でも単位の並びは別のインスタンスになる
        var key = Key(Units(("きょ", "kyo"), ("う", "u")));
        var other = Key(Units(("きょ", "kyo"), ("う", "u")));

        Assert.True(key.Equals(other));
        Assert.Equal(key.GetHashCode(), other.GetHashCode());
    }

    [Fact]
    public static void DistinctInstancesWithDifferentUnits_DifferentValue()
    {
        Assert.False(Key(Units(("きょ", "kyo"), ("う", "u"))).Equals(Key(Units(("きょ", "kyo"), ("お", "o")))));
        Assert.False(Key(Units(("きょ", "kyo"), ("う", "u"))).Equals(Key(Units(("きょ", "kyo")))));
        Assert.False(Key(Units(("きょ", "kyo"))).Equals(Key(Units(("きょ", "kyo"), ("う", "u")))));
    }

    [Fact]
    public static void EachFieldSeparates()
    {
        var units = Units(("か", "ka"));
        var key = Key(units);

        Assert.False(key.Equals(Key(units, pending: "k")));
        Assert.False(key.Equals(Key(units, precedingText: "あ")));
        Assert.False(key.Equals(Key(units, followingEnglish: true)));
        Assert.False(key.Equals(Key(units, followingEnglish: false)));
        Assert.False(key.Equals(Key(units, endsWithEnglishAndSpace: true)));
        Assert.False(key.Equals(Key(units, precedingEnglishName: true)));
        Assert.False(key.Equals(Key(units, symbolsKey: "t")));
        Assert.False(key.Equals(Key(units, effectiveManual: true)));
        Assert.False(key.Equals(Key(units, learnedVersion: 3)));
        Assert.False(key.Equals(Key(units, userWordsVersion: 4)));
    }

    [Fact]
    public static void ReferenceFastPath_SkipsContentComparison()
    {
        // 同じインスタンスなら中身を見ない (99% は同じ入力の読みを使い回す)
        var units = new List<CompositionUnit> { new("か", "ka") };
        var key = Key(units);

        Assert.True(key.Equals(Key(units)));
    }
}
