// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion;
using Meltype.Detection;

namespace Meltype.Tests;

/// <summary>凍結済み <see cref="TextReading"/> と <see cref="TypedText"/> における <see cref="Prepared"/> のキャッシュ不変条件。</summary>
public static class PreparedCachingTests
{
    private static TextEnv Env() => new(CompositionDetector.CreateDefault(), new Config.Settings()) { Context = () => TextContext.None };

    [Fact]
    public static void TextReading_PreparedUnitsCachesOnlyWhenFrozen()
    {
        var env = Env();
        var state = TextEdits.OfLetters("kyou");
        var reading = new TextReading(state);
        foreach (var ch in "kyo") KeyReader.ReadLetter(reading, env, ch);

        var unfrozen = reading.PreparedUnits();
        Assert.Equal("kyo", unfrozen.Raw);
        KeyReader.ReadLetter(reading, env, 'u');
        var updated = reading.PreparedUnits();
        Assert.NotSame(unfrozen, updated);
        Assert.Equal("kyou", updated.Raw);

        reading.Freeze();
        var frozen1 = reading.PreparedUnits();
        var frozen2 = reading.PreparedUnits();
        Assert.Same(frozen1, frozen2);
        var baseline = Prepared.Of(reading.Units);
        Assert.Equal(baseline.Raw, frozen1.Raw);
        Assert.Equal(baseline.Kana, frozen1.Kana);
        Assert.Equal(baseline.Unreadable, frozen1.Unreadable);
        Assert.Equal(baseline.RawOffsets, frozen1.RawOffsets);
        Assert.Equal(baseline.KanaOffsets, frozen1.KanaOffsets);
    }

    [Fact]
    public static void TypedText_PreparedOfSeparatesOriginalAndMarkedUnits()
    {
        var env = Env();
        var state = TextEdits.OfLetters("kyou,1,000");
        var typed = TypedText.Of(state, env);

        var origPrepared = typed.PreparedOf(typed.Units);
        Assert.Same(origPrepared, typed.PreparedOf(typed.Units));

        var marked = TypedMarks.Read(typed);
        Assert.Same(marked, TypedMarks.Read(typed));
        Assert.NotSame(typed.Units, marked);

        var markedPrepared = typed.PreparedOf(marked);
        Assert.Same(markedPrepared, typed.PreparedOf(marked));
        Assert.NotSame(origPrepared, markedPrepared);
        Assert.Equal("きょう、1,000", markedPrepared.Kana);

        // halfWidth 指定付きの TypedMarks.Read は null 版のキャッシュを汚さない
        var halfWidthMarked = TypedMarks.Read(typed, new HashSet<int> { 0 });
        Assert.Same(marked, TypedMarks.Read(typed));
        Assert.NotSame(markedPrepared, typed.PreparedOf(halfWidthMarked));
    }

    [Fact]
    public static void LanguageSegments_MatchesAcrossLoneNsAndToKanaInputs()
    {
        var detector = CompositionDetector.CreateDefault();
        var env = new TextEnv(detector, new Config.Settings()) { Context = () => TextContext.None };
        foreach (var raw in (string[])["tanni", "honno", "kyouhagoogle", "kitaw", "1,000"])
        {
            var typed = TypedText.Of(TextEdits.OfLetters(raw), env);
            var segments = typed.Segments();
            Assert.NotEmpty(segments);
            Assert.Equal(raw, string.Concat(segments.Select(s => s.Raw)));
        }
    }
}
