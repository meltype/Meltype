// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion;
using Meltype.Detection;

namespace Meltype.Tests;

/// <summary>
/// 書き換えの無い読みは <see cref="TextReading"/> を共有し、書き換えるときだけ複製すること。
/// </summary>
public static class TextReadingSharingTests
{
    private static TextEnv Env() => new(CompositionDetector.CreateDefault(), new Config.Settings()) { Context = () => TextContext.None };

    [Fact]
    public static void Read_SharesTextReadingWhenUnmodified_AndClonesOnlyOnMutationOrStateChange()
    {
        var env = Env();

        // 1. ハイフンも Finish の書き換えも無い普通の入力: Replayed / Typed / Read がすべて同じ凍結済みインスタンスを共有する
        var plain = TextEdits.OfLetters("kyouha");
        var (plainTyped, plainRead, plainKeys) = TextReadings.Read(plain, env);
        Assert.Same(plainKeys.Replayed, plainTyped);
        Assert.Same(plainTyped, plainRead);
        Assert.True(plainRead.IsFrozen);

        // Mode が変わると State が違うので複製して別の Mode の読みを作る (元の Typed は壊さない)
        var (hiraganaTyped, hiraganaRead, _) = TextReadings.Read(plain with { Mode = DisplayMode.Hiragana }, env);
        Assert.Same(plainTyped, hiraganaTyped);
        Assert.NotSame(hiraganaTyped, hiraganaRead);
        Assert.Equal(DisplayMode.Hiragana, hiraganaRead.Mode);
        Assert.Equal(DisplayMode.Auto, plainTyped.Mode);

        // 2. 略語と数字をつなぐハイフン (A-10): JoinHyphens が ー → - に変えるので Replayed を壊さず複製する
        var hyphenated = TextEdits.OfLetters("A-10");
        var (hyphenTyped, hyphenRead, hyphenKeys) = TextReadings.Read(hyphenated, env);
        Assert.NotSame(hyphenKeys.Replayed, hyphenTyped);
        Assert.Equal("ー", hyphenKeys.Replayed.Units[1].Kana);
        Assert.Equal("-", hyphenTyped.Units[1].Kana);
        Assert.Same(hyphenTyped, hyphenRead);

        // 3. 笑いの w (kitaw): Finish が っ/pending を w に直すので Typed を汚さずに複製する
        var laugh = TextEdits.OfLetters("kitaw");
        var (laughTyped, laughRead, _) = TextReadings.Read(laugh, env);
        Assert.NotSame(laughTyped, laughRead);
        Assert.Equal("w", laughTyped.PendingString());
        Assert.Equal("", laughRead.PendingString());
        Assert.Equal("w", laughRead.Units[^1].Kana);

        // 4. 数字の後ろの単位 (5min): Finish が み + pending(n) を m・i・n に直すので複製する
        var unit = TextEdits.OfLetters("5min");
        var (unitTyped, unitRead, _) = TextReadings.Read(unit, env);
        Assert.NotSame(unitTyped, unitRead);
        Assert.Equal("み", string.Concat(unitTyped.Units.Skip(1).Select(u => u.Kana)));
        Assert.Equal("n", unitTyped.PendingString());
        Assert.Equal("min", string.Concat(unitRead.Units.Skip(1).Select(u => u.Kana)));
        Assert.Equal("", unitRead.PendingString());

        // 5. SettledReading は共有された Read とは別の変更可能な複製を返す
        var settledState = TextEdits.OfLetters("kyouha");
        var settled = new Settlement(4, DisplayMode.Auto, null);
        var settledRead = TextReadings.SettledReading(settledState, settled, env);
        var (_, prefixRead, _) = TextReadings.Read(settledState with { Keys = settledState.Keys.GetRange(0, 4) }, env);
        Assert.NotSame(prefixRead, settledRead);
        Assert.False(settledRead.IsFrozen);
        Assert.Equal(settledRead.Units.Count, settledRead.SettledUnits);
        Assert.Equal(0, prefixRead.SettledUnits);
    }

    [Fact]
    public static void Recent_KeepsTheLastEntries_AndDropsTheOldest()
    {
        var recent = new Recent<int, string>(3, EqualityComparer<int>.Default);
        Assert.False(recent.TryGetValue(1, out _));
        for (var i = 1; i <= 3; i++) recent.Set(i, $"{i}");
        // 入れ直しても、捨てる順は変わらない
        recent.Set(1, "1b");
        Assert.True(recent.TryGetValue(1, out var updated));
        Assert.Equal("1b", updated);
        recent.Set(4, "4");
        Assert.False(recent.TryGetValue(1, out _));
        recent.Set(5, "5");
        Assert.False(recent.TryGetValue(2, out _));
        foreach (var i in new[] { 3, 4, 5 })
        {
            Assert.True(recent.TryGetValue(i, out var value));
            Assert.Equal($"{i}", value);
        }
    }
}
