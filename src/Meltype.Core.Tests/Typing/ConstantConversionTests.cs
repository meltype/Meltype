// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Input;
using static Meltype.DevTools.TypingHarness;

namespace Meltype.Tests;

/// <summary>定数の名前を変換すると、値と記号を候補に出す。</summary>
public static class ConstantConversionTests
{
    [Theory]
    [InlineData("ennshuuritsu", "3.141592653589793", "π")]
    [InlineData("ougonnhi", "1.618033988749894", "φ")]
    [InlineData("aperi-teisuu", "1.202056903159594", "ζ(3)")]
    [InlineData("abogadoroteisuu", "6.02214076×10²³ mol⁻¹", "6.02214076e23", "Nᴀ")]
    [InlineData("kitaiteisuu", "8.314462618 J/(mol·K)", "8.314462618", "R")]
    [InlineData("purannkuteisuu", "6.62607015×10⁻³⁴ J·s", "6.62607015e-34", "h")]
    [InlineData("bannyuuinnryokuteisuu", "6.67430×10⁻¹¹ m³/(kg·s²)", "6.67430e-11", "G")]
    [InlineData("kousoku", "299792458 m/s", "299792458", "c")]
    [InlineData("zettaireido", "−273.15 ℃", "-273.15", "0 K")]
    public static void Name_OffersTheValueAfterTheKana(string typed, params string[] expected)
    {
        var k = new Keyboard();
        k.Type(typed);
        k.Press(VirtualKeys.Convert);
        var candidates = k.Host.View!.Candidates.ToList();
        var start = candidates.IndexOf(expected[0]);
        Assert.True(start > 0, string.Join(" | ", candidates));
        Assert.Equal(expected, candidates.Skip(start).Take(expected.Length));
    }

    [Fact]
    public static void Typed_IsNotReplaced()
    {
        var k = new Keyboard(live: true);
        k.Type("ennshuuritsu\n");
        Assert.Equal("えんしゅうりつ", k.Host.Document);
    }
}
