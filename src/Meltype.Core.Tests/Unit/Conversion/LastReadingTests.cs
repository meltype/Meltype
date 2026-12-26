// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion;

namespace Meltype.Tests;

/// <summary>カーソルの前の最後の未確定の読み (<see cref="TextEdits.LastReading"/>) と、その置き換え。</summary>
public static class LastReadingTests
{
    private static CompositionTextState Readings(string kana) => new CompositionTextState().AppendReading(kana);

    private static string Text(CompositionTextState state) => string.Concat(state.Keys.Select(key => key.Raw));

    [Fact]
    public static void LastReading_IsTheLastUnsettledReadingBeforeTheCaret()
    {
        Assert.Equal('な', Readings("かな").LastReading());
        Assert.Equal('か', (Readings("かな") with { Caret = 1 }).LastReading());
        // 空・同じ文字でも読みでなく打った文字 (TypedKey.Letter)・確定や変換に進んだ範囲なら無い
        Assert.Null(new CompositionTextState().LastReading());
        Assert.Null(TextEdits.OfLetters("か").LastReading());
        Assert.Null(Readings("か").Settle().LastReading());
    }

    [Fact]
    public static void ReplaceLastReading_ReplacesOneReadingBeforeTheCaret()
    {
        Assert.Equal("かなが", Text(Readings("かなか").ReplaceLastReading("が")));
        var replaced = (Readings("かな") with { Caret = 1 }).ReplaceLastReading("が");
        Assert.Equal("がな", Text(replaced));
        Assert.Equal(1, replaced.Caret);
    }
}
