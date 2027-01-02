// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Immutable;
using System.Diagnostics;
using Meltype.Config;
using Meltype.Conversion.Engines;
using Meltype.Detection;

namespace Meltype.DevTools;

/// <summary>V2 単体 / 現行 Zenzai (全文生成) / 3 層ハイブリッド Zenzai の精度・速度を実測比較する。</summary>
internal static class ZenzaiHybridBench
{
    private readonly record struct Case(string Category, string Reading, string Expected, string Before = "");

    private static readonly ImmutableArray<Case> Cases =
    [
        // 実機フィードバック (ユーザー報告)
        new("実機報告", "ごはんてい", "誤判定"),
        new("実機報告", "かいかんおぼえる", "快感覚える"),
        new("実機報告", "がくしゅうがどんだけきいてるかもきになるね", "学習がどんだけ効いてるかも気になるね"),
        new("実機報告", "にちえいこんざいのぶんてきとうにうっても", "日英混在の文適当に打っても"),
        new("実機報告", "はなしごえとね", "話し声とね"),
        new("実機報告", "りすかぴあのきもちよすぎる", "リスカピアノ気持ちよすぎる"),
        new("実機報告", "みちのごだけ", "未知の語だけ"),
        new("実機報告", "さいきだるいから", "再起だるいから"),
        new("実機報告", "いれるばしょだよ", "入れる場所だよ", Before: "これがOpenAI_Key"),
        new("実機報告", "はるをつげるのめろさんこうにしてそうないんしょう", "春を告げるのメロ参考にしてそうな印象"),
        new("実機報告", "あ、どぱがきかんきなかんじだ", "あ、ドパガキ歓喜な感じだ"),
        new("実機報告", "うわきもい", "うわキモい"),
        new("実機報告", "ちょいとじっけんしつれい", "ちょいと実験失礼"),

        // 同音異義語・文脈依存
        new("同音異義語", "きょうはあつい", "今日は暑い"),
        new("同音異義語", "おゆがあつい", "お湯が熱い"),
        new("同音異義語", "ほんがあつい", "本が厚い"),
        new("同音異義語", "らーめんをはしでたべる", "ラーメンを箸で食べる"),
        new("同音異義語", "かわのはしをわたる", "川の橋を渡る"),
        new("同音異義語", "つくえのはしにおく", "机の端に置く"),
        new("同音異義語", "さいふのかわ", "財布の革"),
        new("同音異義語", "りんごのかわをむく", "りんごの皮を剥く"),
        new("同音異義語", "いえにかえる", "家に帰る"),
        new("同音異義語", "せっていをかえる", "設定を変える"),
        new("同音異義語", "てがみをかく", "手紙を書く"),
        new("同音異義語", "いらすとをかく", "イラストを描く"),
        new("同音異義語", "おんがくをきく", "音楽を聴く"),
        new("同音異義語", "くすりがきく", "薬が効く"),
        new("同音異義語", "しゃしんをとる", "写真を撮る"),
        new("同音異義語", "さかなをとる", "魚を捕る"),
        new("同音異義語", "まどをあける", "窓を開ける"),
        new("同音異義語", "よがあける", "夜が明ける"),
        new("同音異義語", "じかんをあける", "時間を空ける"),
        new("同音異義語", "たいおんをはかる", "体温を測る"),
        new("同音異義語", "かいぜんをはかる", "改善を図る"),
        new("同音異義語", "もんだいのかいとう", "問題の解答"),
        new("同音異義語", "しつもんのかいとう", "質問の回答"),
        new("同音異義語", "れいとうしょくひんをかいとうする", "冷凍食品を解凍する"),

        // 未知語・口語・Zenzai 生成が強い文
        new("生成系", "しあいにごせんえんはらう", "試合に5000円払う"),
        new("生成系", "しあいのちけっとはごせんえん", "試合のチケットは5000円"),
        new("生成系", "ぜんしょうしてごせんえんもらった", "全勝して5000円もらった"),
        new("生成系", "きちげかいほう", "キチゲ解放"),
        new("生成系", "おしかつさいこう", "推し活最高"),
        new("生成系", "ばずりちらかした", "バズり散らかした"),
        new("生成系", "えもすぎる", "エモすぎる"),
        new("生成系", "かみかいだった", "神回だった"),

        // 文脈依存の難問 (contexts.txt に無い長距離文脈・複合表現)
        new("文脈難問", "かれのいしをつぐ", "彼の遺志を継ぐ"),
        new("文脈難問", "おおきなきかいをどうにゅうする", "大きな機械を導入する"),
        new("文脈難問", "つぎのきかいをのがす", "次の機会を逃す"),
        new("文脈難問", "せいどをたかめる", "精度を高める"),
        new("文脈難問", "せいどをかえる", "制度を変える"),
        new("文脈難問", "いがいなけっかにおどろく", "意外な結果に驚く"),
        new("文脈難問", "それいがいのほうほうをさがす", "それ以外の方法を探す"),
        new("文脈難問", "こうかがばつぐんだ", "効果が抜群だ"),
        new("文脈難問", "こうかなとけいをかう", "高価な時計を買う"),
        new("文脈難問", "てんきがかいふくする", "天気が回復する"),
        new("文脈難問", "きょうのしあいはきびしい", "今日の試合は厳しい"),
        new("文脈難問", "ふかいきずをおう", "深い傷を負う"),

        // 普段の文・音楽理論との競合
        new("通常文", "てんちょうのすきなきょく", "店長の好きな曲"),
        new("通常文", "きょくのひょうし", "曲の表紙"),
        new("通常文", "ごせんにかつ", "五戦に勝つ"),
        new("通常文", "へいこうちょうさをする", "並行調査をする"),
        new("通常文", "くるまのきーをてんちょうにわたす", "車のキーを店長に渡す"),
        new("通常文", "やっきょくできょくがながれている", "薬局で曲が流れている"),
        new("通常文", "しょるいをそうふしたのでよんでください", "書類を送付したので読んでください"),
        new("通常文", "ぷろぐらみんぐのべんきょうをする", "プログラミングの勉強をする"),
        new("通常文", "きょうはいいてんきですね", "今日はいい天気ですね"),
        new("通常文", "あしたのかいぎのじゅんびをする", "明日の会議の準備をする"),
    ];

    public static void Run(string serverPath, string modelPath)
    {
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        var romaji = LanguageEngine.LoadRomaji(null, RomajiTable.Standard);
        var lexicon = LanguageEngine.LoadLexicon(null, romaji);
        var engine = new LanguageEngine(lexicon, romaji);
        var dir = Path.Combine(Path.GetTempPath(), "meltype-hybrid-bench-" + Environment.ProcessId);
        Directory.CreateDirectory(dir);
        using var zenzai = new ZenzaiConverter(serverPath, modelPath, new ZenzaiDevice.Cpu(), dir);
        zenzai.WarmUp();
        var swWait = Stopwatch.StartNew();
        while (!zenzai.IsReady && swWait.Elapsed < TimeSpan.FromSeconds(30)) Thread.Sleep(50);
        if (!zenzai.IsReady)
        {
            Console.Error.WriteLine("Zenzai server failed to start.");
            return;
        }
        // ウォームアップ推論 1 回
        _ = zenzai.AnswerAsync("きょうは", null, CancellationToken.None, CancellationToken.None).GetAwaiter().GetResult();

        var v2Only = new EngineConverter(engine, null);
        var genConv = new EngineConverter(engine, () => zenzai, budget: TimeSpan.FromSeconds(2)) { HybridScoring = false };
        var hybConv = new EngineConverter(engine, () => zenzai, budget: TimeSpan.FromSeconds(2)) { HybridScoring = true };

        var list = Cases;

        int v2Ok = 0, genOk = 0, hybOk = 0;
        var v2Ms = new List<double>();
        var genMs = new List<double>();
        var hybMs = new List<double>();
        var tiers = new Dictionary<string, int>(StringComparer.Ordinal);
        var catStats = new Dictionary<string, (int Total, int V2, int Gen, int Hyb)>(StringComparer.Ordinal);

        foreach (var c in list)
        {
            var (rV2, tV2) = Measure(v2Only, c.Reading, c.Before);
            zenzai.ClearCache();
            var (rGen, tGen) = Measure(genConv, c.Reading, c.Before);
            zenzai.ClearCache();
            var (rHyb, tHyb) = Measure(hybConv, c.Reading, c.Before);
            var tier = hybConv.LastTier;
            tiers[tier] = tiers.GetValueOrDefault(tier) + 1;
            v2Ms.Add(tV2); genMs.Add(tGen); hybMs.Add(tHyb);

            bool okV2 = rV2 == c.Expected, okGen = rGen == c.Expected, okHyb = rHyb == c.Expected;
            if (okV2) v2Ok++;
            if (okGen) genOk++;
            if (okHyb) hybOk++;

            var st = catStats.GetValueOrDefault(c.Category);
            catStats[c.Category] = (st.Total + 1, st.V2 + (okV2 ? 1 : 0), st.Gen + (okGen ? 1 : 0), st.Hyb + (okHyb ? 1 : 0));

            if (!okV2 || !okGen || !okHyb || c.Category == "実機報告")
            {
                Console.WriteLine($"[{c.Category}] {c.Reading} (期待: {c.Expected})");
                Console.WriteLine($"  V2 : {(okV2 ? "OK" : "NG")} {rV2} ({tV2:F1}ms)");
                Console.WriteLine($"  GEN: {(okGen ? "OK" : "NG")} {rGen} ({tGen:F1}ms)");
                Console.WriteLine($"  HYB: {(okHyb ? "OK" : "NG")} {rHyb} ({tHyb:F1}ms) [{tier}]");
            }
        }

        Console.WriteLine("\n=== サマリー ===");
        Console.WriteLine($"全体 ({list.Length} 件): V2={v2Ok}/{list.Length} ({100.0 * v2Ok / list.Length:F1}%), GEN={genOk}/{list.Length} ({100.0 * genOk / list.Length:F1}%), HYB={hybOk}/{list.Length} ({100.0 * hybOk / list.Length:F1}%)");
        foreach (var (cat, st) in catStats)
            Console.WriteLine($"  {cat,-8}: V2={st.V2}/{st.Total}, GEN={st.Gen}/{st.Total}, HYB={st.Hyb}/{st.Total}");
        Console.WriteLine($"レイテンシ (ms): V2 mean={v2Ms.Average():F1} p50={Pct(v2Ms, 50):F1} p95={Pct(v2Ms, 95):F1}");
        Console.WriteLine($"レイテンシ (ms): GEN mean={genMs.Average():F1} p50={Pct(genMs, 50):F1} p95={Pct(genMs, 95):F1}");
        Console.WriteLine($"レイテンシ (ms): HYB mean={hybMs.Average():F1} p50={Pct(hybMs, 50):F1} p95={Pct(hybMs, 95):F1}");
        Console.WriteLine("HYB Tier 分布: " + string.Join(", ", tiers.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value}")));

        RunLiveTypingBench(engine, zenzai);
    }

    private static void RunLiveTypingBench(LanguageEngine engine, ZenzaiConverter zenzai)
    {
        string[] sentences =
        [
            "かれのいしをつぐためにまいにちべんきょうしている",
            "おおきなきかいをどうにゅうしてこうりつをあげる",
            "きょうはあついのでれいぼうをつけてからさぎょうする",
            "はるをつげるのめろさんこうにしてそうないんしょう",
            "にちえいこんざいのぶんてきとうにうってもちゃんとへんかんしたい",
        ];

        // 1) 現行 Zenzai (GEN, キャッシュあり/なし) vs Hybrid (キャッシュあり) で 1 文字ずつ打鍵 + 変換 (同文再変換) を模擬
        zenzai.ClearCache();
        var genLive = new EngineConverter(engine, () => zenzai, budget: TimeSpan.FromSeconds(2)) { HybridScoring = false };
        var (genSteps, genHttp, genTotalMs) = SimulateTyping(genLive, zenzai, sentences);

        zenzai.ClearCache();
        var hybLive = new EngineConverter(engine, () => zenzai, budget: TimeSpan.FromSeconds(2)) { HybridScoring = true };
        var (hybSteps, hybHttp, hybTotalMs) = SimulateTyping(hybLive, zenzai, sentences);

        Console.WriteLine("\n=== インタラクティブ打鍵シミュレーション (5 文を 1 文字ずつ入力 + Space 確定) ===");
        Console.WriteLine($"打鍵ステップ数: {hybSteps}");
        Console.WriteLine($"GEN: HTTP={genHttp} 回, 合計={genTotalMs:F0}ms (平均 {genTotalMs / genSteps:F1}ms/step)");
        Console.WriteLine($"HYB (キャッシュ込み): HTTP={hybHttp} 回 ({100.0 * hybHttp / Math.Max(1, genHttp):F1}%), 合計={hybTotalMs:F0}ms (平均 {hybTotalMs / hybSteps:F1}ms/step)");
    }

    private static (int Steps, int HttpRequests, double TotalMs) SimulateTyping(EngineConverter conv, ZenzaiConverter zenzai, string[] sentences)
    {
        int steps = 0;
        double totalMs = 0;
        foreach (var s in sentences)
        {
            // 2 文字目から 1 文字ずつ増やしてライブ変換 + 最後に確定前 Space 再変換 + Backspace 1 文字戻しを模擬
            for (int len = 2; len <= s.Length; len++)
            {
                var (_, ms) = Measure(conv, s[..len], "");
                totalMs += ms;
                steps++;
            }
            // Space 押下 (同じ読み)
            totalMs += Measure(conv, s, "").Ms;
            steps++;
            // Backspace で 1 文字戻して打ち直し
            totalMs += Measure(conv, s[..^1], "").Ms;
            steps++;
            totalMs += Measure(conv, s, "").Ms;
            steps++;
        }
        return (steps, zenzai.HttpRequests, totalMs);
    }

    private static (string Text, double Ms) Measure(EngineConverter conv, string reading, string before)
    {
        var sw = Stopwatch.StartNew();
        var clauses = conv.ConvertAsync(reading, before, CancellationToken.None).GetAwaiter().GetResult();
        sw.Stop();
        var text = clauses is null ? reading : string.Concat(clauses.Select(c => c.Text));
        return (text, sw.Elapsed.TotalMilliseconds);
    }

    private static double Pct(List<double> values, int p)
    {
        var sorted = values.OrderBy(v => v).ToList();
        int idx = Math.Clamp((int)Math.Ceiling(sorted.Count * p / 100.0) - 1, 0, sorted.Count - 1);
        return sorted[idx];
    }
}
