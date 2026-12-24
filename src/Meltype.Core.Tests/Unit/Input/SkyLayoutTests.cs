// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Input;
using static Meltype.DevTools.TypingHarness;

namespace Meltype.Tests;

/// <summary>SKY 配列 (issue #1415) で打つ。配列で置き換えた英字は、ローマ字で打った英字と同じに読む。</summary>
public static class SkyLayoutTests
{
    [Fact]
    public static void SkyLayout_ConsonantVowelKeys()
    {
        // SKY: F J = か、A J = な、S L = ち、F G K I = きょう (K = o、I = ou)
        var k = new Keyboard { Layout = InputLayout.Sky };
        k.Type("fjajsl");
        Assert.Equal("かなち", k.Showing);
        var j = new Keyboard { Layout = InputLayout.Sky };
        j.Type("fgi");
        Assert.Equal("きょう", j.Showing);
    }

    [Fact]
    public static void SkyLayout_NasalKeysBeforeVowel()
    {
        // UN (N のキー) の後に母音のキーが来ても う + な にしない (F N J = くな ではなく くんあ)
        var k = new Keyboard { Layout = InputLayout.Sky };
        k.Type("fnj");
        Assert.Equal("くんあ", k.Showing);
    }

    [Fact]
    public static void SkyLayout_PassedLetterPassesThePressedKey()
    {
        // $skill の名前の続き (英字をアプリに直接渡す所) では、Y のキーの最初の英字 u を渡すので、押したキー (Y) をそのままアプリに通し、残りの u は入れない
        var k = new Keyboard { Layout = InputLayout.Sky };
        k.Host.Document = "$";
        k.Type("y");
        Assert.Null(k.Showing);
        Assert.Equal("$y", k.Host.Document);
    }

    [Fact]
    public static void SkyLayout_DetectionReadsReplacedLetters()
    {
        // 英語の判定は、押したキーの英字 (s h) でなく、配列で置き換えた英字 (t u) を読む
        var k = new Keyboard { Layout = InputLayout.Sky };
        k.Type("sh");
        Assert.Equal("つ", k.Showing);
        // 置き換えた英字が英単語 (t e s t) なら英語にする
        var j = new Keyboard { Layout = InputLayout.Sky };
        j.Type("s;ds");
        Assert.Equal("test", j.Showing);
        // 置き換えた英字は、ローマ字で同じ英字を打ったときと同じに見せる (N J = unna)
        var sky = new Keyboard { Layout = InputLayout.Sky };
        sky.Type("nj");
        var qwerty = new Keyboard();
        qwerty.Type("unna");
        Assert.Equal(qwerty.Showing, sky.Showing);
    }
}
