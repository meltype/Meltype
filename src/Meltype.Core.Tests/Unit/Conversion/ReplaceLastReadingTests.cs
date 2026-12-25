// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion;

namespace Meltype.Tests;

/// <summary>最後の読みの置き換え: 最後に打ったものが未確定の読み previous のときだけ next にし、違えば置き換えない (null)。</summary>
public static class ReplaceLastReadingTests
{
    private static CompositionTextState Readings(string kana) => new CompositionTextState().AppendReading(kana);

    private static string Text(CompositionTextState? state) => state is null ? "null" : string.Concat(state.Keys.Select(key => key.Raw));

    [Fact]
    public static void ReplacesTheLastReading()
    {
        Assert.Equal("かなが", Text(Readings("かなか").ReplaceLastReading("か", "が")));
        Assert.Equal("かばい", Text(Readings("かはい").ReplaceLastReading("はい", "ばい")));
    }

    [Fact]
    public static void KeepsTextWhenTheLastIsNotPrevious()
    {
        // 最後が別の読み・同じ文字でも読みでなく打った文字 (TypedKey.Letter)・空なら置き換えない
        Assert.Equal("null", Text(Readings("かな").ReplaceLastReading("か", "が")));
        Assert.Equal("null", Text(TextEdits.OfLetters("か").ReplaceLastReading("か", "が")));
        Assert.Equal("null", Text(new CompositionTextState().ReplaceLastReading("か", "が")));
    }

    [Fact]
    public static void KeepsSettledText()
    {
        // 確定・変換に進んだ範囲の読みは置き換えない
        Assert.Equal("null", Text(Readings("か").Settle().ReplaceLastReading("か", "が")));
    }

    [Fact]
    public static void ReplacesTheReadingBeforeTheCaret()
    {
        var state = Readings("かな") with { Caret = 1 };
        var replaced = state.ReplaceLastReading("か", "が");
        Assert.Equal("がな", Text(replaced));
        Assert.Equal(1, replaced!.Caret);
    }
}
