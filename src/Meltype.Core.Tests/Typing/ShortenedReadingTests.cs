// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion.Engines;
using Meltype.Input;
using static Meltype.DevTools.TypingHarness;

namespace Meltype.Tests;

/// <summary>略称の読み (語の辞書の SHORTENED) の変換。</summary>
public static class ShortenedReadingTests
{
    [Fact]
    public static void ShortenedReading_IsOfferedSecond_EvenWhenEngineSplitsIt()
    {
        // #3579: Mozc が 民泊|法 に分けても、読み全体の語を最初の候補の後ろに出す
        var k = new Keyboard(converter: new SplittingConverter());
        k.Type("minpakuhou ");
        Assert.Equal(["民泊法", "住宅宿泊事業法"], k.Host.View!.Candidates.Take(2));
    }

    [Fact]
    public static void ShortenedReading_IsOfferedOnlyWhenItIsTheWholeInput()
    {
        var k = new Keyboard(converter: new SplittingConverter());
        k.Type("minpakuhouwo ");
        Assert.DoesNotContain(k.Host.View!.Candidates, c => c.StartsWith("住宅宿泊事業法", StringComparison.Ordinal));
    }

    private sealed class SplittingConverter : TestConverter
    {
        public override IReadOnlyList<ConversionClause>? ConvertClauses(string hiragana, string? before) => hiragana switch
        {
            "みんぱくほう" => [new("みんぱく", "民泊"), new("ほう", "法")],
            "みんぱくほうを" => [new("みんぱく", "民泊"), new("ほうを", "法を")],
            _ => null,
        };
    }
}
