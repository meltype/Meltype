// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Net;
using System.Text;
using System.Text.Json;
using Meltype.Config;
using Meltype.Conversion;
using Meltype.Conversion.Engines;
using Meltype.Engines;
using Microsoft.Extensions.Time.Testing;

namespace Meltype.Tests;

/// <summary>Zenzai (llama-server の /completion) の変換。本物のサーバーの代わりに、同じ形で答える小さな HTTP サーバーを動かす。</summary>
public static class ZenzaiConverterTests
{
    private sealed class FakeServer : IDisposable
    {
        private readonly HttpListener _listener;
        public List<string> Prompts { get; } = [];
        public List<string?> Authorizations { get; } = [];
        public int Status { get; set; } = 200;
        public Func<string, string> Answer { get; set; } = _ => "";
        public Func<string, string?>? ProbeResponse { get; set; }
        public string? RawBody { get; set; }
        public Uri Endpoint { get; }

        public FakeServer()
        {
            for (var tries = 0; tries < 20; tries++)
            {
                var port = Random.Shared.Next(20000, 32768);
                _listener = new HttpListener();
                try
                {
                    _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
                    _listener.Start();
                    Endpoint = new Uri($"http://127.0.0.1:{port}/");
                    Task.Run(Loop);
                    return;
                }
                catch (HttpListenerException) { _listener.Close(); }
            }
            throw new InvalidOperationException("テスト用の llama-server をどのポートでも始められませんでした");
        }

        private void Loop()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try { context = _listener.GetContext(); }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
                _ = Task.Run(() =>
                {
                    try { Respond(context); }
                    catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException) { }
                });
            }
        }

        private void Respond(HttpListenerContext context)
        {
            var body = new StreamReader(context.Request.InputStream, Encoding.UTF8).ReadToEnd();
            var prompt = "";
            var isProbe = false;
            if (body.Length > 0)
            {
                var doc = JsonElement.Parse(body);
                prompt = doc.GetProperty("prompt").GetString() ?? "";
                isProbe = doc.TryGetProperty("n_predict", out var np) && np.GetInt32() == 0;
            }
            lock (Prompts)
            {
                Prompts.Add(prompt);
                Authorizations.Add(context.Request.Headers["Authorization"]);
            }
            context.Response.StatusCode = Status;
            if (isProbe && ProbeResponse?.Invoke(prompt) is { } probeJson)
            {
                context.Response.ContentType = "application/json";
                var probeBytes = Encoding.UTF8.GetBytes(probeJson);
                context.Response.OutputStream.Write(probeBytes);
                context.Response.Close();
                return;
            }
            context.Response.ContentType = "text/event-stream";
            // ストリームの形 (ZenzaiConverter は "stream": true で頼む)。答えを 1 行で送り、最後の行で終わりを知らせる
            var bytes = Encoding.UTF8.GetBytes(RawBody ?? $"data: {JsonSerializer.Serialize(new { content = Answer(prompt), stop = false })}\n\ndata: {JsonSerializer.Serialize(new { content = "", stop = true })}\n\n");
            context.Response.OutputStream.Write(bytes);
            context.Response.Close();
        }

        public void Dispose() => _listener.Close();
    }

    private static ZenzaiConverter Zenzai(FakeServer server, TimeProvider? time = null) =>
        new(server.Endpoint, time ?? new FakeTimeProvider());

    private static string? Answer(ZenzaiConverter zenzai, string reading, string? before = null, CancellationToken late = default, CancellationToken cancel = default) =>
        zenzai.AnswerAsync(reading, before, late, cancel).GetAwaiter().GetResult();

    private static string Text(IReadOnlyList<ConversionClause>? clauses) => clauses is null ? "(変換できなかった)" : string.Concat(clauses.Select(c => c.Text));

    private static string ReadingIn(string prompt)
    {
        var start = prompt.IndexOf((char)0xEE00) + 1;
        var end = prompt.IndexOf((char)0xEE01, start);
        return string.Concat(prompt[start..(end < 0 ? prompt.Length : end)].Select(c => c is >= 'ァ' and <= 'ヶ' ? (char)(c - 0x60) : c));
    }

    [Fact]
    public static void Prompt_UsesKatakanaAndContext()
    {
        Assert.Equal("キョウ", ZenzaiConverter.Prompt("きょう", null), "文脈なし");
        Assert.Equal("この本はアツイ", ZenzaiConverter.Prompt("あつい", "この本は"), "v3 では文脈を前に置く");
        Assert.Equal("ー、。ABC", ZenzaiConverter.ToKatakana("ー、。ABC"), "かな以外はそのまま");
        // #2231: zenz は全角の記号を読めず、＊にほんご＊ を ô日本語瑤 にする
        Assert.Equal("10%#ハッシュハ*", ZenzaiConverter.Prompt("＃はっしゅは＊", "１０％"), "全角の英数字・記号は半角");
    }

    [Fact]
    public static void Clean_RemovesEndMarks()
    {
        Assert.Equal("今日", ZenzaiConverter.Clean("今日</s>")!, "EOS");
        Assert.Equal("今日", ZenzaiConverter.Clean(" 今日ゴミ")!, "区切り記号以降");
        Assert.Equal("辞書の", ZenzaiConverter.Clean("辞書の\uEE08前の文章")!, "境界記号以降");
        Assert.True(ZenzaiConverter.Clean("</s>") is null, "空は null");
    }

    [Fact]
    public static void Clean_RejectsModelOutputWithInvalidText()
    {
        foreach (var output in new[] { "今日は\0で", "今日は\uFFFDで", "今日は\uE001で", "今日は\u200Bで", "今日は\u2028で" })
            Assert.Equal<string?>(null, ZenzaiConverter.Clean(output), output);
        Assert.Equal("𠮷野", ZenzaiConverter.Clean(" 𠮷野 </s> "), "補助面の有効な漢字は変換候補に使える");
    }

    [Fact]
    public static void IsPlausible_RejectsRunawayRepeats()
    {
        Assert.True(!ZenzaiConverter.IsPlausible("はーどうぇ", "ハードウェアウェアウェアウェアウェアウェア"), "繰り返し続けた答え");
        Assert.True(!ZenzaiConverter.IsPlausible("はーどうぇ", "ハードウェアウェア"), "2 回の繰り返し");
        Assert.True(!ZenzaiConverter.IsPlausible("きょうはで", "今日はでで"), "同じ字が続く答え");
        Assert.True(!ZenzaiConverter.IsPlausible("なまえ", "名前は魚の"), "直前の文節の混入");
        Assert.True(!ZenzaiConverter.IsPlausible("はははははは", "ははははは"), "1 文字落ちた答え");
        Assert.True(ZenzaiConverter.IsPlausible("はーどうぇ", "ハードウェ"), "打ちかけのまま");
        Assert.True(ZenzaiConverter.IsPlausible("きょうはで", "今日はで"), "今日はで");
        Assert.True(ZenzaiConverter.IsPlausible("はたはたはた", "ハタハタハタ"), "読みにある繰り返し");
        Assert.True(ZenzaiConverter.IsPlausible("すごーーーーい", "すごーーーーい"), "長音の連続");
        Assert.True(ZenzaiConverter.IsPlausible("きょうはいいてんき", "今日はいい天気"), "漢字");
        Assert.True(ZenzaiConverter.IsPlausible("さんかげつ", "三ヶ月"), "ヶ は漢字と同じ");
        Assert.True(ZenzaiConverter.IsPlausible("ほんとう?", "本当？"), "全角の記号");
        Assert.True(ZenzaiConverter.IsPlausible("2026ねん", "2026年"), "数字");
        Assert.True(ZenzaiConverter.IsPlausible("macOSなー", "macOSなー"), "読みの英字はそのまま");
    }

    [Fact]
    public static void NoContext_UsesNeutralSentenceStart()
    {
        using var server = new FakeServer { Answer = _ => "今日</s>" };
        using var zenzai = Zenzai(server);
        Assert.Equal("今日", Answer(zenzai, "きょう", null));
        Assert.Single(server.Prompts);
        Assert.Equal("。キョウ", server.Prompts[0], "文脈が無いときは「。」を文脈にする");
    }

    [Fact]
    public static void Context_IsTheTextBeforeTheCaret_EnglishIncluded()
    {
        using var server = new FakeServer { Answer = _ => "答え</s>" };
        using var zenzai = Zenzai(server);
        var converter = new EngineConverter(Detection.CompositionDetector.CreateDefault().Engine, () => zenzai, new FakeTimeProvider()) { HybridScoring = false };
        // Zenzai に渡した文脈 (文の U+EE02 から、読みの U+EE00 の前まで)
        string ContextOf(string reading, string? before)
        {
            _ = converter.ConvertAsync(reading, before, CancellationToken.None).GetAwaiter().GetResult();
            string prompt;
            lock (server.Prompts) prompt = server.Prompts.Last(p => ReadingIn(p) == reading);
            return prompt[(prompt.IndexOf('\uEE02') + 1)..prompt.IndexOf('\uEE00')];
        }
        // 英単語の後ろの「に」は助詞 (GitHub + にわたるこうじ → に渡る工事)。英語の文脈を捨てると、Zenzai は 庭田るこうじ と読む
        Assert.Equal("GitHub", ContextOf("にわたるこうじ", "GitHub "), "英語もそのまま");
        Assert.Equal("昨日は雨でしたが、今日は", ContextOf("きょう", "昨日は雨でしたが、\n今日は"), "改行を除いて文をまたぐ");
        Assert.Equal("。", ContextOf("にわにはながさいている", null), "前の文脈が無ければ文の始まり");
    }

    [Fact]
    public static void JapaneseAfterEnglish_InTheSameComposition_IsAskedWithTheEnglish()
    {
        // github と続けて打った についてはなす は、github も読みに入れて Zenzai に頼む (日本語の区間だけを頼むと、「に」を語の頭と読む)。英字は表記 (GitHub) でなく打ったまま
        using var server = new FakeServer { Answer = p => ReadingIn(p) == "githubについてはなす" ? "githubについて話す</s>" : ReadingIn(p) };
        using var zenzai = Zenzai(server);
        var converter = new EngineConverter(Detection.CompositionDetector.CreateDefault().Engine, () => zenzai, new FakeTimeProvider()) { HybridScoring = false };
        var session = new TestSession(() => new Settings { LiveConversion = true }, converter);
        SessionFacadeTests.Type(session, "githubnitsuitehanasu", before: "昨日は");
        SpinWait.SpinUntil(() => { lock (server.Prompts) return server.Prompts.Any(p => ReadingIn(p) == "githubについてはなす"); }, 5000);
        List<string> asked;
        lock (server.Prompts) asked = server.Prompts.Where(p => ReadingIn(p) == "githubについてはなす").ToList();
        Assert.True(asked.Count > 0 && asked.All(p => p.Contains("昨日は" + (char)0xEE00, StringComparison.Ordinal)), "依頼: " + string.Join(" / ", asked));
    }

    [Theory]
    [InlineData("GitHubに付いて話す</s>", "に付いて話す", true)]
    [InlineData("GitHub に付いて話す</s>", "に付いて話す", true)]
    [InlineData("ＧｉｔＨｕｂに付いて話す</s>", "に付いて話す", true)]
    [InlineData("別の答え</s>", "について話す", false)]
    public static void EngineConverter_StripsEnglishPrefixFromZenzaiAnswer(string answer, string expected, bool fromZenzai)
    {
        using var server = new FakeServer { Answer = _ => answer };
        using var zenzai = Zenzai(server);
        var converter = new EngineConverter(Detection.CompositionDetector.CreateDefault().Engine, () => zenzai, new FakeTimeProvider()) { HybridScoring = false };
        var clauses = converter.ConvertAsync("についてはなす", "昨日はgithub", CancellationToken.None).GetAwaiter().GetResult();
        Assert.Equal(expected, Text(clauses));
        Assert.Equal(fromZenzai, clauses!.All(c => c.Zenzai));
    }

    [Fact]
    public static void EngineConverter_ChunksAtPunctuationAndCachesPrefix()
    {
        using var server = new FakeServer
        {
            Answer = p => ReadingIn(p) switch
            {
                "きょうはあめなので、" => "今日は雨なので、</s>",
                "いえにいます" => "家に居ます</s>",
                "いえにいますよ" => "家に居ますよ</s>",
                var r => r + "</s>",
            },
        };
        using var zenzai = Zenzai(server);
        var converter = new EngineConverter(Detection.CompositionDetector.CreateDefault().Engine, () => zenzai, new FakeTimeProvider()) { HybridScoring = false };
        // 読点までを先に変換してキャッシュに入った状態で後ろを打ち続けると、前半を再推論せず後半だけ Zenzai に渡す
        var prefix = converter.ConvertAsync("きょうはあめなので、", "", CancellationToken.None).GetAwaiter().GetResult();
        Assert.Equal("今日は雨なので、", Text(prefix));
        var first = converter.ConvertAsync("きょうはあめなので、いえにいます", "", CancellationToken.None).GetAwaiter().GetResult();
        Assert.Equal("今日は雨なので、家に居ます", Text(first));
        var second = converter.ConvertAsync("きょうはあめなので、いえにいますよ", "", CancellationToken.None).GetAwaiter().GetResult();
        Assert.Equal("今日は雨なので、家に居ますよ", Text(second));
        lock (server.Prompts)
        {
            Assert.Equal(1, server.Prompts.Count(p => ReadingIn(p) == "きょうはあめなので、"), "読点までの前半は 2 回目以降キャッシュを使い回す");
            Assert.Contains(server.Prompts, p => ReadingIn(p) == "いえにいますよ" && p.Contains("今日は雨なので、" + (char)0xEE00, StringComparison.Ordinal));
        }
    }

    [Fact]
    public static void Service_AnswersLater_AndNotifies()
    {
        using var server = new FakeServer { Answer = p => p.Contains("キョウ") ? "今日</s>" : "" };
        using var zenzai = Zenzai(server);
        var converter = new EngineConverter(Detection.CompositionDetector.CreateDefault().Engine, () => zenzai, new FakeTimeProvider()) { HybridScoring = false };
        using var service = new ConversionService(converter);
        using var ready = new ManualResetEventSlim();
        service.ResultReady += ready.Set;

        Assert.Null(service.Convert("きょう", "朝", ConversionUse.Sentence, wait: false));
        Assert.True(ready.Wait(5000), "答えが届いたら知らせる");
        Assert.Equal("今日", Text(service.Convert("きょう", "朝", ConversionUse.Sentence, wait: false)));
        Assert.Equal(1, server.Prompts.Count, "同じ要求を 2 回送らない");

        server.Answer = _ => "単位</s>";
        Assert.Equal("単位", Text(service.Convert("たんい", "朝", ConversionUse.Sentence, wait: true)));
    }

    [Theory]
    [InlineData("こんばんは", "こんばんは")]
    [InlineData("おはよう", "今晩は")]
    public static void EngineConverter_WritesWhatZenzaiWrote(string answer, string expected)
    {
        using var server = new FakeServer { Answer = _ => answer };
        using var zenzai = Zenzai(server);
        var converter = new EngineConverter(Detection.CompositionDetector.CreateDefault().Engine, () => zenzai, new FakeTimeProvider()) { HybridScoring = false };
        Assert.Equal(expected, Text(converter.ConvertAsync("こんばんは", "", CancellationToken.None).GetAwaiter().GetResult()));
    }

    [Fact]
    public static void HybridScoring_SkipsZenzaiWhenV2IsConfident()
    {
        using var server = new FakeServer { Answer = _ => "開館覚える</s>" };
        using var zenzai = Zenzai(server);
        var converter = new EngineConverter(Detection.CompositionDetector.CreateDefault().Engine, () => zenzai, new FakeTimeProvider()) { HybridScoring = true };
        var clauses = converter.ConvertAsync("かいかんおぼえる", "", CancellationToken.None).GetAwaiter().GetResult();
        Assert.Equal("快感覚える", Text(clauses));
        Assert.Equal("v2-confident", converter.LastTier);
        Assert.Empty(server.Prompts);
    }

    [Fact]
    public static void HybridScoring_ReranksAmbiguousCandidatesWithProbe()
    {
        using var server = new FakeServer
        {
            ProbeResponse = p => p.EndsWith('遺')
                ? """{"completion_probabilities":[{"top_logprobs":[{"token":"志","logprob":-0.05}]}]}"""
                : p.EndsWith('意')
                    ? """{"completion_probabilities":[{"top_logprobs":[{"token":"志","logprob":-0.5}]}]}"""
                    : """{"completion_probabilities":[{"top_logprobs":[{"token":"遺","logprob":-0.15},{"token":"意","logprob":-2.5}]}]}""",
        };
        using var zenzai = Zenzai(server);
        var converter = new EngineConverter(Detection.CompositionDetector.CreateDefault().Engine, () => zenzai, new FakeTimeProvider()) { HybridScoring = true };
        var clauses = converter.ConvertAsync("かれのいしをつぐ", "", CancellationToken.None).GetAwaiter().GetResult();
        Assert.Equal("彼の遺志を継ぐ", Text(clauses));
        Assert.Equal("hybrid-rerank", converter.LastTier);
        Assert.NotEmpty(server.Prompts);
    }

    [Fact]
    public static void HybridScoring_SecondTokenVerificationPreventsPrefixFalsePositive()
    {
        using var server = new FakeServer
        {
            ProbeResponse = p => p.EndsWith('ご')
                ? """{"completion_probabilities":[{"top_logprobs":[{"token":"飯","logprob":-0.5},{"token":"判","logprob":-2.6}]}]}"""
                : p.EndsWith('誤')
                    ? """{"completion_probabilities":[{"top_logprobs":[{"token":"判","logprob":-0.05}]}]}"""
                    : """{"completion_probabilities":[{"top_logprobs":[{"token":"ご","logprob":-0.52},{"token":"誤","logprob":-1.96}]}]}""",
        };
        using var zenzai = Zenzai(server);
        var converter = new EngineConverter(Detection.CompositionDetector.CreateDefault().Engine, () => zenzai, new FakeTimeProvider()) { HybridScoring = true };
        var clauses = converter.ConvertAsync("ごはんてい", "", CancellationToken.None).GetAwaiter().GetResult();
        Assert.Equal("誤判定", Text(clauses));
        Assert.Equal("hybrid-keep", converter.LastTier);
    }

    [Fact]
    public static void HybridScoring_FallsBackToGenerationWhenTopTokenNotInV2()
    {
        using var server = new FakeServer
        {
            ProbeResponse = _ => """{"completion_probabilities":[{"top_logprobs":[{"token":"キチゲ","logprob":-0.05},{"token":"基地","logprob":-4.0}]}]}""",
            Answer = _ => "キチゲ解放</s>",
        };
        using var zenzai = Zenzai(server);
        var converter = new EngineConverter(Detection.CompositionDetector.CreateDefault().Engine, () => zenzai, new FakeTimeProvider()) { HybridScoring = true };
        var clauses = converter.ConvertAsync("きちげかいほう", "", CancellationToken.None).GetAwaiter().GetResult();
        Assert.Equal("キチゲ解放", Text(clauses));
        Assert.Equal("generate", converter.LastTier);
    }

    [Fact]
    public static void HybridScoring_CachesExactAndSettledClausesAcrossKeystrokes()
    {
        using var server = new FakeServer
        {
            ProbeResponse = p => p.EndsWith('遺')
                ? """{"completion_probabilities":[{"top_logprobs":[{"token":"志","logprob":-0.05}]}]}"""
                : p.EndsWith('意')
                    ? """{"completion_probabilities":[{"top_logprobs":[{"token":"志","logprob":-0.5}]}]}"""
                    : """{"completion_probabilities":[{"top_logprobs":[{"token":"遺","logprob":-0.15},{"token":"意","logprob":-2.5}]}]}""",
        };
        using var zenzai = Zenzai(server);
        var converter = new EngineConverter(Detection.CompositionDetector.CreateDefault().Engine, () => zenzai, new FakeTimeProvider()) { HybridScoring = true };

        // 1 回目: 彼の遺志を継ぐ → Zenzai 採点してキャッシュに保存
        var first = converter.ConvertAsync("かれのいしをつぐ", "", CancellationToken.None).GetAwaiter().GetResult();
        Assert.Equal("彼の遺志を継ぐ", Text(first));
        int afterFirst;
        lock (server.Prompts) afterFirst = server.Prompts.Count;
        Assert.True(afterFirst > 0);

        // 2 回目 (同じ読み: Space 押下や Backspace 復帰) → 完全一致キャッシュで 0 HTTP
        var repeat = converter.ConvertAsync("かれのいしをつぐ", "", CancellationToken.None).GetAwaiter().GetResult();
        Assert.Equal("彼の遺志を継ぐ", Text(repeat));
        Assert.Equal("cache", converter.LastTier);
        lock (server.Prompts) Assert.Equal(afterFirst, server.Prompts.Count);

        // 3 回目 (後ろに文節を打ち足す: 彼の遺志を継ぐので) → 確定済み文節キャッシュで「いしを」は再採点しない
        var extended = converter.ConvertAsync("かれのいしをつぐので", "", CancellationToken.None).GetAwaiter().GetResult();
        Assert.Equal("彼の遺志を継ぐので", Text(extended));
        Assert.Equal("clause-cache", converter.LastTier);
        lock (server.Prompts) Assert.Equal(afterFirst, server.Prompts.Count);
    }

    [Fact]
    public static void HybridScoring_DoesNotCacheAnswersCutShortByTheBudget()
    {
        var time = new FakeTimeProvider();
        using var server = new FakeServer
        {
            ProbeResponse = p =>
            {
                // 2 トークン目の確認の間に、1 回の変換の時間切れになる
                if (p.EndsWith('遺') || p.EndsWith('意')) time.Advance(EngineConverter.DefaultBudget);
                return """{"completion_probabilities":[{"top_logprobs":[{"token":"遺","logprob":-0.15},{"token":"意","logprob":-2.5}]}]}""";
            },
        };
        using var zenzai = Zenzai(server);
        var converter = new EngineConverter(Detection.CompositionDetector.CreateDefault().Engine, () => zenzai, time) { HybridScoring = true };
        converter.ConvertAsync("かれのいしをつぐ", "", CancellationToken.None).GetAwaiter().GetResult();
        Assert.StartsWith("hybrid", converter.LastTier, StringComparison.Ordinal);
        converter.ConvertAsync("かれのいしをつぐ", "", CancellationToken.None).GetAwaiter().GetResult();
        Assert.False(converter.LastTier is "cache" or "clause-cache", converter.LastTier);
    }

    [Fact]
    public static void ZenzaiConverter_CachesRepeatedAnswersAndProbes()
    {
        using var server = new FakeServer
        {
            Answer = _ => "今日</s>",
            ProbeResponse = _ => """{"completion_probabilities":[{"top_logprobs":[{"token":"遺","logprob":-0.1}]}]}""",
        };
        using var zenzai = Zenzai(server);
        Assert.Equal("今日", Answer(zenzai, "きょう", null));
        Assert.Equal("今日", Answer(zenzai, "きょう", null));
        var p1 = zenzai.ProbeNextAsync("かれのいしをつぐ", "", "彼の", 32, CancellationToken.None, CancellationToken.None).GetAwaiter().GetResult();
        var p2 = zenzai.ProbeNextAsync("かれのいしをつぐ", "", "彼の", 16, CancellationToken.None, CancellationToken.None).GetAwaiter().GetResult();
        Assert.NotNull(p1);
        Assert.NotNull(p2);
        Assert.Equal(2, zenzai.HttpRequests);
        Assert.Equal(2, zenzai.CacheHits);
        lock (server.Prompts) Assert.Equal(2, server.Prompts.Count);
    }

    [Fact]
    public static void ServerErrors_FallBackAndGiveUp()
    {
        using var server = new FakeServer { Status = 500 };
        using var zenzai = Zenzai(server);
        for (var i = 0; i < 3; i++) Assert.Null(Answer(zenzai, "あ" + new string('い', i), "前の文"));
        Assert.False(zenzai.IsAvailable, "3 回失敗したら諦める");
        Assert.False(new ZenzaiConverter("/no/such/llama-server", "/no/such.gguf", new ZenzaiDevice.Cpu(), "/no/such/zenzai-servers").IsAvailable, "実行ファイルが無ければ使えない");
    }

    [Fact]
    public static void MalformedAnswers_FallBackAndGiveUp()
    {
        using var server = new FakeServer { RawBody = "data: {\"content\":1,\"stop\":true}\n\n" };
        using var zenzai = Zenzai(server);
        for (var i = 0; i < 3; i++) Assert.Null(Answer(zenzai, "あ" + new string('い', i), "前の文"));
        Assert.True(zenzai.GaveUp, "形の違う答えが続いたら諦める");
        int asked;
        lock (server.Prompts) asked = server.Prompts.Count;
        Assert.Null(Answer(zenzai, "う", "前の文"));
        lock (server.Prompts) Assert.Equal(asked, server.Prompts.Count, "諦めた Zenzai には、もう頼まない");
    }

    [Fact]
    public static void SlowServer_PausesZenzaiForAWhile()
    {
        var time = new FakeTimeProvider();
        using var release = new ManualResetEventSlim();
        using var server = new FakeServer { Answer = _ => { release.Wait(); return "遅い"; } };
        using var zenzai = Zenzai(server, time);
        using var late = new CancellationTokenSource(EngineConverter.DefaultBudget, time);
        var pending = zenzai.AnswerAsync("あ", "前の文", late.Token, CancellationToken.None);
        Assert.True(SpinWait.SpinUntil(() => { lock (server.Prompts) return server.Prompts.Count == 1; }, 5000));
        time.Advance(EngineConverter.DefaultBudget);
        Assert.Null(pending.GetAwaiter().GetResult());
        Assert.True(zenzai.IsResting, "遅いあいだは休む");
        var before = server.Prompts.Count;
        Assert.Null(Answer(zenzai, "い", "前の文"));
        Assert.Equal(before, server.Prompts.Count, "遅いあいだはサーバーに頼まない");
        Assert.True(zenzai.IsAvailable, "遅いだけでは諦めない");
        release.Set();
    }

    [Fact]
    public static void ServerThatNeverAnswers_IsGivenUp()
    {
        var time = new FakeTimeProvider();
        using var release = new ManualResetEventSlim();
        using var server = new FakeServer { Answer = _ => { release.Wait(); return "遅い"; } };
        using var zenzai = Zenzai(server, time);

        void TimeOut(string reading)
        {
            int count;
            lock (server.Prompts) count = server.Prompts.Count;
            using var late = new CancellationTokenSource(EngineConverter.DefaultBudget, time);
            var task = zenzai.AnswerAsync(reading, "前の文", late.Token, CancellationToken.None);
            Assert.True(SpinWait.SpinUntil(() => { lock (server.Prompts) return server.Prompts.Count > count; }, 5000));
            time.Advance(EngineConverter.DefaultBudget);
            Assert.Null(task.GetAwaiter().GetResult());
        }

        TimeOut("う");
        time.Advance(ZenzaiConverter.GiveUpAfter - TimeSpan.FromSeconds(2));
        TimeOut("うい");
        Assert.False(zenzai.GaveUp, "少しのあいだ間に合わないだけでは諦めない");
        time.Advance(ZenzaiConverter.Pause);
        TimeOut("あ");
        Assert.True(zenzai.GaveUp, "間に合わないのが続いたら諦める");
        release.Set();
    }

    [Fact]
    public static void Holder_ZenzaiThatCannotBeCreated_IsRetriedAfterAWhile()
    {
        var time = new FakeTimeProvider();
        var created = 0;
        using var holder = new ZenzaiHolder((s, m, d) => { created++; throw new FileNotFoundException("Could not load file or assembly 'System.Net.Http'"); }, time);
        Assert.Null(holder.Get("server", "model"));
        Assert.True(holder.Get("server", "model") is null && created == 1);
        time.Advance(ZenzaiHolder.RetryAfter);
        Assert.True(holder.Get("server", "model") is null && created == 2);
        time.Advance(TimeSpan.FromMinutes(5));
        Assert.True(holder.Get("server", "model") is null && created == 2);
        time.Advance(TimeSpan.FromMinutes(5));
        Assert.True(holder.Get("server", "model") is null && created == 3);
        time.Advance(TimeSpan.FromMinutes(20));
        Assert.True(holder.Get("server", "model") is null && created == 4);
        time.Advance(TimeSpan.FromMinutes(40));
        Assert.True(holder.Get("server", "model") is null && created == 5);
        time.Advance(TimeSpan.FromMinutes(60) - TimeSpan.FromMilliseconds(1));
        Assert.True(holder.Get("server", "model") is null && created == 5);
        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(holder.Get("server", "model") is null && created == 6);
        Assert.True(holder.Get("server", "other") is null && created == 7);
    }

    [Fact]
    public static void ServerArguments_ServeOnlyCompletionOnAPortTheServerChooses()
    {
        var arguments = ZenzaiConverter.ServerArguments("model.gguf", new ZenzaiDevice.Cpu());
        Assert.Equal("0", arguments[arguments.IndexOf("--port") + 1]);
        Assert.Equal("0", arguments[arguments.IndexOf("--cache-ram") + 1]);
        Assert.True(arguments.Contains("--no-slots") && arguments.Contains("--no-webui"));
        Assert.DoesNotContain("--api-key", arguments);
        Assert.Equal("none", arguments[arguments.IndexOf("--device") + 1], "CPU だけで計算する");
        var named = ZenzaiConverter.ServerArguments("model.gguf", new ZenzaiDevice.Named("Vulkan1"));
        Assert.Equal("Vulkan1", named[named.IndexOf("--device") + 1], "指定した GPU で計算する");
    }

    [Fact]
    public static void ListeningEndpoint_ReadsThePortFromTheServerOutput()
    {
        Assert.Equal<Uri?>(new Uri("http://127.0.0.1:54986/"), ZenzaiConverter.ListeningEndpoint("0.01.079.978 I srv  llama_server: listening on http://127.0.0.1:54986"));
        Assert.Equal<Uri?>(new Uri("http://127.0.0.1:8080/"), ZenzaiConverter.ListeningEndpoint("main: server is listening on http://127.0.0.1:8080 - starting the main loop"));
        foreach (var line in new[] { null, "", "srv  llama_server: model loaded", "listening on http://127.0.0.1:0", "listening on http://0.0.0.0:8080" })
            Assert.Null(ZenzaiConverter.ListeningEndpoint(line));
    }

    [Fact]
    public static void FixedEndpoint_ConvertsWithoutAnApiKey()
    {
        using var server = new FakeServer { Answer = _ => "橋" };
        using var zenzai = Zenzai(server);
        Assert.Equal("橋", Answer(zenzai, "はし"));
        Assert.Single(server.Authorizations);
        Assert.Null(server.Authorizations[0]);
    }

    [Fact]
    public static void StartedServer_GetsTheApiKeyFromTheEnvironment()
    {
        // 起動した llama-server (偽物) が書いたアドレスに、環境変数で渡した API キーを付けて頼む
        if (OperatingSystem.IsWindows()) return;
        using var fake = new FakeServer { Answer = _ => "橋" };
        using var app = new TempDirectory();
        var key = app.File("key");
        var server = app.Write("llama-server", $"#!/bin/sh\nprintf %s \"$LLAMA_API_KEY\" > '{key}'\necho \"$*\" > '{key}.args'\necho 'srv  llama_server: listening on http://127.0.0.1:{fake.Endpoint.Port}'\nexec sleep 120\n");
        File.SetUnixFileMode(server, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var model = app.Write("model.gguf", "");
        string StartAndConvert()
        {
            fake.Authorizations.Clear();
            using var zenzai = new ZenzaiConverter(server, model, new ZenzaiDevice.Cpu(), app.File("zenzai-servers"), time: new FakeTimeProvider());
            zenzai.WarmUp();
            // 偽の llama-server を本当に起動するので、本物の時間で待つ
            Assert.True(SpinWait.SpinUntil(() => zenzai.IsReady, 5000), "出力に書いたアドレスで使えるようになる");
            Answer(zenzai, "はし", null);
            Answer(zenzai, "かわ", null);
            var expected = File.ReadAllText(key);
            Assert.Equal(64, expected.Length);
            Assert.True(!File.ReadAllText(key + ".args").Contains(expected, StringComparison.Ordinal), "API キーは引数に入れない");
            Assert.Equal(["Bearer " + expected, "Bearer " + expected], fake.Authorizations);
            return expected;
        }
        Assert.NotEqual(StartAndConvert(), StartAndConvert());
    }

    [Fact]
    public static void Holder_DoesNotCreateAfterDispose()
    {
        var created = 0;
        var holder = new ZenzaiHolder((s, m, d) => { created++; return new ZenzaiConverter(new Uri("http://127.0.0.1:1/")); });
        holder.Dispose();
        Assert.Null(holder.Get("server", "model"));
        Assert.Equal(0, created);
    }

    [Fact]
    public static void Holder_ZenzaiThatGaveUp_IsRecreatedAfterAWhile()
    {
        using var server = new FakeServer { Status = 500 };
        var time = new FakeTimeProvider();
        var created = new List<ZenzaiConverter>();
        using var holder = new ZenzaiHolder((s, m, d) => { var z = Zenzai(server); created.Add(z); return z; }, time);
        var first = holder.Get("server", "model", "CPU")!;
        for (var i = 0; i < 3; i++) Answer(first, "はし" + new string('の', i));
        Assert.False(first.IsAvailable);
        Assert.Null(holder.Get("server", "model", "CPU"));
        server.Status = 200;
        server.Answer = _ => "橋";
        time.Advance(ZenzaiHolder.RetryAfter);
        var second = holder.Get("server", "model", "CPU");
        Assert.True(second is not null && created.Count == 2);
        Assert.Equal("橋", Answer(second!, "はし"));
        server.Status = 500;
        for (var i = 0; i < 3; i++) Answer(second!, "かわ" + new string('の', i));
        Assert.Null(holder.Get("server", "model", "CPU"));
        time.Advance(ZenzaiHolder.RetryAfter);
        Assert.True(holder.Get("server", "model", "CPU") is not null && created.Count == 3);
        using var missing = new ZenzaiHolder((s, m, d) => new ZenzaiConverter(s, m, d, "/no/such/zenzai-servers"), time);
        var notInstalled = missing.Get("/no/such/llama-server", "/no/such.gguf");
        Assert.True(notInstalled is not null && ReferenceEquals(missing.Get("/no/such/llama-server", "/no/such.gguf"), notInstalled));
    }

    [Fact]
    public static void Holder_SamePlaceReusesZenzai_AndOffStopsIt()
    {
        using var server = new FakeServer { Answer = p => ReadingIn(p) == "はし" ? "橋" : "箸" };
        var created = new List<ZenzaiConverter>();
        using var holder = new ZenzaiHolder((s, m, d) => { var z = Zenzai(server); created.Add(z); return z; });
        var first = holder.Get("server", "model");
        Assert.True(first is not null && ReferenceEquals(holder.Get("server", "model"), first) && created.Count == 1);
        Assert.Equal("橋", Answer(first!, "はし"));
        Assert.True(holder.Get("", "") is null && Answer(first!, "はしを") is null);
    }
}
