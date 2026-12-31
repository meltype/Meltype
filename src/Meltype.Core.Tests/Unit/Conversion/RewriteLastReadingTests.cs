// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion;

namespace Meltype.Tests;

/// <summary>カーソルの前の最後の未確定の読みの書き換え (<see cref="TextEdits.RewriteLastReading"/>)。</summary>
public static class RewriteLastReadingTests
{
    private static CompositionTextState Readings(string kana) => new CompositionTextState().AppendReading(kana);

    private static string Text(CompositionTextState state) => string.Concat(state.Keys.Select(key => key.Raw));

    /// <summary>rewrite に渡された文字 (null なら _) を、* を付けて置き換える。</summary>
    private static string Rewritten(CompositionTextState state) => Text(state.RewriteLastReading(c => $"{c?.ToString() ?? "_"}*"));

    [Fact]
    public static void ReplacesTheLastUnsettledReadingBeforeTheCaret()
    {
        Assert.Equal("かな*", Rewritten(Readings("かな")));
        var replaced = (Readings("かな") with { Caret = 1 }).RewriteLastReading(c => "が");
        Assert.Equal("がな", Text(replaced));
        Assert.Equal(1, replaced.Caret);
    }

    [Fact]
    public static void AddsWithoutReading()
    {
        // 空・同じ文字でも読みでなく打った文字 (TypedKey.Letter)・確定や変換に進んだ範囲なら null を渡して足す
        Assert.Equal("_*", Rewritten(new CompositionTextState()));
        Assert.Equal("か_*", Rewritten(TextEdits.OfLetters("か")));
        Assert.Equal("か_*", Rewritten(Readings("か").Settle()));
    }
}
