// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion;
using Meltype.Engines;

namespace Meltype.Tests;

/// <summary>
/// 変換エンジンの答えの直し (<see cref="AnswerFixes"/>)。文脈を使わない単純な文脈で、文節ごとの最初の候補を確かめる。
/// </summary>
public static class AnswerFixesTests
{
    private static AnswerContext Context(
        string surrounding = "", string following = "", string preceding = "", bool typedLetterOrDigit = false,
        Func<string, string, string, string?>? contextRule = null, Func<string, string?>? learned = null,
        Func<string, string, string?, string?, IReadOnlyList<(string Text, double Score)>>? ranked = null,
        Func<string, string, string?, string?>? contextualLearned = null) =>
        new(surrounding, following, preceding, typedLetterOrDigit, contextRule ?? ((_, _, _) => null), learned ?? (_ => null), _ => false, contextualLearned, ranked);

    private static ConversionClause Clause(string reading, string text, bool zenzai = false) => new(reading, text, zenzai);

    /// <summary>打った記号の無い読みでは、答えをそのまま返す (戻す文字が無いので、文字列も一覧も作らない)。</summary>
    [Fact]
    public static void KeepTypedSymbols_KeepsTheAnswers_WhenTheReadingHasNoSymbol()
    {
        IReadOnlyList<FixedAnswer> answers = [new("にほんご", "日本語", ["日本語", "にほんご"], "日本語")];
        Assert.Same(answers, AnswerFixes.KeepTypedSymbols(answers, "にほんご"));
    }

    /// <summary>打った記号は、答えが別の記号にしていても打った文字に戻す (例文？ が 例文? になる)。</summary>
    [Fact]
    public static void KeepTypedSymbols_PutsBackTheTypedSymbols()
    {
        IReadOnlyList<FixedAnswer> answers = [new("あ？", "あ?", ["あ?", "あ？"], "あ?")];
        var fixedAnswers = AnswerFixes.KeepTypedSymbols(answers, "あ？");
        Assert.Equal("あ？", fixedAnswers[0].Text);
        Assert.Equal("あ？", fixedAnswers[0].Zenzai, "Zenzai の答えも戻した文字にする");
        Assert.True(fixedAnswers[0].Candidates.Contains("あ?"), "別の候補は一覧に残す");
    }

    /// <summary>記号の数が読みと違う答えは、どの記号がどれに当たるか分からないので変えない。</summary>
    [Fact]
    public static void KeptSymbols_ReturnsNull_WhenTheCountsDiffer()
    {
        Assert.Null(AnswerFixes.KeptSymbols(["あ"], "あ？"));
        Assert.Equal("あ？", Assert.Single(AnswerFixes.KeptSymbols(["あ?"], "あ？")!));
        // 読みに記号が無ければ、答えも変えない
        Assert.Equal("あい", Assert.Single(AnswerFixes.KeptSymbols(["あい"], "あい")!));
    }

    /// <summary>小書きのかなで始まる文節は前の文節につなぎ、取り残された小書きのかなは読みをカタカナにする。</summary>
    [Fact]
    public static void Fix_JoinsSmallKanaStart_AndReadsTheStrandedOneAsKatakana()
    {
        var joined = AnswerFixes.Fix([Clause("こう", "光"), Clause("ぃ", "ぃ")], "こうぃ", Context());
        var clause = Assert.Single(joined);
        Assert.Equal("こうぃ", clause.Reading);
        Assert.Equal("コウィ", clause.Text, "かなでない文字の後ろに残った小書きのかなは、読みをカタカナにする");
    }

    /// <summary>直す所の無い文節の並びは、そのまま (文節を作り直さない)。</summary>
    [Fact]
    public static void Fix_KeepsTheClauses_WhenThereIsNothingToFix()
    {
        ConversionClause[] parts = [Clause("きょう", "今日"), Clause("は", "は")];
        var fixedClauses = AnswerFixes.Fix(parts, "きょうは", Context());
        Assert.Collection(fixedClauses, clause => Assert.Equal("今日", clause.Text), clause => Assert.Equal("は", clause.Text));
    }

    /// <summary>文頭・記号の後ろの「え、」は聞き返しなので、変換エンジンの 得 を使わず かなのまま。</summary>
    [Fact]
    public static void Fix_KeepsTheInterjectionAsKana()
    {
        Assert.Equal("え、", AnswerFixes.Fix([Clause("え、", "得、")], "え、", Context())[0].Text);
        // 後ろに続く語がある文の頭でも同じ
        Assert.Equal("え、", AnswerFixes.Fix([Clause("え、", "得、"), Clause("しらん", "知らん")], "え、しらん", Context())[0].Text);
        // 前が日本語の語なら聞き返しではない (その え は 絵 でもよい)
        Assert.Equal("得、", AnswerFixes.Fix([Clause("え、", "得、")], "え、", Context(preceding: "みた"))[0].Text);
    }

    /// <summary>
    /// 文節の並び全体から作る文脈: 前の文節・後ろの文節・自分以外の文節を、文節ごとに正しく渡す。
    /// </summary>
    [Fact]
    public static void Fix_PassesTheSurroundingClauses_ToTheContext()
    {
        var seen = new List<(string Reading, string Before, string Text, string After)>();
        var surroundings = new List<(string Reading, string Surrounding, string Text)>();
        var context = Context(surrounding: "前", following: "後",
            contextRule: (reading, surrounding, text) =>
            {
                surroundings.Add((reading, surrounding, text));
                return null;
            },
            ranked: (reading, before, text, after) =>
            {
                seen.Add((reading, before, text ?? "", after ?? ""));
                return [];
            });
        AnswerFixes.Fix([Clause("きょう", "今日"), Clause("は", "は")], "きょうは", context);
        Assert.Collection(seen, first => Assert.Equal(("きょう", "", "今日", "は後"), first), second => Assert.Equal(("は", "今日", "は", "後"), second));
        Assert.Collection(surroundings, first => Assert.Equal(("きょう", "前は後", "今日"), first), second => Assert.Equal(("は", "前今日後", "は"), second));
    }

    /// <summary>文節が 1 つなら、ほかの文節は空。</summary>
    [Fact]
    public static void Fix_PassesEmptySurroundingClauses_ForASingleClause()
    {
        var seen = new List<(string Before, string After)>();
        var context = Context(following: "後", ranked: (_, before, _, after) =>
        {
            seen.Add((before, after ?? ""));
            return [];
        });
        AnswerFixes.Fix([Clause("きょう", "今日")], "きょう", context);
        Assert.Equal(("", "後"), Assert.Single(seen));
    }

    /// <summary>記号だけの変換結果 (から → ～) は、ひらがなの後ろに回す。ユーザー辞書の語の記号 (なかてん → ・) はそのまま。</summary>
    [Fact]
    public static void Fix_KeepsSymbolOnlyAnswers_OnlyForUserWords()
    {
        Assert.Equal("から", AnswerFixes.Fix([Clause("から", "～")], "から", Context())[0].Text);
        var userWord = new ConversionClause("なかてん", "・") { UserWord = true };
        Assert.Equal("・", AnswerFixes.Fix([userWord], "なかてん", Context())[0].Text);
    }

    /// <summary>がち を変換エンジンが 勝ち にしても、ガチ にする (勝ち の読みは かち)。</summary>
    [Fact]
    public static void Fix_ReadsGachiAsKatakana()
    {
        Assert.Equal("ガチで", AnswerFixes.Fix([Clause("がちで", "勝ちで")], "がちで", Context())[0].Text);
    }

    [Fact]
    public static void ContextRules_HasRulesFor_MatchesPrefixesAndLazySurroundingSkipsUnmatched()
    {
        var rules = new Learning.ContextRules();
        Assert.False(rules.HasRulesFor("はし"));
        rules.AddText("はし 箸 : 昼食\nはし 橋 : 川");
        Assert.True(rules.HasRulesFor("はし"));
        Assert.True(rules.HasRulesFor("はしを"));
        Assert.False(rules.HasRulesFor("あつい"));
        Assert.False(rules.HasRulesFor(""));

        // ルール・文脈学習のどちらも該当しない文節では LazySurrounding / ContextRule / ContextualRanked を呼ばない
        var lazyCalls = 0;
        var contextCalls = 0;
        var context = new AnswerContext(
            Surrounding: "",
            Following: "後",
            PrecedingText: "前",
            TypedLetterOrDigit: false,
            ContextRule: (r, s, t) => { contextCalls++; return rules.Choose(r, s, t); },
            Learned: _ => null,
            IsListedReading: _ => false,
            ContextualLearned: (_, _, _) => { contextCalls++; return null; },
            ContextualRanked: (_, _, _, _) => { contextCalls++; return []; },
            HasContextRule: rules.HasRulesFor,
            HasContextualLearning: _ => false,
            LazySurrounding: () => { lazyCalls++; return "昼食"; });

        var skipped = AnswerFixes.Fix([Clause("きょう", "今日"), Clause("は", "は")], "きょうは", context);
        Assert.Equal(0, lazyCalls);
        Assert.Equal(0, contextCalls);
        Assert.Equal("今日", skipped[0].Text);

        // 該当する文節があるときは LazySurrounding を 1 回だけ評価し、他文節も含む周辺文脈を渡す
        var applied = AnswerFixes.Fix([Clause("きょう", "今日"), Clause("はしを", "橋を")], "きょうはしを", context);
        Assert.Equal(1, lazyCalls);
        Assert.Equal(1, contextCalls);
        Assert.Equal("箸を", applied[1].Text);
    }
}
