// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Text;
using Meltype.Conversion;
using Meltype.Conversion.Engines;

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
    public static void Service_UserDictionaryArrivingBeforeTheAnswerIsRead_ConvertsAgain()
    {
        // ユーザー辞書を渡すと控えの世代が変わる。ワーカーが答えを控えてから、待っていた変換が控えを読むまでの間に渡されると、
        // 答えを待つ変換 (Deadline なし) が null を返していた (RuntimeTests.MissingZenzai_ConvertsWithInProcessMozc が負荷の高いときに落ちた)
        using var mozc = new MozcConverter(new FakeMozc(FakeMozc.Answer));
        using var service = new ConversionService(mozc);
        var sent = false;
        service.ResultReady += () =>
        {
            if (sent) return;
            sent = true;
            mozc.SetUserDictionary([("めるたいぷ", "Meltype", "名詞")]);
        };
        Assert.True(service.Convert("きょう", null, ConversionUse.Sentence, Deadline.Unbounded) is [{ Text: "今日" }]);
        Assert.True(sent);
    }

    [Fact]
    public static void Mozc_StartsInBackground_AndTheServiceDoesNotWaitForIt()
    {
        using var starting = new ManualResetEventSlim();
        using var mozc = FakeMozc.Converter(starting);
        using var service = new ConversionService(mozc);

        // 起動しているあいだ (READY を待っているあいだ) の変換は、待たずに null を返す (呼び出し側はかなのまま見せる)
        mozc.WarmUp();
        Assert.True(Ask(service, "あ", Deadline.Expired) is null, "起動を待たない (Mozc は起動の途中で止まっている)");
        starting.Set();
        Assert.True(WaitConverted(service, "い"), "起動したら変換する");

        // Mozc が落ちたら、起動し直しを待たずに null を返し、起動し直したらまた変換する
        starting.Reset();
        Assert.True(Ask(service, "おちる", Deadline.Unbounded) is null, "落ちた");
        Assert.True(Ask(service, "う", Deadline.Expired) is null, "起動し直しを待たない (Mozc は起動の途中で止まっている)");
        starting.Set();
        Assert.True(WaitConverted(service, "え"), "起動し直したら変換する");
        Assert.True(mozc.IsAvailable, "起動し直せたので使える");
    }

    [Fact]
    public static void Mozc_Reading_AsksTheHelper()
    {
        using var mozc = FakeMozc.Converter();
        Assert.Equal("かんじ", mozc.Reading("漢字"));
        Assert.True(mozc.Reading("読めない") is null, "逆変換できなければ null");
        Assert.True(mozc.IsAvailable, "逆変換できなくても使える");
        // かなだけの文字列は Mozc に聞かずにひらがなにする
        var hybrid = new HybridConverter(mozc);
        Assert.Equal("めるたいぷ", hybrid.Reading("メルタイプ"));
        Assert.Equal("かんじ", hybrid.Reading("漢字"));
    }


    [Fact]
    public static void Service_CachedOnly_DoesNotAskTheEngine()
    {
        // 見せる答えを探すだけの問い合わせは、変換エンジンへの依頼を出さない (出すと、最後の 1 件だけを処理するワーカーで、本当に要る依頼を上書きする)
        var helper = new FakeMozc((_, reading) => reading + "\x1f" + reading.ToUpperInvariant());
        using var mozc = new MozcConverter(helper);
        using var service = new ConversionService(mozc);
        Assert.True(service.Live("かな", cachedOnly: true).Convert("かな", null, ConversionUse.Sentence) is null, "控えに無ければ null");
        Assert.Equal(0, helper.Requests.Count(r => r.StartsWith("C\t", StringComparison.Ordinal)));

        Assert.True(Ask(service, "かな", Deadline.Unbounded) is not null, "ふつうの問い合わせは答えを待つ");
        var requests = helper.Requests.Count;
        Assert.True(service.Live("かな", cachedOnly: true).Convert("かな", null, ConversionUse.Sentence) is not null, "控えにあれば返す");
        Assert.Equal(requests, helper.Requests.Count);
    }

    [Fact]
    public static void Hybrid_UsesMozcWhenZenzaiCannotAnswer()
    {
        // Zenzai を使わない設定・入っていない PC では、Mozc の答えを返す
        var helper = new FakeMozc((_, reading) => reading + "\x1f漢字");
        using var mozc = new MozcConverter(helper);
        using var zenzai = new ZenzaiConverter("/no/such/llama-server", "/no/such.gguf", "/no/such/zenzai-servers");
        Assert.Equal("漢字", new HybridConverter(mozc, () => zenzai).Convert("かんじ", null)?[0].Text);
        Assert.Equal("漢字", new HybridConverter(mozc).Convert("かんじ", null)?[0].Text);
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
        using var mozc = new MozcConverter(helper);
        Assert.Equal("にゅうりょ", Drop(mozc, "にゅうりょ", "入力"), "打っていない く まで補った答え");
        Assert.Equal("設定をへんこ", Drop(mozc, "せっていをへんこ", "設定を変更"), "打ち終えた前の文節は変換したまま");
        Assert.Equal("入力", Drop(mozc, "にゅうりょく", "入力"), "打ち終えた語");
        Assert.Equal("分泌", Drop(mozc, "ぶんぴ", "分泌"), "逆変換の読みが長くても、Mozc の候補にある");
    }

    private static string Drop(MozcConverter mozc, string hiragana, string answer) =>
        mozc.BuildNow(hiragana, answer, mozc.Segments(hiragana)!) is null ? HybridConverter.DropUntypedReading(mozc, hiragana, answer) ?? answer : answer;

    private static IReadOnlyList<ConversionClause>? Ask(ConversionService service, string reading, Deadline deadline) =>
        service.Convert(reading, null, ConversionUse.Sentence, deadline);

    // 起動の途中は答えずに null を返すので、起動が終わって答えるまで聞き直す (時間の上限は、壊れて終わらないときに止めるため)
    private static bool WaitConverted(ConversionService service, string reading) =>
        SpinWait.SpinUntil(() => Ask(service, reading, Deadline.Unbounded) is [{ Text: var text }] && text == reading, 10000);
}
