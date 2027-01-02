// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion;
using Meltype.Dictionary;

namespace Meltype.Tests;

/// <summary>
/// 書き間違いを探す処理 (<see cref="TextComposer.FindMisspelling"/>)。1 打鍵ごとに通るので、見つかったときだけ位置を数える。
/// 位置は単位の範囲で返す (読みの文字の位置ではない)。
/// </summary>
public static class MisspellingLookupTests
{
    private static (int Start, int End, Misspelling Misspelling)? Find(string raw) =>
        TypedText.Fragment(raw, CoreEnvs.Env()).FindMisspelling(MisspellingDictionary.Load(null));

    [Fact]
    public static void FindMisspelling_ReturnsNullWithoutAMisspelling()
    {
        foreach (var raw in new[] { "a", "hon", "kyouha", "konnnichiha", "pasuwa-dotte", "komyunike-shon" })
            Assert.True(Find(raw) is null, $"{raw}: {Find(raw)}");
    }

    [Fact]
    public static void FindMisspelling_FindsOneUnitAtTheStart()
    {
        var typo = Find("buresureddo");
        Assert.NotNull(typo);
        Assert.Equal((0, 6), (typo.Value.Start, typo.Value.End));
        Assert.Equal("ブレスレット", typo.Value.Misspelling.Right);
    }

    [Fact]
    public static void FindMisspelling_CountsTheUnitsBeforeIt()
    {
        // きょ・う・の の 3 単位の後ろ (読みの文字の位置ではない)
        var typo = Find("kyounoburesureddo");
        Assert.NotNull(typo);
        Assert.Equal((3, 9), (typo.Value.Start, typo.Value.End));
    }

    [Fact]
    public static void FindMisspelling_ReadsThePendingTail()
    {
        // 語末の入力途中の子音 (n) も、確定したときの読み (ん) にする
        var typo = Find("buresureddon");
        Assert.NotNull(typo);
        Assert.Equal((0, 6), (typo.Value.Start, typo.Value.End));
    }

    [Fact]
    public static void FindMisspelling_SkipsTheEnglishParts()
    {
        // 英字として見せている区間は見ない。日本語の区間だけを探し、位置はその区間の単位で数える
        // (github は英字のまま 3 単位。英字の区間の数え方は単位の数え方と違う)
        var typo = Find("githubburesureddo");
        Assert.NotNull(typo);
        Assert.Equal((3, 9), (typo.Value.Start, typo.Value.End));
        Assert.True(Find("buresureddogithub") is { } tail && tail.Start == 0 && tail.End == 6);
    }

    [Fact]
    public static void FindMisspelling_SkipsTheProtectedSpans()
    {
        // 保護区間 (URL) の原文は、日本語の誤字候補としてかなへ書き換えない
        Assert.True(Find("https://example.com/buresureddo") is null, $"{Find("https://example.com/buresureddo")}");
    }

    [Fact]
    public static void FindMisspelling_ReadsTheKatakanaOfTheWholeRun()
    {
        // 辞書はカタカナで書いてある。読みが長くても (1 度に作る)、位置は単位の境目で返す
        // 末尾の入力途中の n (ん) を含むときは、単位の末尾 + 1 を返す (しゅ・み・れ・ー・しょ の 5 単位 + n → 6)
        var typo = Find("shumire-shon");
        Assert.NotNull(typo);
        Assert.Equal("シミュレーション", typo.Value.Misspelling.Right);
        Assert.Equal((0, 6), (typo.Value.Start, typo.Value.End));
    }

    [Fact]
    public static void FindMisspelling_HandlesLongInputAboveStackallocThreshold()
    {
        // 128 単位を超える入力でも、ヒープ確保経路で正しく単位位置を返す
        var prefix = string.Concat(Enumerable.Repeat("ka", 130));
        var typo = Find(prefix + "buresureddo");
        Assert.NotNull(typo);
        Assert.Equal((130, 136), (typo.Value.Start, typo.Value.End));
    }
}
