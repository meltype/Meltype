// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Config;
using Meltype.Conversion;
using Meltype.DevTools;
using Meltype.Detection;
using Meltype.Notation;

namespace Meltype.Tests;

/// <summary>
/// 変換エンジンに渡す文脈 (<see cref="EngineClauses.EnglishInComposition"/>・<see cref="EngineClauses.BuildClauses"/> の前の文字) が、
/// 文節の作り方によらず同じになること。
/// </summary>
public static class EngineClausesTests
{
    // 判定器はプロセスで共有しない (SharedStateTests)。テストごとに作る
    private static (CompositionTextState Text, ConversionEnv Env, TypingHarness.FakeConverter Converter) Prepare(string typed)
    {
        var converter = new TypingHarness.FakeConverter();
        var detector = CompositionDetector.CreateDefault();
        var env = TestSupport.Env(detector, new Settings()) with { Conversion = new ConversionService(converter) };
        return (TextEdits.OfLetters(typed), env, converter);
    }

    [Fact]
    public static void EnglishInComposition_MatchesTheConversionSegments()
    {
        // 変換用の区間分け (ConversionSegments) にしても、英字かと打った文字は変わらないので、日本語の区間は空白にした同じ文字になる
        foreach (var typed in new[] { "google", "にほんご", "googleでけんさく", "korehaapi", "githubcom", "みてgithubを" })
        {
            var (text, env, _) = Prepare(typed);
            var segments = TypedText.Of(text, env).ConversionSegments();
            var expected = string.Concat(segments.Select(s => s.IsEnglish ? s.Raw : " "));

            Assert.Equal(expected, EngineClauses.EnglishInComposition(text, env));
        }
    }

    [Fact]
    public static void BuildClauses_PassesTheClausesBeforeTheSegmentToTheEngine()
    {
        var (text, env, converter) = Prepare("googleかくにん");
        var segments = TypedText.Of(text, env).Segments();
        var firstJapanese = segments.ToList().FindIndex(s => !s.IsEnglish);
        Assert.True(firstJapanese > 0, "英語の区間の後ろに日本語の区間がある入力");

        EngineClauses.BuildClauses(text, env, segments, preferJapanese: false, ConversionUse.Sentence);

        // 変換エンジンに渡す前の文字は、変換ボックスの中でその区間より前の文字 (英語の区間は打った英字のまま)
        Assert.Equal(string.Concat(segments.Take(firstJapanese).Select(s => s.Raw)), converter.LastContext);
    }

    [Fact]
    public static void WithSymbolWidths_ConvertsPunctuationOnlyClauseInsideEnglishQuotes()
    {
        // 英語を囲む引用符の中の句読点だけの文節 (。) は、半角の . を最初の候補にする
        var (text, env, _) = Prepare("\"google.\"");
        IReadOnlyList<Clause> clauses =
        [
            new Clause.Japanese("\"", ["\""]),
            new Clause.English("google", ["google"]),
            new Clause.Japanese("。", ["。"]),
            new Clause.Japanese("\"", ["\""]),
        ];

        var decided = EngineClauses.WithSymbolWidths(text, env, clauses);

        Assert.Equal(".", decided[2].First);
    }

    [Fact]
    public static void ExplainSegments_DoesNotLogFixedSymbolAdjustmentWhenAngleBracketsAreNotAdjusted()
    {
        // < > を固定設定にしても、英語の中の List<int> は英語の記号のままなので理由ログに調整済みと残さない
        var converter = new TypingHarness.FakeConverter();
        var detector = CompositionDetector.CreateDefault();
        var settings = new Settings();
        settings.Symbols["<"] = "＜";
        settings.Symbols[">"] = "＞";
        var env = TestSupport.Env(detector, settings) with { Conversion = new ConversionService(converter) };
        var text = TextEdits.OfLetters("List<int>");
        text = text with { Options = text.Options with { Symbols = SymbolStyle.Of(settings.Symbols) } };

        var explained = TypedText.Of(text, env).ExplainSegments();

        Assert.DoesNotContain("設定「記号の形」で形を決めた記号を日本語に", explained, StringComparison.Ordinal);
    }
}
