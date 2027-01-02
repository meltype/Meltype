// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;
using Meltype.Conversion;
using Meltype.Engines;
using Meltype.Learning;

namespace Meltype.Tests;

/// <summary>
/// 変換エンジンの答えを直すときの文脈 (<see cref="IAnswerContext"/>)。変換のたびに通るので
/// <see cref="EngineClauses.EngineAnswerContext"/> はデリゲートを作らない。直した答えが、同じ文脈を関数で渡した
/// <see cref="AnswerFixes.Fix{TContext}"/> と同じになることを確かめる。
/// </summary>
public static class EngineAnswerContextTests
{
    /// <summary>文脈の手がかり辞書 (きおんが あつい → 暑い)。</summary>
    private static ContextRules Rules()
    {
        var rules = ContextRules.Load(null);
        rules.AddText("あつい 暑い : 気温\n");
        return rules;
    }

    /// <summary>関数で文脈を渡す方 (最適化の前の道)。</summary>
    private static AnswerContext Functions(CompositionEnv env, CompositionTextState state, string before, ContextRules rules)
    {
        var context = env.Context();
        return new AnswerContext(
            Surrounding: "",
            Following: context.FollowingText ?? "",
            PrecedingText: context.PrecedingText ?? "",
            TypedLetterOrDigit: EngineClauses.TypedLetterOrDigit(state),
            ContextRule: (reading, surrounding, candidate) => rules.Choose(reading, surrounding, candidate),
            Learned: reading => env.LearnedConversion(reading, state),
            IsListedReading: reading => env.Sources.Candidates?.Contains(reading) == true,
            ContextualLearned: (reading, beforeClauses, engineText) => env.ContextualLearnedConversion(reading, before + beforeClauses, engineText),
            ContextualRanked: (reading, beforeClauses, engineText, afterClauses) => env.ContextualRankedConversions(reading, before + beforeClauses, engineText, afterClauses),
            HasContextRule: rules.HasRulesFor,
            HasContextualLearning: env.Sources.History is { } history ? history.HasContextualReading : _ => false,
            LazySurrounding: () => EngineClauses.CueBefore(env) + EngineClauses.EnglishInComposition(state, env));
    }

    /// <summary>直した答えを比べられる形にする (FixedAnswer の候補は参照で比べるので、つないだ文字にする)。</summary>
    private static List<object> Shape(IReadOnlyList<FixedAnswer> answers) =>
        [.. answers.Select(answer => (object)(answer.Reading, answer.Engine, Candidates: string.Join("|", answer.Candidates), answer.Zenzai,
            EngineCandidates: answer.EngineCandidates is null ? null : string.Join("|", answer.EngineCandidates), answer.UserWord))];

    /// <param name="typed">打ったもの (打った英字)。省略すると文節の読みをつないだもの。</param>
    private static void AssertSameAnswers(ConversionClause[] parts, string before, string? after = null,
        ConversionHistory? history = null, string? typed = null)
    {
        var rules = Rules();
        var env = CoreEnvs.Env(before: before, after: after, history: history, rules: rules);
        var kana = string.Concat(parts.Select(part => part.Reading));
        var state = TextEdits.OfLetters(typed ?? kana);
        var expected = AnswerFixes.Fix(parts, kana, Functions(env, state, before, rules));
        var actual = AnswerFixes.Fix(parts, kana, new EngineClauses.EngineAnswerContext(state, env, env.Context(), before));
        Assert.Equal(Shape(expected), Shape(actual));
    }

    [Fact]
    public static void EngineAnswerContext_MatchesTheFunctionsForAPlainReading()
    {
        AssertSameAnswers([new ConversionClause("ほん", "ほん")], "きょうは");
        AssertSameAnswers([new ConversionClause("ほん", "ほん")], "", "です");
        AssertSameAnswers([new ConversionClause("にほんごを", "日本語を"), new ConversionClause("かく", "書く")], "きょう");
    }

    [Fact]
    public static void EngineAnswerContext_MatchesTheFunctionsForContextRules()
    {
        var rules = Rules();
        var env = CoreEnvs.Env(before: "気温が", rules: rules);
        var parts = new[] { new ConversionClause("あつい", "熱い") };
        var state = TextEdits.OfLetters("あつい");
        var actual = AnswerFixes.Fix(parts, "あつい", new EngineClauses.EngineAnswerContext(state, env, env.Context(), "気温が"));
        Assert.Equal("暑い", actual[0].Text);
        AssertSameAnswers(parts, "気温が");
        AssertSameAnswers([new ConversionClause("あつ", "厚"), new ConversionClause("い", "い")], "気温が");
    }

    [Fact]
    public static void EngineAnswerContext_MatchesTheFunctionsForLearnedConversions()
    {
        var history = new ConversionHistory(null);
        history.Remember("ほん", "本");
        AssertSameAnswers([new ConversionClause("ほん", "翻")], "", history: history);
    }

    [Fact]
    public static void EngineAnswerContext_MatchesTheFunctionsForContextualLearning()
    {
        var history = new ConversionHistory(null);
        history.Remember("あつい", "暑い", preceding: "きおんが");
        AssertSameAnswers([new ConversionClause("あつい", "熱い")], "きおんが", history: history);
    }

    [Fact]
    public static void EngineAnswerContext_MatchesTheFunctionsForKeepTypedSymbols()
    {
        // 打ったものに英数字があるときだけ、打った記号を最初の候補に戻す
        AssertSameAnswers([new ConversionClause("?", "？")], "", typed: "a1?");
        AssertSameAnswers([new ConversionClause("?", "？")], "", typed: "?");
    }
}
