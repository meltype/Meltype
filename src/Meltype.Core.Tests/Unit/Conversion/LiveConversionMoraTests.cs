// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion;

namespace Meltype.Tests;

/// <summary>
/// ライブ変換するだけの拍があるか (<see cref="LiveConversion.CountsAsLive"/>)。2 拍以上でライブ変換し、
/// 小書きの母音・拗音は直前のかなと合わせて 1 拍、記号は数えない。
/// </summary>
public static class LiveConversionMoraTests
{
    [Fact]
    public static void EmptyAndOneMora_DoNotCount()
    {
        Assert.False(LiveConversion.CountsAsLive(""));
        Assert.False(LiveConversion.CountsAsLive("き"));
        Assert.False(LiveConversion.CountsAsLive("ん"));
        Assert.False(LiveConversion.CountsAsLive("ー"));
        Assert.False(LiveConversion.CountsAsLive("ア"));
    }

    [Fact]
    public static void SmallKana_JoinsThePrecedingMora()
    {
        // きょ・ふゅ・しぃ は 1 拍
        Assert.False(LiveConversion.CountsAsLive("きょ"));
        Assert.False(LiveConversion.CountsAsLive("ふゅ"));
        Assert.False(LiveConversion.CountsAsLive("しぃ"));
        // 続けて打てば 2 拍
        Assert.True(LiveConversion.CountsAsLive("きょう"));
        Assert.True(LiveConversion.CountsAsLive("きょか"));
        // 先頭の小書きは、合わせる相手がいないので 1 拍
        Assert.False(LiveConversion.CountsAsLive("ゃ"));
    }

    [Fact]
    public static void SokuonAndLongMark_AreOneMora()
    {
        Assert.False(LiveConversion.CountsAsLive("っ"));
        Assert.True(LiveConversion.CountsAsLive("っか"));
        Assert.True(LiveConversion.CountsAsLive("きー"));
        Assert.True(LiveConversion.CountsAsLive("かっ"));
    }

    [Fact]
    public static void Symbols_DoNotCount()
    {
        Assert.False(LiveConversion.CountsAsLive("～"));
        Assert.False(LiveConversion.CountsAsLive("な～"));
        Assert.False(LiveConversion.CountsAsLive("!?"));
        Assert.False(LiveConversion.CountsAsLive("き,"));
        // 記号を挟んだかなは、それぞれ数える
        Assert.True(LiveConversion.CountsAsLive("き!か"));
        Assert.True(LiveConversion.CountsAsLive("な～～～か"));
    }

    /// <summary>読みに英字とかなが混ざる語 (A社) は、かなが 1 拍でも変換する。語でなければ、かなの 1 拍は変換しない。</summary>
    [Fact]
    public static void WordsWithLettersInTheirReading_Count()
    {
        Assert.True(LiveConversion.CountsAsLive("Aしゃ"));
        Assert.False(LiveConversion.CountsAsLive("aに"));
        Assert.False(LiveConversion.CountsAsLive("A"));
    }
}
