// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Config;
using Meltype.Detection;

namespace Meltype.Tests;

public static class RomajiDetectorTests
{
    [Fact]
    public static void ProperNouns_KeepRareSpellingsOutOfWordsButCanonical()
    {
        // 綴りが RARE の固有名詞 (web-services.txt の DeNA) は、語として判定せず、正しい形だけを返す
        var builtIn = ProperNouns.Load(null);
        Assert.False(builtIn.Contains("dena"));
        Assert.True(builtIn.IsRare("dena"));
        Assert.Equal("DeNA", builtIn.Canonical("dena"));
        Assert.True(builtIn.Contains("mercari"));
        Assert.False(builtIn.IsRare("mercari"));
        // ユーザーの propernouns.txt に書いた語は、組み込みで RARE でも普通の固有名詞にする
        using var userDir = new DevTools.TempDirectory();
        userDir.Write("propernouns.txt", "DeNA");
        var user = ProperNouns.Load(userDir.Path);
        Assert.True(user.Contains("dena"));
        Assert.False(user.IsRare("dena"));
    }

    [Fact]
    public static void Romaji_Analyze()
    {
        var romaji = new RomajiDetector();
        Assert.Equal("こんにちわ", romaji.Analyze("konnichiwa").Kana);
        Assert.Equal("こんにちは", romaji.Analyze("konnnichiha").Kana);
        Assert.Equal("しんぶん", romaji.Analyze("shinbun", final: true).Kana);
        Assert.Equal("きって", romaji.Analyze("kitte").Kana);
        Assert.Equal("まっちゃ", romaji.Analyze("matcha").Kana);
        Assert.Equal("しゅ", romaji.Analyze("syu").Kana);
        Assert.Equal("し", romaji.AnalyzeFragment("ci").Kana);
        Assert.True(!romaji.Analyze("ci").IsValid, "ci は変換ボックス専用");
        Assert.True(romaji.Analyze("ky").IsValid, "入力途中の子音は有効");
        Assert.True(romaji.Analyze("th").IsValid, "th は有効な部分ローマ字 (tha/thu/tho の前置詞)");
        Assert.True(!romaji.Analyze("np").IsValid, "語頭の ん は不正");
        Assert.True(!romaji.Analyze("kkk").IsValid, "語頭の っ は不正");
    }

    [Fact]
    public static void Romaji_NewConversions()
    {
        var romaji = new RomajiDetector();
        // Issue #92: 判定用 Table のペア
        Assert.Equal("てゃ", romaji.Analyze("tha").Kana);
        Assert.Equal("てゅ", romaji.Analyze("thu").Kana);
        Assert.Equal("てょ", romaji.Analyze("tho").Kana);
        Assert.Equal("でゃ", romaji.Analyze("dha").Kana);
        Assert.Equal("でゅ", romaji.Analyze("dhu").Kana);
        Assert.Equal("でょ", romaji.Analyze("dho").Kana);
        Assert.Equal("にぃ", romaji.Analyze("nyi").Kana);
        Assert.Equal("にぇ", romaji.Analyze("nye").Kana);
        Assert.Equal("とぁ", romaji.Analyze("twa").Kana);
        Assert.Equal("とぃ", romaji.Analyze("twi").Kana);
        Assert.Equal("とぇ", romaji.Analyze("twe").Kana);
        Assert.Equal("とぅ", romaji.Analyze("twu").Kana);
        Assert.Equal("どぁ", romaji.Analyze("dwa").Kana);
        Assert.Equal("どぃ", romaji.Analyze("dwi").Kana);
        Assert.Equal("どぇ", romaji.Analyze("dwe").Kana);
        Assert.Equal("どぅ", romaji.Analyze("dwu").Kana);
        // CompositionTable のみ (判定用 Table に入れると、英語で最も多い the と q で始まる語がローマ字として読める)
        Assert.Equal("てぇ", romaji.AnalyzeFragment("the").Kana);
        Assert.Equal("でぇ", romaji.AnalyzeFragment("dhe").Kana);
        Assert.Equal("くぃ", romaji.AnalyzeFragment("qi").Kana);
        Assert.Equal("くぇ", romaji.AnalyzeFragment("qe").Kana);
        Assert.Equal("くぉ", romaji.AnalyzeFragment("qo").Kana);
    }

    [Fact]
    public static void CustomRomajiTable_ExtendsSpellings()
    {
        // 拡張ローマ字 (AZIK) をユーザーのローマ字の表 (romaji.txt) で足せる (issue #125)
        var table = RomajiDetector.ParseCustomTable("# AZIK の一部\nkz\tかん\nkk\tきん\nkq\tかい\nsh すう\nbad;\tだめ\n");
        Assert.True(!table.ContainsKey("bad;"), "英字以外を含む綴りは読まない");
        var romaji = new RomajiDetector(table);
        Assert.Equal("かんじ", romaji.AnalyzeFragment("kzji").Kana);
        Assert.Equal("きんし", romaji.AnalyzeFragment("kksi").Kana + romaji.AnalyzeFragment("kksi").Partial, "kk は っ ではなく表の きん");
        Assert.Equal("かいしゃ", romaji.AnalyzeFragment("kqsya").Kana);
        var partial = romaji.AnalyzeFragment("k");
        Assert.True(partial.IsValid && partial.Partial == "k", "表の綴りの打ちかけは続きを待つ");
        // 表に無い綴りは今までどおり
        Assert.Equal("かった", romaji.AnalyzeFragment("katta").Kana);
        Assert.Equal("きっく", new RomajiDetector().AnalyzeFragment("kikku").Kana, "表が無ければ kk は っ");
        var plain = new RomajiDetector();
        Assert.Equal("しんぶん", plain.AnalyzeFragment("shinnbunn").Kana, "表が無ければ sh・nn も今までどおり");
        Assert.Equal("ん", plain.AnalyzeFragment("nn").Kana);
    }

    [Fact]
    public static void CustomRomajiTable_PrefixWaitsForLongerSpelling()
    {
        // issue #979: 短い定義とそれを先頭に含む長い定義があるとき、打ちかけは ん・っ・組み込みの綴りで読まずに続きを待つ
        var table = RomajiDetector.ParseCustomTable("ry\tらい\nryp\tりょう\nngh\tにゅう\n");
        var romaji = new RomajiDetector(table);
        // 完成した入力はファイルの行順ではなく最長一致
        Assert.Equal("らい", romaji.ConvertLenient("ry", final: true));
        Assert.Equal("りょう", romaji.ConvertLenient("ryp", final: true));
        Assert.Equal("らいt", romaji.ConvertLenient("ryt", final: true));
        Assert.Equal("にゅう", romaji.ConvertLenient("ngh", final: true));
        // 打ちかけは続きを待つ (以前は ng → んg、kk → っk と読んでいた)
        var mid = romaji.AnalyzeFragment("ng");
        Assert.True(mid.IsValid && mid.Tokens.Count == 0 && mid.Partial == "ng", "ng は にゅう の打ちかけとして続きを待つ");
        Assert.Equal("ng", romaji.ConvertLenient("ng", final: false));
        var kkq = new RomajiDetector(RomajiDetector.ParseCustomTable("kkq\tきゅん\n"));
        Assert.Equal("kk", kkq.ConvertLenient("kk", final: false));
        Assert.Equal("きゅん", kkq.ConvertLenient("kkq", final: true));
        // 前置詞から外れたら今までどおり組み込みの読みに戻る
        Assert.Equal("んが", romaji.AnalyzeFragment("nga").Kana);
        // 確定のときは打ちかけを待たずに組み込みの読みに戻す (ng → んg、kk → っk)
        Assert.Equal("んg", romaji.ConvertLenient("ng", final: true));
        Assert.Equal("っk", kkq.ConvertLenient("kk", final: true));
    }

    [Fact]
    public static void CustomRomajiTable_StrictStartDoesNotWait()
    {
        // issue #979 レビュー: 語頭の ん・っ をはじく確認 (strictStart) は、表の打ちかけを待つ処理より先。
        // 表に ngh・kkq を登録していても、語頭の ng・kk はローマ字として正しいと判定されない
        // (英字かローマ字かの判定に使うので、nginx のような英語の語頭で今までと結果が変わらない)。
        var romaji = new RomajiDetector(RomajiDetector.ParseCustomTable("ngh\tにゅう\nkkq\tきゅん\n"));
        Assert.True(!romaji.Analyze("ng").IsValid, "語頭の ng は待たずに語頭の「ん」としてはじく");
        Assert.True(!romaji.Analyze("kk").IsValid, "語頭の kk は待たずに語頭の「っ」としてはじく");
        // 語中や打ちかけの表示 (strictStart ではない判定) では、これまでどおり続きを待つ
        Assert.True(romaji.AnalyzeFragment("ng").IsValid, "打ちかけの ng は にゅう の打ちかけとして待つ");
        var mid = romaji.AnalyzeFragment("ang");
        Assert.True(mid.IsValid && mid.Partial == "ng", "語中の ng も続きを待つ");
    }

    [Fact]
    public static void CustomRomajiTable_CommitKeepsUnreadLetters()
    {
        // issue #979 レビュー: 確定の再解析で読めなかった文字を捨てない。
        // 表の打ちかけのまま確定すると、組み込みの読み (ん・っ) の後ろに未処理の文字が残る
        var romaji = new RomajiDetector(RomajiDetector.ParseCustomTable("ngha\tにゅう\nkkqa\tきゅん\n"));
        Assert.Equal("んgh", romaji.ConvertLenient("ngh", final: true));
        Assert.Equal("っkq", romaji.ConvertLenient("kkq", final: true));
        // 打ちかけの表示では、これまでどおり表の続きを待つ
        Assert.Equal("ngh", romaji.ConvertLenient("ngh", final: false));
        Assert.Equal("kkq", romaji.ConvertLenient("kkq", final: false));
    }

    [Fact]
    public static void CustomRomajiTable_CompleteBuiltinSpellingDoesNotWait()
    {
        // issue #979 レビュー: 組み込みの綴りとして完成している語 (ka など) は、それを先頭に含む
        // ユーザーの綴り (kaa) があっても待たない。待つのは組み込みの読みが ん・っ になる場合だけ。
        var romaji = new RomajiDetector(RomajiDetector.ParseCustomTable("kaa\tかあ\n"));
        Assert.Equal("か", romaji.ConvertLenient("ka", final: false));
        Assert.Equal("か", romaji.ConvertLenient("ka", final: true));
        // 完成したユーザーの綴りはこれまでどおり読める
        Assert.Equal("かあ", romaji.ConvertLenient("kaa", final: true));
        var mid = romaji.AnalyzeFragment("ka");
        Assert.True(mid.IsValid && mid.Kana == "か" && mid.Partial.Length == 0, "ka は か と読む (かあ の打ちかけとして待たない)");
    }

    [Fact]
    public static void CustomRomajiTable_AzikSampleKeepsCommonSpellings()
    {
        // 同梱の AZIK の例 (docs/romaji-azik-sample.txt) を読んでも、ふつうのローマ字の語は今までどおり読める (AZIK では sh は すう なので し は si)
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "docs", "romaji-azik-sample.txt"))) dir = Path.GetDirectoryName(dir);
        Assert.True(dir is not null, "docs/romaji-azik-sample.txt が見つからない");
        var table = RomajiDetector.ParseCustomTable(File.ReadAllText(Path.Combine(dir!, "docs", "romaji-azik-sample.txt")));
        Assert.True(table.Count >= 50, "例の綴りを読む: " + table.Count);
        var romaji = new RomajiDetector(table);
        foreach (var (typed, kana) in new[] { ("arigatou", "ありがとう"), ("nihongo", "にほんご"), ("watasi", "わたし"), ("katta", "かった"), ("kz", "かん") })
            Assert.Equal(kana, romaji.AnalyzeFragment(typed).Kana, typed);
    }

    [Fact]
    public static void CustomRomajiTable_LoadsFromUserDirectory()
    {
        using var dir = new TempDirectory();
        dir.Write("romaji.txt", "kz\tかん\n");
        var detector = Detection.CompositionDetector.CreateDefault(dir.Path);
        var text = new Conversion.CompositionTextState();
        var env = TestSupport.Env(detector);
        foreach (var c in "kzji") text = Conversion.TextEdits.Append(text, c);
        Assert.Equal("かんじ", Conversion.TextComposer.Display(Conversion.TypedText.Of(text, env), final: true));
    }

    [Fact]
    public static void PresetRomajiTable_Azik()
    {
        // 設定「ローマ字の表」が AZIK: kz = かん、q = ん、kt = こと。っ は今までどおり子音を 2 回打つ (katta)
        var azik = RomajiDetector.CreateDefault(null, Config.RomajiTable.Azik);
        Assert.Equal("かんじ", azik.AnalyzeFragment("kzji").Kana);
        Assert.Equal("ことば", azik.AnalyzeFragment("ktba").Kana);
        Assert.Equal("かった", azik.AnalyzeFragment("katta").Kana);
        // 標準では kz は読めない
        Assert.True(!RomajiDetector.CreateDefault(null).AnalyzeFragment("kzji").IsValid, "標準では kz を読まない");
    }

    [Fact]
    public static void PresetRomajiTable_EveryValueHasTable()
    {
        // RomajiTable に値を足したら、PresetTable に組み込みの表を足す
        foreach (var table in Enum.GetValues<RomajiTable>()) _ = RomajiDetector.PresetTable(table);
    }

    [Fact]
    public static void PresetRomajiTable_UserTableWins()
    {
        // romaji.txt の綴りは組み込みの表より優先する (AZIK の kz = かん を くず にする)
        using var dir = new TempDirectory();
        dir.Write("romaji.txt", "kz\tくず\n");
        var romaji = RomajiDetector.CreateDefault(dir.Path, Config.RomajiTable.Azik);
        Assert.Equal("くず", romaji.AnalyzeFragment("kz").Kana);
        Assert.Equal("こと", romaji.AnalyzeFragment("kt").Kana);
    }

    [Fact]
    public static void FastFragmentPredicates_MatchAnalyzeFragmentAcrossStandardAndCustomTables()
    {
        var detectors = new[]
        {
            new RomajiDetector(),
            new RomajiDetector(RomajiDetector.ParseCustomTable("kz\tかん\nkk\tきん\nngh\tにゅう\nkkq\tきゅん\n")),
            RomajiDetector.CreateDefault(null, RomajiTable.Azik),
        };
        string[] inputs =
        [
            "", "a", "A", "ka", "KA", "k", "K", "n", "N", "nn", "nna", "tanni", "konnnichiha",
            "katta", "matcha", "tc", "tch", "ng", "nga", "ngh", "kk", "kkq", "kzji", "kqsya",
            "TEN", "Ten", "google", "a1", "あ", new string('k', 150) + new string('a', 1) + string.Concat(Enumerable.Repeat("ka", 70)),
        ];
        foreach (var detector in detectors)
        {
            foreach (var input in inputs)
            {
                var lower = input.ToLowerInvariant();
                var expectedDefault = detector.AnalyzeFragment(lower, final: false);
                Assert.Equal(expectedDefault.IsValid, detector.IsValidFragment(input));

                foreach (var final in new[] { false, true })
                {
                    var expected = detector.AnalyzeFragment(lower, final);
                    var expectedComplete = expected.IsValid && expected.Partial.Length == 0;
                    Assert.Equal(expectedComplete, detector.IsCompleteFragment(input, final));
                    var ok = detector.TryConvertFragment(input, final, out var kana);
                    Assert.Equal(expectedComplete, ok);
                    Assert.Equal(expectedComplete ? expected.Kana : "", kana);
                }
            }
        }
    }
}
