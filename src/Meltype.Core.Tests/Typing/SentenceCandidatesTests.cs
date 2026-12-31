// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;
using Meltype.Config;
using Meltype.Conversion;
using Meltype.Engines;
using Meltype.DevTools;
using Meltype.Input;
using Meltype.Learning;
using static Meltype.DevTools.TypingHarness;

namespace Meltype.Tests;

/// <summary>Space の変換で、文全体の候補 (変換エンジンの N-best) から選ぶ UI。</summary>
public static class SentenceCandidatesTests
{
    /// <summary>
    /// きょうはいいてんき を 今日は|いい天気 に変換し、文全体の候補 (N-best) に 京は|いい天気・今日は|良い天気 を返す変換エンジン。
    /// N-best の 1 つめは、文節に分けた答えと同じ文 (変換エンジンの N-best の 1 つめは変換の答え)。
    /// </summary>
    private sealed class NBest : TestConverter
    {
        public int SentenceRequests;

        public override bool HasSentences => true;

        public override IReadOnlyList<ConversionClause>? ConvertClauses(string hiragana, string? before) => hiragana switch
        {
            "きょうはいいてんき" => [Clause("きょうは", "今日は", "京は"), Clause("いいてんき", "いい天気", "良い天気")],
            "きょうは" => [Clause("きょうは", "今日は", "京は")],
            "いいてんき" => [Clause("いいてんき", "いい天気", "良い天気")],
            "でかく" => [Clause("でかく", "で書く", "デカく")],
            // がち を 勝ち にする変換エンジンの誤変換 (AnswerFixes が ガチ に直す)
            "がちでやばい" => [Clause("がちで", "勝ちで"), Clause("やばい", "ヤバい", "やばい")],
            "きょうはやまにいく" => [Clause("きょうは", "今日は"), Clause("やまに", "山に", "ヤマに"), Clause("いく", "行く")],
            // 変換エンジンが これー を これ|ー に分けたとき
            "これー" => [Clause("これ", "これ", "此れ"), Clause("ー", "ー")],
            _ => null,
        };

        public override IReadOnlyList<IReadOnlyList<ConversionClause>>? SentencesOf(string hiragana)
        {
            Interlocked.Increment(ref SentenceRequests);
            return hiragana switch
            {
                "きょうはいいてんき" => [
                    [new("きょうは", "今日は"), new("いいてんき", "いい天気")],
                    [new("きょうは", "京は"), new("いいてんき", "いい天気")],
                    [new("きょうは", "今日は"), new("いいてんき", "良い天気")],
                ],
                "きょうは" => [[new("きょうは", "今日は")], [new("きょうは", "京は")]],
                "がちでやばい" => [
                    [new("がちで", "勝ちで"), new("やばい", "ヤバい")],
                    [new("がちで", "勝ちで"), new("やばい", "やばい")],
                ],
                "きょうはやまにいく" => [
                    [new("きょうは", "今日は"), new("やまに", "山に"), new("いく", "行く")],
                    [new("きょうは", "今日は"), new("やまに", "ヤマに"), new("いく", "行く")],
                ],
                "これー" => [[new("これ", "これ"), new("ー", "ー")], [new("これ", "此れ"), new("ー", "ー")]],
                "でかく" => [[new("でかく", "で書く")], [new("でかく", "デカく")]],
                _ => null,
            };
        }

        private static ConversionClause Clause(string reading, params string[] candidates) =>
            new(reading, candidates[0]) { Candidates = candidates };
    }

    private static string Clauses(Keyboard k) => string.Join("|", k.Host.View!.Clauses!);

    [Fact]
    public static void LongVowelMovedToArrow_KeepsArrowInSentences()
    {
        // -> (ー>) の文節に移した ー を含む区間 (これー) の文全体の候補で、ー＞ の文節を置き換えない
        var k = new Keyboard(converter: new NBest());
        k.Type("kore-> ");
        Assert.All(k.Host.View!.Candidates, c => Assert.EndsWith("＞", c));
    }

    [Fact]
    public static void Space_ListsWholeSentences_TheAnswerFirst()
    {
        var k = new Keyboard(converter: new NBest());
        k.Type("kyouhaiitenki ");
        Assert.Equal("今日はいい天気", Clauses(k));
        Assert.Equal("今日はいい天気,京はいい天気,今日は良い天気", string.Join(",", k.Host.View!.Candidates.Take(3)));
        Assert.Equal(1, k.Host.View.Candidates.Count(c => c == "今日はいい天気"));
    }

    [Fact]
    public static void Sentences_AreFixedLikeTheAnswer()
    {
        // 文全体の候補にも、変換の答えと同じ直しを当てる。当てないと、直した誤変換 (勝ちで) が 2 番目の候補に戻る
        var k = new Keyboard(converter: new NBest());
        k.Type("gachideyabai ");
        Assert.Equal("ガチでヤバい,ガチでやばい", string.Join(",", k.Host.View!.Candidates.Take(2)));
        Assert.DoesNotContain(k.Host.View.Candidates, c => c.StartsWith("勝ち", StringComparison.Ordinal));
    }

    [Fact]
    public static void Sentences_AreRewrittenInKeigoMode()
    {
        // 敬語の設定では、文全体の候補も書き換える。書き換えないと、2 番目以降の候補が敬語でない文になる
        var k = new Keyboard(converter: new NBest()) { KeigoMode = true };
        k.Type("kyouhayamaniiku ");
        Assert.Equal("本日は山に伺います,本日はヤマに伺います", string.Join(",", k.Host.View!.Candidates.Take(2)));
    }

    [Fact]
    public static void Arrows_SplitTheChosenSentence_IntoClauses()
    {
        var right = new Keyboard(converter: new NBest());
        right.Type("kyouhaiitenki  ");
        Assert.Equal("京はいい天気", Clauses(right));
        right.Press(VirtualKeys.Right);
        Assert.Equal("京は|いい天気", Clauses(right));
        Assert.Equal(0, right.Host.View!.SelectedClause);
        Assert.Equal("京は", right.Host.View.Candidates[0]);
        Assert.Contains("今日は", right.Host.View.Candidates);

        var left = new Keyboard(converter: new NBest());
        left.Type("kyouhaiitenki   ");
        left.Press(VirtualKeys.Left);
        Assert.Equal("今日は|良い天気", Clauses(left));
        Assert.Equal(1, left.Host.View!.SelectedClause);
        Assert.Equal("良い天気", left.Host.View.Candidates[0]);
        left.Type("\n");
        Assert.Equal("今日は良い天気", left.Host.Output.Single());
    }

    [Fact]
    public static void ShiftArrows_DoNothing_OnTheWholeSentence()
    {
        var k = new Keyboard(converter: new NBest());
        k.Type("kyouhaiitenki ");
        k.Key(VirtualKeys.LShift);
        k.Press(VirtualKeys.Left);
        k.Key(VirtualKeys.LShift, up: true);
        Assert.Equal("今日はいい天気", Clauses(k));
        Assert.Equal("今日はいい天気", k.Host.View!.Candidates[0]);
    }

    [Fact]
    public static void Digit_CommitsTheWholeSentence()
    {
        var k = new Keyboard(converter: new NBest());
        k.Type("kyouhaiitenki 2");
        Assert.Equal("京はいい天気", k.Host.Output.Single());
    }

    [Fact]
    public static void CombinesSentencesOfEachJapanesePart_ByRankSum()
    {
        // 英単語を挟んだ 2 つの日本語の部分は、それぞれの N-best を組み合わせ、順位の和が小さい順に並べる
        var k = new Keyboard(converter: new NBest());
        k.Type("kyouhagithubdekaku ");
        Assert.Equal("今日はGitHubで書く", string.Concat(k.Host.View!.Clauses!));
        var candidates = k.Host.View.Candidates.ToList();
        var both = candidates.IndexOf("京はGitHubデカく");
        Assert.True(both > candidates.IndexOf("京はGitHubで書く") && both > candidates.IndexOf("今日はGitHubデカく") && candidates.IndexOf("今日はGitHubデカく") > 0,
            string.Join(",", candidates));
    }

    [Fact]
    public static void SingleClause_IsNotAWholeSentence()
    {
        var k = new Keyboard(converter: new NBest());
        k.Type("kyouha ");
        Assert.Equal("今日は,京は", string.Join(",", k.Host.View!.Candidates.Take(2)));
        k.Press(VirtualKeys.Right);
        Assert.Equal("今日は", Clauses(k));
    }

    [Fact]
    public static void LiveConversion_DoesNotAskForSentences()
    {
        var converter = new NBest();
        var k = new Keyboard(live: true, converter: converter);
        k.Type("kyouhaiitenki");
        Assert.Equal(0, converter.SentenceRequests);
    }

    [Fact]
    public static void ChoosingAWholeSentence_IsNotLearned()
    {
        // 文全体の選択は文節ごとの選択ではないので、文節の学習にしない
        var history = new ConversionHistory(null);
        var k = new Keyboard(history: history, converter: new NBest());
        k.Type("kyouhaiitenki  \n");
        Assert.Equal("京はいい天気", k.Host.Output.Single());

        var next = new Keyboard(history: history, converter: new NBest());
        next.Type("kyouha ");
        Assert.Equal("今日は", next.Host.View!.Candidates[0]);
    }

    [Fact]
    public static void LateSentences_AreAddedByRefresh()
    {
        // N-best の答えが Space の時点で無ければ (変換エンジンが null を返した)、変換の答えだけを文全体の候補にし、届いたら再描画で足す
        var engine = new LateNBest();
        var session = new TestSession(() => new Settings(), engine, lateResults: true);
        SessionFacadeTests.Type(session, "kyouhaiitenki");
        var space = session.HandleKey(VirtualKeys.Space, ' ', false, false, false, false);
        Assert.Equal("今日はいい天気", space.View?.Text);
        Assert.DoesNotContain("京はいい天気", space.View!.Candidates);

        engine.Start();
        SessionResult? refreshed = null;
        Assert.True(SpinWait.SpinUntil(() => (refreshed = session.RefreshConversion())?.View?.Candidates.Contains("京はいい天気") == true, 5000),
            string.Join(",", refreshed?.View?.Candidates ?? []));
        Assert.Equal("今日はいい天気", refreshed!.View!.Text);
    }

    /// <summary>
    /// 今日は|いい天気 と変換し、文全体の候補 (京は|いい天気) は <see cref="Start"/> まで答えず (null を返す)、答えられるようになったら <see cref="Changed"/> で知らせる変換エンジン。
    /// </summary>
    private sealed class LateNBest : IConversionEngine
    {
        private volatile bool _started;

        public int Generation => _started ? 1 : 0;

        public event Action? Changed;

        public void Start()
        {
            _started = true;
            Changed?.Invoke();
        }

        public bool HasSentences => true;

        public Task<IReadOnlyList<ConversionClause>?> ConvertAsync(string hiragana, string? before, CancellationToken cancel) =>
            Task.FromResult<IReadOnlyList<ConversionClause>?>(hiragana == "きょうはいいてんき" ? [new("きょうは", "今日は"), new("いいてんき", "いい天気")] : null);

        public Task<IReadOnlyList<IReadOnlyList<ConversionClause>>?> SentencesAsync(string hiragana, string? before, int max, CancellationToken cancel) =>
            Task.FromResult<IReadOnlyList<IReadOnlyList<ConversionClause>>?>(_started && hiragana == "きょうはいいてんき"
                ? [[new("きょうは", "今日は"), new("いいてんき", "いい天気")], [new("きょうは", "京は"), new("いいてんき", "いい天気")]]
                : null);

        public bool SetUserDictionary(IReadOnlyList<(string Reading, string Word, string Pos)> words) => false;

        public string? Reading(string text) => null;
    }
}
