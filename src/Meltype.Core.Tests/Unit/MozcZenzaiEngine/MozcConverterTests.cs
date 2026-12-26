// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Text;
using Meltype.Conversion;
using Meltype.Engines;
using Meltype.MozcZenzaiEngine;

namespace Meltype.Tests;

/// <summary>Mozc (mozc_server) の起動・起動し直し (本物の Mozc の代わりに、同じプロセスで答える <see cref="FakeMozc"/> を使う)。</summary>
public static class MozcConverterTests
{
    [Fact]
    public static void Mozc_ConvertReturnsTheCandidatesReceivedWithEachClause()
    {
        // 入力中の文節の候補は、ライブ変換と一緒に届いたこの候補から作る (候補のために別の要求を出さない)
        using var mozc = FakeMozc.Converter();
        Assert.Equal("可愛い", mozc.Convert("かわいいね", null)![0].Candidates![0]);
    }

    [Fact]
    public static void Hybrid_DoesNotWaitForMozcToStart()
    {
        using var starting = new ManualResetEventSlim();
        using var mozc = FakeMozc.Converter(starting);
        using var service = new ConversionService(new HybridConverter(mozc, Detection.KnownEnglish.Contains, budget: TimeSpan.FromMilliseconds(50)));
        using var notified = new ManualResetEventSlim();
        service.ResultReady += notified.Set;

        // 起動しているあいだ (READY を待っているあいだ) の変換は、予算を過ぎたら null を返し (呼び出し側はかなのまま見せる)、起動して答えたら知らせる
        mozc.WarmUp();
        Assert.True(Ask(service, "あ") is null, "起動を待たない (Mozc は起動の途中で止まっている)");
        starting.Set();
        Assert.True(notified.Wait(10000), "起動して答えたら知らせる");
        Assert.True(WaitConverted(service, "い"), "起動したら変換する");

        // Mozc が落ちたら、起動し直しを待たずに null を返し、起動し直したらまた変換する
        starting.Reset();
        Assert.True(Ask(service, "おちる") is null, "落ちた");
        Assert.True(Ask(service, "う") is null, "起動し直しを待たない (Mozc は起動の途中で止まっている)");
        starting.Set();
        Assert.True(WaitConverted(service, "え"), "起動し直したら変換する");
        Assert.True(mozc.IsAvailable, "起動し直せたので使える");
    }

    [Fact]
    public static void Hybrid_AnswersTheRequestMadeWhenItReportsThatMozcStarted()
    {
        // 起動を待っていた要求が上限の後に答えたら Changed で知らせる。知らせを受けて頼み直した変換が「起動中」で null を返すと、次の打鍵までかなのまま残る
        using var starting = new ManualResetEventSlim();
        using var mozc = FakeMozc.Converter(starting);
        var hybrid = new HybridConverter(mozc, Detection.KnownEnglish.Contains, budget: TimeSpan.FromMilliseconds(50));
        var redrawn = new TaskCompletionSource<IReadOnlyList<ConversionClause>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        hybrid.Changed += () => redrawn.TrySetResult(hybrid.Convert("い", null));

        mozc.WarmUp();
        Assert.True(hybrid.Convert("あ", null) is null, "起動を待たない (Mozc は起動の途中で止まっている)");
        starting.Set();
        Assert.True(redrawn.Task.Wait(10000), "起動して答えたら知らせる");
        Assert.Equal("い", redrawn.Task.Result?[0].Text);
    }

    [Fact]
    public static void Hybrid_ChangesGenerationWhenTheStartingMozcAnswers()
    {
        // Mozc の起動を待っている間の答え (Mozc で確かめていない Zenzai の答え) は、Mozc が答えたら控えを捨てて作り直させる
        using var starting = new ManualResetEventSlim();
        using var mozc = FakeMozc.Converter(starting);
        var hybrid = new HybridConverter(mozc, Detection.KnownEnglish.Contains, budget: TimeSpan.FromMilliseconds(50));
        using var answered = new ManualResetEventSlim();
        hybrid.Changed += answered.Set;

        mozc.WarmUp();
        Assert.True(hybrid.Convert("あ", null) is null, "起動を待たない");
        var whileStarting = hybrid.Generation;
        starting.Set();
        Assert.True(answered.Wait(10000), "起動して答えたら知らせる");
        Assert.NotEqual(whileStarting, hybrid.Generation);
    }

    [Fact]
    public static void Mozc_Reading_AsksTheHelper()
    {
        using var mozc = FakeMozc.Converter();
        Assert.Equal("かんじ", mozc.Reading("漢字"));
        Assert.True(mozc.Reading("読めない") is null, "逆変換できなければ null");
        Assert.True(mozc.IsAvailable, "逆変換できなくても使える");
        // かなだけの文字列は Mozc に聞かずにひらがなにする
        var hybrid = new HybridConverter(mozc, Detection.KnownEnglish.Contains);
        Assert.Equal("めるたいぷ", hybrid.Reading("メルタイプ"));
        Assert.Equal("かんじ", hybrid.Reading("漢字"));
    }

    [Fact]
    public static void Service_Sentences_AsksOnceAndKeepsTheAnswer()
    {
        var helper = new FakeMozc(FakeMozc.Answer, sentences: _ => "きょうは\x1f今日は\x1eいい\x1fいい\x1cきょうは\x1f京は\x1eいい\x1fいい");
        using var mozc = new MozcConverter(helper);
        using var service = new ConversionService(mozc);
        Assert.Equal("今日は|いい,京は|いい", Join(service.Sentences("きょうはいい", wait: true)));
        Assert.Equal("今日は|いい,京は|いい", Join(service.Sentences("きょうはいい", wait: true)));
        Assert.Equal(1, helper.Requests.Count(r => r.StartsWith("S\t", StringComparison.Ordinal)));

        // ユーザー辞書が変われば答えも変わるので、控えを使わない
        service.SetUserDictionary([("めるたいぷ", "Meltype", "名詞")]);
        service.Sentences("きょうはいい", wait: true);
        Assert.Equal(2, helper.Requests.Count(r => r.StartsWith("S\t", StringComparison.Ordinal)));

        static string Join(IReadOnlyList<IReadOnlyList<ConversionClause>>? sentences) =>
            string.Join(",", sentences!.Select(s => string.Join("|", s.Select(c => c.Text))));
    }

    [Fact]
    public static void Mozc_WithoutSentences_DoesNotAsk()
    {
        // Android の Mozc (コールバックで答える) は文全体の候補を返さない
        var helper = new FakeMozc(FakeMozc.Answer);
        using var mozc = new MozcConverter(helper);
        Assert.True(!mozc.HasSentences);
        Assert.True(mozc.Sentences("きょうはいい", 5) is null);
        Assert.DoesNotContain(helper.Requests, r => r.StartsWith("S\t", StringComparison.Ordinal));
    }

    [Fact]
    public static void Service_CachedOnly_DoesNotAskTheEngine()
    {
        // 見せる答えを探すだけの問い合わせ (再描画) は、変換エンジンへの依頼を出さない
        var helper = new FakeMozc((_, reading) => reading + "\x1f" + reading.ToUpperInvariant());
        using var mozc = FakeMozc.Converter(helper);
        using var service = new ConversionService(mozc);
        Assert.True(service.Live("かな", cachedOnly: true).Convert("かな", null, ConversionUse.Sentence) is null, "控えに無ければ null");
        Assert.Equal(0, helper.Requests.Count(r => r.StartsWith("C\t", StringComparison.Ordinal)));

        Assert.True(Ask(service, "かな") is not null, "ふつうの問い合わせは答えを待つ");
        var requests = helper.Requests.Count;
        Assert.True(service.Live("かな", cachedOnly: true).Convert("かな", null, ConversionUse.Sentence) is not null, "控えにあれば返す");
        Assert.Equal(requests, helper.Requests.Count);
    }

    [Fact]
    public static void Hybrid_UsesMozcWhenZenzaiCannotAnswer()
    {
        // Zenzai を使わない設定・入っていない PC では、Mozc の答えを返す
        var helper = new FakeMozc((_, reading) => reading + "\x1f漢字");
        using var mozc = FakeMozc.Converter(helper);
        using var zenzai = new ZenzaiConverter("/no/such/llama-server", "/no/such.gguf", "/no/such/zenzai-servers");
        Assert.Equal("漢字", new HybridConverter(mozc, Detection.KnownEnglish.Contains, () => zenzai).Convert("かんじ", null)?[0].Text);
        Assert.Equal("漢字", new HybridConverter(mozc, Detection.KnownEnglish.Contains).Convert("かんじ", null)?[0].Text);
    }

    [Fact]
    public static void ZenzaiAnswer_DropsReadingNotTypedYet()
    {
        // Issue #1511: - の後の にゅうりょ を、Zenzai が 入力 と続きまで補って変換する。実際の Mozc の候補と逆変換の読み
        var helper = new FakeMozc(
            (_, reading) => reading switch
            {
                "ぶんぴ" => "ぶんぴ\x1f分泌",
                "せっていをへんこ" => "せっていを\x1f設定を\x1eへん\x1f変\x1eこ\x1f娘",
                _ => reading + '\x1f' + reading,
            },
            text => text switch { "入力" => "にゅうりょく", "設定を変更" => "せっていをへんこう", "設定を" => "せっていを", "分泌" => "ぶんぴつ", _ => "" });
        using var mozc = FakeMozc.Converter(helper);
        Assert.Equal("にゅうりょ", Drop(mozc, "にゅうりょ", "入力"), "打っていない く まで補った答え");
        Assert.Equal("設定をへんこ", Drop(mozc, "せっていをへんこ", "設定を変更"), "打ち終えた前の文節は変換したまま");
        Assert.Equal("入力", Drop(mozc, "にゅうりょく", "入力"), "打ち終えた語");
        Assert.Equal("分泌", Drop(mozc, "ぶんぴ", "分泌"), "逆変換の読みが長くても、Mozc の候補にある");
    }

    private static string Drop(MozcConverter mozc, string hiragana, string answer) =>
        mozc.BuildNow(hiragana, answer, mozc.Segments(hiragana)!) is null ? HybridConverter.DropUntypedReading(mozc, hiragana, answer, Detection.KnownEnglish.Contains) ?? answer : answer;

    private static IReadOnlyList<ConversionClause>? Ask(ConversionService service, string reading) =>
        service.Convert(reading, null, ConversionUse.Sentence, wait: true);

    // 起動の途中は答えずに null を返すので、起動が終わって答えるまで聞き直す (時間の上限は、壊れて終わらないときに止めるため)
    private static bool WaitConverted(ConversionService service, string reading) =>
        SpinWait.SpinUntil(() => Ask(service, reading) is [{ Text: var text }] && text == reading, 10000);
}
