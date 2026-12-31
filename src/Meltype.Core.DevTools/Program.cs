// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Globalization;
namespace Meltype.DevTools;

/// <summary>
/// OS に依存しない部分 (Meltype.Core) の調査・計測の CLI。どの OS でも動く。
///   dotnet run --project src/Meltype.Core.DevTools -- --eval       … 品質テストの正解率と外れた例
///   dotnet run --project src/Meltype.Core.DevTools -- --version    … 版 (Meltype.Core)
/// 打って変換するもの (--repro・--henkan・--jht・--perf) は、アプリと同じく同梱の辞書 (Meltype.Engine) で変換する。
/// コマンドの前に --judge-only を付けると、変換エンジンを使わず判定だけで打つ (--judge-only --repro kyouhagoogle)。
/// </summary>
internal static class Program
{
    public static int Main(string[] args)
    {
        // コマンドの前だけで読む (--repro の打ったキーなど、コマンドの引数に --judge-only が来ても読まない)
        var judgeOnly = args.FirstOrDefault() == "--judge-only";
        if (judgeOnly) args = args[1..];
        var henkan = new Henkan(judgeOnly);
        switch (args.FirstOrDefault())
        {
            case "--version":
                Console.WriteLine($"Meltype {Meltype.Config.ProjectInfo.CoreVersion}");
                return 0;
            case "--eval":
                Quality.Print(Quality.Run());
                return 0;
            case "--tune-weights":
                // 日英の区切りの辺をつなぐ重みを 1 つずつ動かして、品質テストの打鍵の例が崩れない範囲と、外れが減る重みの組を出す (WeightTuning)
                WeightTuning.Run();
                return 0;
            case "--repro":
                // 打ったキーをそのまま打ってみて、結果を JSON で返す (GitHub の bot が報告を再現するのに使う)。
                //   --repro nihongowohanasu [enter|space|none] [--learn "打ったキー → 確定した語"]… [--context "前の文"]
                //   --repro だけなら、打ったキーを 1 行ずつ読んで続けて試す
                Repro.Type(henkan, args[1..]);
                return 0;
            case "--segments":
                // 調べる用: 打った文字の単位と、英語 / 日本語の区間分けと、選んだ理由
                {
                    var text = new Conversion.CompositionTextState();
                    var env = TestSupport.Env(Detection.CompositionDetector.CreateDefault());
                    foreach (var c in args.ElementAtOrDefault(1) ?? "") text = Conversion.TextEdits.Append(text, c);
                    Console.OutputEncoding = new System.Text.UTF8Encoding(false);
                    var typed = Conversion.TypedText.Of(text, env);
                    Console.WriteLine("units: " + string.Join(" ", Conversion.TypedMarks.Read(typed).Select(u => $"{u.Raw}={u.Kana}")) + (typed.Pending.Length > 0 ? $" +{typed.Pending}" : ""));
                    env.Settings.LogTypedText = true;
                    Console.WriteLine("segments: " + string.Join(" | ", Conversion.TextSegments.Segments(typed).Select(s => (s.IsEnglish ? "EN:" : "JA:") + s.Raw)));
                    Console.WriteLine(Conversion.TextSegments.ExplainSegments(typed));
                }
                return 0;
            case "--accuracy":
                // --accuracy 出力ファイル [相手の版の結果 …]: 精度の例ごとの結果 (Pull Request のチェック「精度の比較」で main と比べる。Checks.Accuracy)
                Checks.Accuracy(args[1], args.Skip(2));
                return 0;
            case "--perf":
                // --perf 出力ファイル [例文のファイル] [回数]: 遅延・段階ごとの時間・候補の数・控えの使い回し・メモリ (src/Meltype.Core.DevTools/PERFORMANCE.md)
                Performance.Measure(henkan, args[1], args.ElementAtOrDefault(2), args.Length > 3 ? int.Parse(args[3], CultureInfo.InvariantCulture) : Performance.DefaultSamples);
                henkan.Shutdown();
                return 0;
            case "--zenzai-perf":
                // --zenzai-perf [読みのファイル] [回数]: Zenzai が長い読みを 1 回で変換する時間 (ZenzaiPerformance)
                ZenzaiPerformance.Measure(henkan, args.ElementAtOrDefault(1), args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : ZenzaiPerformance.DefaultSamples);
                henkan.Shutdown();
                return 0;
            case "--perf-compare":
                // --perf-compare 前.json 後.json: --perf の結果を 2 つ比べる
                Performance.Compare(args[1], args[2]);
                return 0;
            case "--henkan":
                henkan.Run(string.Join(" ", args.Skip(1)));
                henkan.Shutdown();
                return 0;
            case "--jht":
                // --jht 出てほしい文 [/ 読み] (japanese-henkan-test。精度の調べもの用)
                {
                    var text = string.Join(" ", args.Skip(1));
                    var slash = text.IndexOf(" / ", StringComparison.Ordinal);
                    Jht.Run(henkan, slash >= 0 ? text[..slash] : text, slash >= 0 ? text[(slash + 3)..] : null);
                    henkan.Shutdown();
                }
                return 0;
            case "--jht-batch":
                // 標準入力から 1 行に 1 つ「出てほしい文 [/ 読み]」を受け取り、1 行ずつ結果を返す (多くの文を続けて試すとき。起動の待ちを省く)
                //   --jht-batch [打ち方の数]: 打ち方を最初の数通りだけ試す (多くの文の正解率を測るとき、1 にして時間を省く)
                Jht.Batch(henkan, args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : Jht.MaxPatterns);
                henkan.Shutdown();
                return 0;
            case "--mixed-context":
                // --mixed-context [例のファイル]: 英単語が決め手になる変換の評価セットの、種類ごとの正解率 (MixedContext)
                MixedContext.Measure(henkan, args.ElementAtOrDefault(1));
                henkan.Shutdown();
                return 0;
            case "--build-dictionary":
                // --build-dictionary Mozc のデータのフォルダー 辞書のフォルダー 出力ファイル [Mozc UT のフォルダー] [--exclude-special <ファイル名>]…
                {
                    var positional = new List<string>();
                    var excludeSpecial = new HashSet<string>(StringComparer.Ordinal);
                    for (var i = 1; i < args.Length; i++)
                    {
                        if (args[i] == "--exclude-special" && i + 1 < args.Length)
                            excludeSpecial.Add(args[++i]);
                        else
                            positional.Add(args[i]);
                    }
                    Engine.Lexicon.DictionaryBuilder.BuildStandard(
                        positional[0],
                        positional[1],
                        positional[2],
                        Console.Error.WriteLine,
                        positional.ElementAtOrDefault(3),
                        excludeSpecial.Count > 0 ? excludeSpecial : null);
                }
                return 0;
            case "--check-engine-fixes":
                // --check-engine-fixes [--file <ファイル名>] [--json <出力.json>] [--md <出力.md>]
                EngineFixGraduation.Run(henkan, args[1..]);
                henkan.Shutdown();
                return 0;
            case "--diagnose-dict":
                // --diagnose-dict <入力.json> <出力.json>: 辞書 PR で追加された語・読み・綴りを一括計測する
                DictDiagnose.Run(henkan, args[1], args[2]);
                henkan.Shutdown();
                return 0;
            default:
                // テストはここに無い (dotnet test src/Meltype.Core.Tests)
                Console.Error.WriteLine($"コマンドが分かりません: {string.Join(" ", args)} (使えるコマンドは src/Meltype.Core.DevTools/Program.cs)");
                return 2;
        }
    }
}
