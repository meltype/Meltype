// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;
using Meltype.Conversion.Utility;
using Meltype.Config;
using Meltype.Detection;
using Meltype.Diagnostics;
using Meltype.Dictionary;
using Meltype.Conversion;
using Meltype.Engines;
using Meltype.Conversion.Engines;
using Meltype.Ime;
using Meltype.Input;
using Meltype.Learning;
using Meltype.Libraries.Chars;
using Meltype.Libraries.Lexicon;
using Meltype.Notation;
using static Meltype.DevTools.TypingHarness;

namespace Meltype.Tests;

/// <summary>変換 (文脈・文節・学習・ユーザー辞書)。</summary>
public static class ConversionTests
{
    private sealed class ContextConverter : TestConverter
    {
        /// <summary>直近の、文脈付きの依頼の文脈。</summary>
        public string? Before { get; private set; }

        public override IReadOnlyList<ConversionClause>? ConvertClauses(string hiragana, string? before)
        {
            if (before is not null) Before = before;
            return null;
        }
    }
    [Fact]
    public static void Context_IsTheTextBeforeTheCaretAsIs()
    {
        // 変換エンジンには、キャレットの前の文字をそのまま渡す。どこまで使うかは変換エンジンが決める
        var converter = new ContextConverter();
        var k = new Keyboard(converter: converter);
        k.Host.PrecedingText = "昨日は雨でしたが、\n今日は";
        k.Type("kyou ");
        Assert.Equal("昨日は雨でしたが、\n今日は", converter.Before ?? "(なし)");
    }
    [Fact]
    public static void PrecedingText_PassageCrossesSentences()
    {
        // Zenzai の文脈は、改行を除いて文をまたぐ文章 (最大 100 文字)
        Assert.Equal("昨日は雨でしたが、今日は", EngineContext.Passage("昨日は雨でしたが、\n今日は") ?? "(なし)", "改行を除いて文をまたいで渡す");
        var passage = EngineContext.Passage(string.Concat(Enumerable.Repeat("あ", 150)) + "終");
        Assert.Equal(100, passage?.Length ?? 0, "最大 100 文字");
        Assert.True(passage!.EndsWith('終'), "キャレットに近い方を残す");
        Assert.Equal("Hello, this is a pen.", EngineContext.Passage("Hello, this is a pen. ") ?? "(なし)", "英文もそのまま渡す");
    }
    [Fact]
    public static void ParticleAfterACommittedPath()
    {
        const string path = "/usr/bin/php";
        foreach (var forceAlphanumeric in new[] { false, true })
        {
            var keyboard = new Keyboard();
            keyboard.Type(path);
            if (forceAlphanumeric) keyboard.Press(VirtualKeys.F10);
            keyboard.Type("\nwo");
            Assert.Equal("を", keyboard.Showing, path);
            keyboard.Type("\n");
            Assert.Equal((forceAlphanumeric ? path.ToUpperInvariant() : path) + "を", keyboard.Host.Document, path);
        }
    }
    // 実機で報告: 「やあやあ、私だよ」→「やあやあ、だよ私」、「ところでgoogleって」→「ところでってgoogle」
    [Fact]
    public static void ReportedOrderSwaps()
    {
        foreach (var live in new[] { false, true })
        {
            var k = new Keyboard(live);
            k.Type("tokorodegooglette\n");
            Assert.Equal("ところでGoogleって", string.Concat(k.Host.Output), $"live={live}");

            k = new Keyboard(live);
            k.Type("yaayaa,watashidayo\n");
            Assert.Equal("やあやあ、わたしだよ", string.Concat(k.Host.Output), $"live={live}");
        }
    }
    [Fact]
    public static void Clauses_SokuonAfterKatakanaIsKatakana()
    {
        // 報告: すぱいだーまっ → スパイダーマっ。カタカナの語の後ろの「っ」の文節はカタカナの「ッ」にする。
        var k = new Keyboard();
        k.Type("supaida-maxtu ");
        Assert.Equal("スパイダーマ|ッ", string.Join("|", k.Host.View!.Clauses!));
    }
    [Fact]
    public static void Clauses_InterjectionE_AndGachi()
    {
        // summary.json: 文頭の「え、」が 得、、がちで が 勝ちで になっていた (勝ち の読みは かち)
        // 英日の区切りの別案 (え、し|ran) があると文全体の 1 文節になるので、文節の区切りでなく変換した文で比べる
        foreach (var (typed, expected) in new[] { ("e,shiran ", "え、知らん"), ("ewokaku ", "絵を描く"), ("gachidesugoi ", "ガチですごい"),
            // 英単語 + 付属語・する: python|奈良、push|下、commit|死体 になっていた。英単語の無いところ (奈良に、靴下) は、付属語にしない
            ("pythonnara ", "pythonなら"), ("narani ", "奈良に"), ("pushshita ", "pushした"), ("commitshitai ", "commitしたい"), ("kutsushita ", "靴下") })
        {
            var k = new Keyboard(converter: ConverterCalls.Engine());
            k.Type(typed);
            Assert.Equal(expected, string.Concat(k.Host.View!.Clauses!), typed);
        }
    }
    // 同梱の手がかり (アプリでは辞書の重みになる) を、ユーザーが contexts.txt に書いたものとして読む
    private static ContextRules BundledCues()
    {
        var rules = new ContextRules();
        rules.AddText(DictionarySource.ReadEmbedded("contexts.txt"));
        return rules;
    }

    [Fact]
    public static void CorpusContextRules_PreferChatFormsWhenCued()
    {
        var rules = BundledCues();
        Assert.Equal("ガチで", ChooseKana(rules, "がちで", "終わってる")!);
        Assert.Equal("垢", ChooseKana(rules, "あか", "Twitterのアカウント")!);
        Assert.Equal("鯖", ChooseKana(rules, "さば", "Discordコミュ")!);
        Assert.Equal("めるちゃん", ChooseKana(rules, "めるちゃん", "先輩")!);
        Assert.Equal("ガチで", ChooseKana(rules, "がちで", "オンゲーしかしてないから知らん")!);
        Assert.Equal("音ゲーしか", ChooseKana(rules, "おとげーしか", "ACの曲を漁ろう")!);
        Assert.Equal("淫夢", ChooseKana(rules, "いんむ", "R18画像")!);
        Assert.Equal("すこん部", ChooseKana(rules, "すこんぶ", "鯖のオーナー")!);
        Assert.Equal("音ゲーしか", ChooseKana(rules, "おとげーしか", "してないから")!);
        Assert.Equal("淫", ChooseKana(rules, "いん", "夢のr－18画像")!);
        Assert.Equal("鯖", ChooseKana(rules, "さば", "すこん部のオーナ人")!);
        Assert.Equal("え", ChooseKana(rules, "え", "ほんと")!);
        Assert.Equal("うちの", ChooseKana(rules, "うちの", "家族は")!);
        Assert.Equal("ねむ", ChooseKana(rules, "ねむ", "先輩に聞いて")!);
        Assert.Equal("いま", ChooseKana(rules, "いま", "やるなら")!);
        Assert.Equal("垢", ChooseKana(rules, "あか", "ログインできなくなって")!);
        Assert.Equal("なに", ChooseKana(rules, "なに", "って")!);
        Assert.Equal("めるちゃん", ChooseKana(rules, "めるちゃん", "後輩")!);
    }
    [Fact]
    public static void QuestionParticle_KaStaysKana()
    {
        // 名詞の後ろの疑問の か を 化 にしない
        foreach (var (typed, expected) in new[] { ("hiruka ", "昼か"), ("umika ", "海か") })
        {
            var k = new Keyboard(converter: ConverterCalls.Engine());
            k.Type(typed);
            Assert.Equal(expected, string.Concat(k.Host.View!.Clauses!), typed);
        }
    }
    [Fact]
    public static void Context_FromTextBeforeCaret()
    {
        // 直前に確定済みの文字 (入力欄から読む) が英語なら英語、日本語なら日本語。
        var k = new Keyboard();
        k.Host.PrecedingText = "I love ";
        k.Type("sushi");
        Assert.Equal("sushi", k.Showing);

        k = new Keyboard();
        k.Host.PrecedingText = "今日は";
        k.Type("sushi");
        Assert.Equal("すし", k.Showing);

        k = new Keyboard();
        k.Host.PrecedingText = "hello ";
        k.Type(",");
        Assert.Equal(",", k.Showing, "英文の続き (空白で終わる英語の後ろ) のカンマは半角");

        k = new Keyboard();
        k.Host.PrecedingText = "今日は";
        k.Type(",");
        Assert.Equal("、", k.Showing, "日本語の続きなら読点");
    }
    [Fact]
    public static void UserDictionary_EnglishReadingConvertsToTheRegisteredWord()
    {
        // #764: 英字の読み (atm) に英単語 (Atmosphere) を登録したら、その読みだけを打って変換したときに出す
        var dictionary = new UserDictionary(null);
        dictionary.Add("atm", "Atmosphere");
        var k = new Keyboard(userDictionary: dictionary);
        k.Type("atm \n");
        Assert.Equal("Atmosphere", k.Host.Document);
        var sentence = new Keyboard(userDictionary: dictionary);
        sentence.Type("atmdeharau\n");
        Assert.True(!sentence.Host.Document.Contains("Atmosphere"), "文の中の atm は登録語にしない: " + sentence.Host.Document);
    }
    [Fact]
    public static void UserDictionary_SymbolReadingComesBeforeBracketCandidates()
    {
        // #3221: 括弧 1 つの読みに登録した語は、括弧の候補より前に出す
        var dictionary = new UserDictionary(null);
        dictionary.Add("(", "《");
        dictionary.Add("((", "〈");
        var k = new Keyboard(userDictionary: dictionary);
        k.Type("( ");
        Assert.Equal("《|(|（", string.Join("|", k.Host.View!.Candidates.Take(3)), "登録した語の後ろに括弧の候補");
        k = new Keyboard(userDictionary: dictionary);
        k.Type("(( ");
        Assert.Equal("〈", k.Host.View!.Clauses![0], "2 文字の読みも登録した語");
    }
    [Fact]
    public static void Conversion_UsesTextBeforeCaretAsContext()
    {
        var k = new Keyboard();
        k.Host.PrecedingText = "この本は";
        k.Type("atsui ");
        Assert.Equal("この本は", k.Converter.LastContext, "キャレットの前の日本語を変換エンジンに文脈として渡す");
    }
    [Fact]
    public static void Conversion_ContextRulesIke()
    {
        var rules = BundledCues();
        Assert.Equal("行け", ChooseKana(rules, "いけ", "ねむ学校"), "学校いけ → 行け (池にしない)");
        Assert.Equal("行けよ", ChooseKana(rules, "いけよ", "早く"), "助詞付きでも 行け");
        Assert.Equal("池", ChooseKana(rules, "いけ", "公園の"), "公園なら 池");
        Assert.Equal(null, ChooseKana(rules, "いけん", "学校の"), "意見 を 行けん にしない");
        Assert.Equal(null, ChooseKana(rules, "いけない", "学校で"), "いけない を 行けない にしない");
    }
    [Fact]
    public static void Conversion_ContextRulesDoNotReplacePartOfAnotherWord()
    {
        var rules = BundledCues();
        foreach (var surrounding in new[] { "メール", "コード", "メール。" })
        {
            foreach (var (reading, engine) in new[]
            {
                ("かくにん", "確認"), ("かくてい", "確定"), ("かくにんを", "確認を"), ("かくにんしたら", "確認したら"),
                ("かくていして", "確定して"), ("かくとう", "格闘"), ("かくりつ", "確率"),
            })
                Assert.Equal(null, rules.Choose(reading, surrounding, engine), $"{surrounding}: {reading} ({engine}) の途中を 書く にしない");
        }
        foreach (var (reading, surrounding, engine) in new[] { ("はしる", "ご飯", "走る"), ("かわいい", "財布", "可愛い"), ("かみなり", "神社", "雷"), ("いしき", "病院", "意識") })
            Assert.Equal(null, rules.Choose(reading, surrounding, engine), $"{surrounding}: {reading} も語の途中で補正しない");
    }
    [Fact]
    public static void Conversion_ContextRulesDoNotReplaceAmounts()
    {
        // 試合のチケットは5000円 が 五戦円、楽譜に5000円払う が 五線円、委員に5000円渡す が 互選円 になっていた (#3603)
        var rules = ContextRules.Load(null);
        foreach (var before in new[] { "試合のチケットは", "全勝して", "楽譜に", "委員に" })
        {
            Assert.Null(rules.Choose("ごせん", before, "5000"));
            Assert.Null(rules.Choose("ごせん", before, "御千"));
        }
    }
    [Fact]
    public static void Conversion_ContextRulesDoNotReplaceVerbStems()
    {
        // 送り仮名が助詞の頭の文字 (し・さ・っ・す・せ) で始まる動詞も、語の途中で置き換えない (#1352 のレビュー)。
        // 変換エンジンの 隠 / 変わ / 交わ は、規則の候補 (かく → 書く、かわ → 川) に無い。
        var rules = BundledCues();
        foreach (var (reading, surrounding, engine) in new[]
        {
            ("かくして", "メール", "隠して"), ("かくした", "メール", "隠した"), ("かくさない", "メール", "隠さない"),
            ("かわった", "泳ぐ", "変わった"), ("かわす", "泳ぐ", "交わす"), ("かわせる", "泳ぐ", "交わせる"),
        })
            Assert.Equal(null, rules.Choose(reading, surrounding, engine), $"{surrounding}: {reading} ({engine}) の途中を置き換えない");
    }
    [Fact]
    public static void Conversion_ContextRulesKeepOpenEndedParticles()
    {
        // 語尾は列挙しない。変換エンジンが 先頭部分の語 + 残りのかな と区切っていれば補正する (#1352 のレビュー)。
        var rules = BundledCues();
        foreach (var (reading, surrounding, engine, expected) in new[]
        {
            ("はしには", "ご飯", "橋には", "箸には"), ("かわでは", "泳ぐ", "皮では", "川では"),
            ("あついので", "気温", "厚いので", "暑いので"), ("あついけど", "気温", "厚いけど", "暑いけど"), ("あついよね", "気温", "厚いよね", "暑いよね"),
            ("かくけど", "メール", "描くけど", "書くけど"), ("しようでした", "API", "使用でした", "仕様でした"),
            ("せんたくしてる", "服", "選択してる", "洗濯してる"), ("しょうめいされる", "部屋", "証明される", "照明される"),
        })
            Assert.Equal(expected, rules.Choose(reading, surrounding, engine), $"{surrounding}: {reading} ({engine}) を補正する");
    }
    [Fact]
    public static void Conversion_ContextRulesKeepParticlesAndInflections()
    {
        var rules = BundledCues();
        foreach (var (reading, surrounding, engine, expected) in new[]
        {
            ("かく", "メール", "核", "書く"), ("かく", "イラスト", "書く", "描く"), ("かくよ", "メール", "描くよ", "書くよ"),
            ("はしを", "ご飯", "橋を", "箸を"), ("かわから", "泳ぐ", "皮から", "川から"), ("おとげーしか", "ACの曲", "おとげーしか", "音ゲーしか"),
            ("かいとうして", "質問", "解答して", "回答して"), ("しようです", "API", "使用です", "仕様です"),
        })
            Assert.Equal(expected, rules.Choose(reading, surrounding, engine), $"{surrounding}: {reading} ({engine}) の補正は残す");
        Assert.Equal(null, ChooseKana(rules, "いけないよ", "学校で"), "長い規則に手がかりがなくても、短い いけ に戻らない");
        rules.AddText("かくにん 確認 : メール");
        Assert.Equal("確認を", rules.Choose("かくにんを", "メール", "確認を"), "ユーザーの長い規則を優先する");
        Assert.Equal(null, rules.Choose("かくにんを", "コード", "確認を"), "長い規則に手がかりがなければ変換エンジンに任せる");
    }
    [Fact]
    public static void Conversion_ContextRulesPreserveKakuninAndKakutei()
    {
        // #348 のコメント: メール・コードの文脈でも「確認」「確定」を変換エンジンの結果から壊さない。
        foreach (var live in new[] { false, true })
        {
            foreach (var context in new[] { "メールを", "コードで" })
            {
                foreach (var (typed, expected) in new[]
                {
                    ("kakuninn", "確認"), ("kakutei", "確定"),
                    ("kakuninshitara", "確認したら"), ("kakuteishite", "確定して"),
                })
                {
                    var k = new Keyboard(live: live);
                    k.Host.PrecedingText = context;
                    k.Type(typed + " \n");
                    Assert.Equal(expected, k.Host.Document, $"live={live}, {context}: {typed}");
                }
            }
        }
    }
    [Fact]
    public static void Conversion_ContextRulesPickTheRightWord()
    {
        var k = new Keyboard(converter: ConverterCalls.Engine());
        k.Host.PrecedingText = "今日の気温は";
        k.Type("atsui ");
        Assert.Equal("暑い", k.Host.View!.Clauses![0], "気温 が前にあれば あつい → 暑い");

        k = new Keyboard(converter: ConverterCalls.Engine());
        k.Host.PrecedingText = "財布の";
        k.Type("kawa ");
        Assert.Equal("革", k.Host.View!.Clauses![0], "財布 が前にあれば かわ → 革");

        k = new Keyboard(converter: ConverterCalls.Engine());
        k.Type("kawa ");
        Assert.Equal("川", k.Host.View!.Clauses![0], "手がかりが無ければ変換エンジンの結果");
    }
    [Fact]
    public static void Conversion_LearnsUserChoice()
    {
        var history = new ConversionHistory(null);
        var k = new Keyboard(history: history);
        k.Type("toutenn ");
        var candidates = k.Host.View!.Candidates;
        var index = candidates.ToList().IndexOf("、");
        Assert.True(index > 0, string.Join(",", candidates));
        for (var i = 0; i < index; i++) k.Type(" ");
        k.Type("\n");
        Assert.Equal("、", k.Host.Output.Single());

        k = new Keyboard(history: history);
        k.Type("toutenn ");
        Assert.Equal("、", k.Host.View!.Clauses![0], "前に選び直した変換が最初の候補になる");
    }
    [Fact]
    public static void LearningOff_RemembersNothing()
    {
        // #277: 設定 Settings.LearningEnabled が OFF なら、選び直した変換も、F10 で英字に直した語も覚えない
        var history = new ConversionHistory(null);
        var languages = new LanguageMemory(null);
        var k = new Keyboard(history: history, languages: languages) { Learning = false };
        k.Type("toutenn ");
        var index = k.Host.View!.Candidates.ToList().IndexOf("、");
        for (var i = 0; i < index; i++) k.Type(" ");
        k.Type("\n");
        Assert.Equal("、", k.Host.Output.Single());
        k.Type("api");
        k.Press(VirtualKeys.F10);
        k.Type("\n");
        Assert.Equal(0, history.Count, "変換を覚えない");
        Assert.Equal(0, languages.Entries().Count, "英字に直した語を覚えない");
    }
    [Fact]
    public static void LearningOff_DoesNotUseLearnedData()
    {
        // 設定 Settings.LearningEnabled が OFF なら、今まで覚えた分も使わない。消しはしないので、ON に戻すとまた使う
        var history = new ConversionHistory(null);
        history.Remember("はしを", "箸を");
        var languages = new LanguageMemory(null);
        languages.Remember("tao", english: true, explicitChoice: true);
        languages.Remember("google", english: false, explicitChoice: true);
        var phrases = new PhraseHistory(null);
        phrases.Remember("にほんごでにゅうりょく", "日本語で入力");
        var dictionary = TranslationDictionary.Parse("川\tn\triver,stream");
        var translations = new ChoiceCounts(null, "英訳の学習データ");
        translations.Remember("かわ", "stream");
        var predictor = new Predictor(phrases, () => [("にほんごかいわ", "日本語会話")], history);
        Keyboard Create(bool learning) => new(history: history, languages: languages, predictor: predictor, translations: dictionary, translationHistory: translations) { Learning = learning };
        string Typed(bool learning, string keys)
        {
            var k = Create(learning);
            k.Type(keys);
            return k.Showing ?? "";
        }
        List<string> Candidates(bool learning, string keys)
        {
            var k = Create(learning);
            k.Type(keys);
            return k.Host.View!.Candidates.ToList();
        }
        List<string> Predictions(bool learning, string keys)
        {
            var k = Create(learning);
            k.Type(keys);
            return k.Host.View!.Predictions?.ToList() ?? [];
        }
        Assert.Equal("箸を", Candidates(true, "hashiwo ")[0], "ON: 選び直した変換");
        Assert.True(Candidates(false, "hashiwo ")[0] != "箸を", "OFF: 選び直した変換");
        Assert.Equal("tao", Typed(true, "tao"), "ON: 英字に直した語");
        Assert.Equal("たお", Typed(false, "tao"), "OFF: 英字に直した語");
        Assert.True(Typed(true, "google") != "Google", "ON: かなに直した語");
        Assert.Equal("Google", Typed(false, "google"), "OFF: かなに直した語");
        Assert.True(Predictions(true, "nihongo").Contains("日本語で入力"), "ON: 予測変換の語句");
        Assert.True(!Predictions(false, "nihongo").Contains("日本語で入力"), "OFF: 予測変換の語句");
        Assert.True(Predictions(false, "nihongo").Contains("日本語会話"), "OFF でもユーザー辞書の語は予測する");
        int Place(bool learning) => Candidates(learning, "kawa ").IndexOf("stream");
        Assert.True(Place(true) < Place(false), $"選んだ英訳: ON {Place(true)} / OFF {Place(false)}");
        Assert.Equal("箸を", history.Get("はしを"), "OFF で打っても消えない");
        Assert.Equal(true, languages.Get("tao"), "OFF で打っても消えない");

        // 同じ入力欄で ON に戻したら、次の入力から使う
        var toggled = Create(learning: false);
        toggled.Type("tao\n");
        toggled.Learning = true;
        toggled.Type("tao");
        Assert.Equal("tao", toggled.Showing, "ON に戻すと使う");
    }
    [Fact]
    public static void UserDictionary_ReadingThatStaysAscii_IsUsed()
    {
        // zh → ← のように、ローマ字として読めずに英字のまま残る読みを登録しても、変換で使われていなかった
        var dictionary = new UserDictionary(null, builtIn: false);
        dictionary.Add("zh", "←");
        var k = new Keyboard(userDictionary: dictionary);
        k.Type("zh ");
        Assert.Equal("←", k.Host.View!.Clauses![0]);

        k = new Keyboard(live: true, userDictionary: dictionary);
        k.Type("zh ");
        Assert.Equal("←", k.Host.View!.Clauses![0], "ライブ変換でも使う");
    }
    [Fact]
    public static void TypedQuestionMark_ChangesEngineClauses()
    {
        // かなのすぐ後ろの ? は ？ を付けて変換エンジンに頼む (ちがくない だけでは 土地学内)。Mozc は付けた ？ を ? でも ？ でも返す
        foreach (var answer in new[] { "?", "？" })
        {
            var converter = new SplitConverter(new()
            {
                ["ちがくない？"] = [new("ちがくない", "違くない"), new("？", answer)],
                ["ちがくない"] = [new("ちがくない", "土地学内")],
            });
            var k = new Keyboard(converter: converter);
            k.Type("tigakunai? ");
            k.Press(VirtualKeys.Return);
            Assert.Equal("違くない？", k.Host.Document, "Mozc の答えの記号: " + answer);
        }
    }
    [Fact]
    public static void TypedEquals_KeepsWordForm()
    {
        // 語の表記の ＝ (ミ＝ゴ) は、= を打っても、記号の形の設定で = を半角にしても、表記のまま (#3450)。語でない = は記号の形の設定の形 (既定は全角)
        foreach (var half in new[] { false, true })
        {
            foreach (var (typed, expected) in new[] { ("mi=go", "ミ＝ゴ"), ("kotae=3", half ? "答え=3" : "答え＝3") })
            {
                var converter = new SplitConverter(new()
                {
                    ["み=ご"] = [new("み=ご", "ミ＝ゴ")],
                    ["こたえ"] = [new("こたえ", "答え")],
                });
                var k = half ? new Keyboard(converter: converter) { Symbols = { ["="] = "=" } } : new Keyboard(converter: converter);
                k.Type(typed + " ");
                k.Press(VirtualKeys.Return);
                Assert.Equal(expected, k.Host.Document, $"{typed} (= は半角: {half})");
            }
        }
    }
    [Fact]
    public static void AsciiKanaReading_ReachesEngineAsTyped()
    {
        // 語の辞書の英数字とかなが混ざる読み (みとうjr → 未踏ジュニア・IgGそがいやく → IgG阻害薬) は、英数字を打ったまま読みに入れて変換エンジンに頼む
        // (Mozc のデータに読みがある。この FakeMozc は読みを 1 つの文節で返す)。英字は読みのとおりか、すべて小文字で打ったときだけ
        foreach (var (typed, reading) in new[]
        {
            ("mitoujr", "みとうjr"), ("kyouhamitoujr", "きょうはみとうjr"),
            ("iggsogaiyaku", "iggそがいやく"), ("IgGsogaiyaku", "IgGそがいやく"),
            ("ginrou999", "ぎんろう999"), ("9rou", "9ろう"), ("ginroureberu999", "ぎんろうれべる999"),
            // ＝ で区切る名前 (ミ＝ゴ) の、＝ を = で打つ読み (表示では、打った = の幅を表示の規則で決める)
            ("mi=go", "み＝ご"), ("mi=gogakita", "み＝ごがきた"),
        })
        {
            var k = new Keyboard();
            k.Type(typed + " ");
            Assert.Equal(reading, string.Join("|", k.Host.View!.Clauses!), typed);
        }

        // ライブ変換の確定 (Enter) も、Space と同じ読み (入力途中の子音 r を含む みとうjr) で変換する
        var converter = new SplitConverter(new() { ["みとうjr"] = [new("みとうjr", "未踏ジュニア")] });
        var live = new Keyboard(live: true, converter: converter);
        live.Type("mitoujr");
        live.Press(VirtualKeys.Return);
        Assert.Equal("未踏ジュニア", live.Host.Document);

        // 読みと大文字・小文字が違う英字 (IGG) と、1 音の途中 (jr|o の ro) では語にしない
        foreach (var (typed, shown) in new[] { ("IGGsogaiyaku", "IGGそがいやく"), ("mitoujro", "みとうjro") })
        {
            var k = new Keyboard();
            k.Type(typed);
            Assert.Equal(shown, k.Showing, typed);
        }
    }
    [Fact]
    public static void UserDictionary_WholeAsciiReading_IsOneClause()
    {
        // 打った英字全体を読みに登録した語は、英字が区間 (hello|world) に分かれても候補に出す
        foreach (var reading in new[] { "helloworld", "githubpython" })
        {
            var dictionary = new UserDictionary(null, builtIn: false);
            dictionary.Add(reading, "登録候補");
            var k = new Keyboard(userDictionary: dictionary);
            k.Type(reading + " ");
            Assert.Equal("登録候補", string.Join("|", k.Host.View!.Clauses!), reading);
        }

        // ローマ字として読める読み (go) は、登録した語の後ろに、その読みの漢字も出す (#1141)
        var go = new UserDictionary(null, builtIn: false);
        go.Add("go", "登録候補");
        foreach (var key in new[] { VirtualKeys.Space, VirtualKeys.Convert })
        {
            var k = new Keyboard(userDictionary: go, moreCandidates: reading => reading == "ご" ? ["後", "語", "碁"] : []);
            k.Type("go");
            k.Press(key);
            var candidates = k.Host.View!.Candidates;
            Assert.Equal("登録候補", candidates[0], $"{key}");
            Assert.True(candidates.Contains("go") && candidates.Contains("碁"), $"{key}: " + string.Join(",", candidates));
        }
    }
    [Fact]
    public static void UserDictionary_ReadingWithSymbols_IsOneClause()
    {
        // 記号の入った半角の読み (;ty・pr-template) を登録したら、その読みだけを打って Space で変換したときに出す。Esc で打ったものに戻る
        var dictionary = new UserDictionary(null, builtIn: false);
        dictionary.Add(";ty", "ありがとうございます。");
        dictionary.Add("pr-template", "レビューお願いします");
        foreach (var (typed, expected) in new[] { (";ty", "ありがとうございます。"), ("pr-template", "レビューお願いします") })
        {
            var k = new Keyboard(userDictionary: dictionary);
            k.Type(typed + " ");
            Assert.Equal(expected, string.Join("|", k.Host.View!.Clauses!), typed);
            k.Type("\n");
            Assert.Equal(expected, k.Host.Document, typed);
            var esc = new Keyboard(userDictionary: dictionary);
            esc.Type(typed + " ");
            esc.Press(VirtualKeys.Escape);
            Assert.Equal(typed, esc.Showing, "Esc で変換をやめる: " + typed);
            // 予測変換は登録した語も出す
            var predicted = new Keyboard(userDictionary: dictionary, predictor: new Predictor(null, () => dictionary.Words.Select(w => (w.Reading, w.Word)), null));
            predicted.Type(typed + " \n");
            Assert.Equal(expected, predicted.Host.Document, "予測変換を出していても Space で変換する: " + typed);
        }

        // 登録していない記号入りの打鍵は、登録が無いときと同じ
        foreach (var typed in new[] { "a;b", "for(;i<n;i++)", ";", ";t", "ty", "x;ty" })
        {
            var plain = new Keyboard(userDictionary: new UserDictionary(null, builtIn: false));
            plain.Type(typed + " \n");
            var registered = new Keyboard(userDictionary: dictionary);
            registered.Type(typed + " \n");
            Assert.Equal(plain.Host.Document, registered.Host.Document, typed);
        }
    }
    [Fact]
    public static void UserDictionary_AsciiReading_TabConverts()
    {
        // 英語と判定する読み (hello) を登録したら、Tab でも Space と同じく変換する
        var dictionary = new UserDictionary(null, builtIn: false);
        dictionary.Add("hello", "登録候補");
        var k = new Keyboard(userDictionary: dictionary, tabConversion: true);
        k.Type("hello");
        k.Press(VirtualKeys.Tab);
        Assert.Equal("登録候補", k.Host.View!.Clauses![0]);
    }
    [Fact]
    public static void UserDictionary_SavesAndLoads()
    {
        using var directory = new TempDirectory();
        var path = directory.File("userdict.txt");
        var dictionary = new UserDictionary(path);
        dictionary.Add("きごうとう", "記号等");
        dictionary.Add("おーとあいえむいー", "Meltype");
        var loaded = new UserDictionary(path);
        Assert.Equal("記号等", loaded.Lookup("きごうとう").Single());
        Assert.Equal("Meltype", loaded.Lookup("おーとあいえむいー").Single());
    }
    [Fact]
    public static void Learning_SingleCharacterTypedAlone()
    {
        // #3566
        var history = new ConversionHistory(null);
        var k = new Keyboard(history: history, converter: new KiConverter());
        k.Type("ki ");
        Assert.Equal("気", k.Showing);
        k.SelectCandidate(k.Host.View!.Candidates.ToList().IndexOf("器"));
        k.Press(VirtualKeys.Return);
        k.Type("ki ");
        Assert.Equal("器", k.Showing);
    }

    [Fact]
    public static void LearnedSymbolIsUsedWhenTypedAlone()
    {
        var history = new ConversionHistory(null);
        foreach (var (reading, typed, learned) in new[] { ("?", "?", "⁉"), ("、", ",", "・") })
        {
            history.Remember(reading, learned);
            var k = new Keyboard(history: history);
            k.Type(typed + " ");
            Assert.Equal(learned, k.Showing, typed);
        }
    }

    /// <summary>き・もく を、単独と文の中で別の漢字にする変換エンジン。き の候補に 器 もある。</summary>
    private sealed class KiConverter : TestConverter
    {
        public override string? Convert(string hiragana, string? before) => hiragana == "き" ? "気" : hiragana;

        public override IReadOnlyList<ConversionClause>? ConvertClauses(string hiragana, string? before) => hiragana switch
        {
            "き" => [Ki("気")],
            "3き" => [new("3", "3"), Ki("期")],
            "きをみる" => [Ki("木"), new("をみる", "を見る")],
            "もく" => [new("もく", "黙")],
            "さんもく" => [new("さん", "三"), new("もく", "目")],
            _ => [new(hiragana, hiragana)],
        };

        private static ConversionClause Ki(string text) => new("き", text) { Candidates = [text, "器", "気"] };
    }

    [Fact]
    public static void WordChosenAlone_IsNotUsedInASentence()
    {
        var history = new ConversionHistory(null);
        history.Remember("き", "器", ConversionPlace.Alone);
        history.Remember("もく", "杢", ConversionPlace.Alone);
        foreach (var (typed, expected) in new[] { ("ki", "器"), ("3ki", "3期"), ("kiwomiru", "木を見る"), ("moku", "杢"), ("sanmoku", "三目") })
        {
            var space = new Keyboard(history: history, converter: new KiConverter());
            space.Type(typed + " ");
            Assert.Equal(expected, space.Showing, typed + ": Space で変換");
            var live = new Keyboard(live: true, history: history, converter: new KiConverter());
            live.Type(typed);
            // 1 拍の読み (ki・3ki) はライブ変換しない
            Assert.Equal(typed switch { "ki" => "き", "3ki" => "3き", _ => expected }, live.Showing, typed + ": ライブ変換");
        }
    }

    [Fact]
    public static void WordChosenInASentence_IsUsedOnlyInASentence()
    {
        // Shift+Enter で選んだ文節まで確定したときも、文の中で選んだ語として覚える
        foreach (var partial in new[] { false, true })
        {
            var history = new ConversionHistory(null);
            history.Remember("き", "器", ConversionPlace.Alone);
            var k = new Keyboard(history: history, converter: new KiConverter()) { PartialCommit = partial };
            k.Type("kiwomiru ");
            Assert.Equal("木|を見る", string.Join("|", k.Host.View!.Clauses!));
            k.SelectCandidate(k.Host.View!.Candidates.ToList().IndexOf("気"));
            k.TypeKeys((VirtualKeys.Return, true));
            Assert.Equal(partial ? "気" : "気を見る", k.Host.Document);
            foreach (var (typed, expected) in new[] { ("ki", "器"), ("kiwomiru", "気を見る"), ("3ki", "3気") })
            {
                var again = new Keyboard(history: history, converter: new KiConverter());
                again.Type(typed + " ");
                Assert.Equal(expected, again.Showing, typed + (partial ? ": 途中まで確定" : ": すべて確定"));
            }
        }
    }

    [Fact]
    public static void ContextualLearning_ComesBeforeWordChosenInTheSamePlace()
    {
        // 文脈の手がかり (昼食に) のある所で選んだ語は、文節だけを打っても文の中で打っても、選んだ所ごとの学習より優先する
        var history = new ConversionHistory(null);
        history.Remember("はしを", "箸を", ConversionPlace.Alone, preceding: "昼食に", changed: true, following: "");
        history.Remember("はしを", "端を", ConversionPlace.Alone);
        history.Remember("はしを", "橋を", ConversionPlace.InSentence);
        var converter = new SplitConverter(new()
        {
            ["はしを"] = [new("はしを", "ハシを")],
            ["はしをみる"] = [new("はしを", "ハシを"), new("みる", "見る")],
        });
        foreach (var (before, typed, expected) in new[]
        {
            ("昼食に", "hasiwo", "箸を"), ("昼食に", "hasiwomiru", "箸を見る"),
            ("", "hasiwo", "端を"), ("", "hasiwomiru", "橋を見る"),
        })
        {
            var k = new Keyboard(history: history, converter: converter);
            k.Host.PrecedingText = before;
            k.Type(typed + " ");
            Assert.Equal(expected, k.Showing, $"「{before}」の後の {typed}");
        }
    }

    [Fact]
    public static void DigitChosenAlone_IsNotUsedInsideAWordAfterTheSameContext()
    {
        var history = new ConversionHistory(null);
        var converter = new SplitConverter(new() { ["だい1い"] = [new("だい", "第"), new("1", "1"), new("い", "位")] });
        history.Remember("1", "①", ConversionPlace.Alone, preceding: "VRCに", changed: true, following: "");
        foreach (var (typed, expected) in new[] { ("1", "①"), ("dai1i", "第1位") })
        {
            var k = new Keyboard(history: history, converter: converter);
            k.Host.PrecedingText = "VRCに";
            k.Type(typed + " ");
            Assert.Equal(expected, k.Showing, typed);
        }
    }

    // #2111
    [Fact]
    public static void KanaChoiceReplacesLearnedWord()
    {
        // では → 出端 を覚えたあと、かなの では を選んで確定したら、次の では は かなを最初の候補にする
        var history = new ConversionHistory(null);
        history.Remember("では", "出端");
        var k = new Keyboard(history: history);
        k.Type("deha ");
        Assert.Equal("出端", k.Showing, "覚えた語が最初の候補");
        for (var i = 0; i < 30 && k.Showing != "では"; i++) k.Press(VirtualKeys.Space);
        Assert.Equal("では", k.Showing, "かなの候補まで進める");
        k.Type("\n");
        var next = new Keyboard(history: history);
        next.Type("deha ");
        Assert.Equal("では", next.Showing, "選んだかなを覚える");
    }

    // #672
    [Fact]
    public static void DigitChoiceIsLearned()
    {
        var k = new Keyboard(history: new ConversionHistory(null));
        k.Type("1 ");
        var candidates = k.Host.View!.Candidates.ToList();
        Assert.True(candidates.Count >= 2, "候補が 2 つ以上: " + string.Join(",", candidates));
        k.Press(VirtualKeys.Space);
        var chosen = k.Host.View!.Candidates[k.Host.View.SelectedIndex];
        k.Press(VirtualKeys.Return);
        k.Type("1 ");
        Assert.Equal(chosen, k.Host.View!.Candidates[k.Host.View.SelectedIndex], "次に同じ数字を変換したら、選んだ候補が先に出る");
    }

    /// <summary>しけんし を 試験し、しけんしたい を 試験したい にする変換エンジン (issue #1276)。</summary>
    [Fact]
    public static void EnglishInTheSameCompositionIsAContextCue()
    {
        // #1276: ph|しけんし の しけんし は、同じ変換ボックスの英字 (ph) を手がかりに 試験紙 にする
        foreach (var live in new[] { false, true })
        {
            var k = new Keyboard(live: live, converter: ConverterCalls.Engine());
            k.Type("phsikennsi ");
            Assert.Equal("pH試験紙", k.Host.View?.Text, $"Space (ライブ変換 {live})");
        }
        // 手がかりが無ければ、変換エンジンのまま
        var plain = new Keyboard(converter: ConverterCalls.Engine());
        plain.Type("sikennsi ");
        Assert.Equal("試験し", plain.Host.View?.Text);
        // ph を含む英単語は手がかりにしない (php・iphone・phone・graph・alpha の ph)
        foreach (var live in new[] { false, true })
        {
            foreach (var (typed, expected) in new[] { ("phpsikennsitai ", "PHP試験したい"), ("iphonesikennsitai ", "iPhone試験したい"), ("phonesikennsi ", "phone試験し") })
            {
                var k = new Keyboard(live: live, converter: ConverterCalls.Engine());
                k.Type(typed);
                Assert.Equal(expected, k.Host.View?.Text, $"{typed}(ライブ変換 {live})");
            }
        }
        var rules = BundledCues();
        Assert.Equal(null, ChooseKana(rules, "しけんし", "graphと alphaの"), "確定済みの英単語の中の ph も手がかりにしない");
        Assert.Equal("試験紙", ChooseKana(rules, "しけんし", "pHの"), "英単語の境界にある pH は手がかり");
    }

    [Fact]
    public static void UserDictionary_AllArrowReadingsRoundTrip()
    {
        // Issue #54: zh・zj・zk・zl に矢印を登録する。ユーザー辞書を保存して読み直しても候補に出る。
        using var directory = new TempDirectory();
        var path = directory.File("userdict.txt");
        var pairs = new[] { ("zh", "←"), ("zj", "↓"), ("zk", "↑"), ("zl", "→") };
        // 利用者の辞書と組込辞書から隔離し、保存・再読込みした4件だけで候補を検査する。
        var dictionary = new UserDictionary(path, builtIn: false);
        foreach (var (reading, word) in pairs)
            Assert.True(dictionary.Add(reading, word) is null, "登録: " + reading);
        var restored = new UserDictionary(path, builtIn: false);
        Assert.Equal(4, restored.Count, "組込辞書を含めず4件を再読込する");
        foreach (var (reading, word) in pairs)
            Assert.Equal(word, restored.Lookup(reading).Single(), reading + "の保存内容を読み直す");

        // z系は組込ショートカットでも同じ矢印になる。独自のASCII読みを追加し、
        // 読込みだけでなく辞書候補の利用が壊れた場合も検出する。
        const string controlReading = "qx";
        const string controlWord = "辞書だけの矢印←";
        Assert.True(restored.Add(controlReading, controlWord) is null, "対照用の読みを登録する");
        restored = new UserDictionary(path, builtIn: false);
        Assert.Equal(controlWord, restored.Lookup(controlReading).Single());
        foreach (var live in new[] { false, true })
            foreach (var (reading, word) in pairs.Append((controlReading, controlWord)))
            {
                var k = new TypingHarness.Keyboard(live: live, userDictionary: restored);
                k.Type(reading + " ");
                Assert.Equal(word, k.Host.View!.Clauses![0], reading + "の候補");
                k.Press(VirtualKeys.Return);
                Assert.Equal(word, k.Host.Document, reading + "の確定");
            }
    }
    [Fact]
    public static void LearnedDigitIsOnlyForDigitsTypedAlone()
    {
        // 数字だけを変換して選んだ候補 (1 → ①) は、数字だけを打ったときだけ使う。かなと一緒に打った数字 (第1位・中1) は語の一部
        var history = new ConversionHistory(null);
        history.Remember("1", "①", ConversionPlace.Alone);
        history.Remember("12", "十二", ConversionPlace.Alone);
        var converter = new SplitConverter(new()
        {
            ["だい1い"] = [new("だい", "第"), new("1", "1"), new("い", "位")],
            ["ちゅう1"] = [new("ちゅう", "中"), new("1", "1")],
            ["だい12い"] = [new("だい", "第"), new("12", "12"), new("い", "位")],
        });
        foreach (var (typed, expected) in new[] { ("dai1i", "第1位"), ("tyuu1", "中1"), ("dai12i", "第12位") })
        {
            var space = new Keyboard(history: history, converter: converter);
            space.Type(typed + " ");
            Assert.Equal(expected, space.Showing, typed + ": Space で変換");
            var live = new Keyboard(live: true, history: history, converter: converter);
            live.Type(typed);
            Assert.Equal(expected, live.Showing, typed + ": ライブ変換");
        }
        foreach (var (typed, expected) in new[] { ("1", "①"), ("12", "十二") })
        {
            var alone = new Keyboard(history: history);
            alone.Type(typed + " ");
            Assert.Equal(expected, alone.Showing, typed + ": 数字だけを変換すると覚えた候補");
        }
    }

    [Fact]
    public static void DigitChosenInsideAWord_DoesNotReplaceDigitChosenAlone()
    {
        // かなと一緒に打った数字 (第|1|位 の 1) で選んだ候補は、数字だけを打って覚えた 1 → ① を上書きしない
        var history = new ConversionHistory(null);
        history.Remember("1", "①", ConversionPlace.Alone);
        var converter = new SplitConverter(new() { ["だい1い"] = [new("だい", "第"), new("1", "1"), new("い", "位")] });
        var k = new Keyboard(history: history, converter: converter);
        k.Type("dai1i ");
        Assert.Equal("第|1|位", string.Join("|", k.Host.View!.Clauses!));
        k.Press(VirtualKeys.Right); // 1
        var candidates = k.Host.View!.Candidates.ToList();
        var index = candidates.FindIndex(c => c != "1");
        Assert.True(index >= 0, "1 の文節にほかの候補: " + string.Join(",", candidates));
        k.SelectCandidate(index);
        k.Press(VirtualKeys.Return);
        var alone = new Keyboard(history: history);
        alone.Type("1 ");
        Assert.Equal("①", alone.Showing, "数字だけを変換すると、前に覚えた候補のまま");
    }

    [Fact]
    public static void ChoosingTypedDigitIsLearned()
    {
        // 覚えた 1 → ① から、打ったままの 1 に選び直したら、次から 1 にする
        var history = new ConversionHistory(null);
        history.Remember("1", "①", ConversionPlace.Alone);
        var k = new Keyboard(history: history);
        k.Type("1 ");
        Assert.Equal("①", k.Showing);
        k.Press(VirtualKeys.Space);
        var index = k.Host.View!.Candidates.ToList().IndexOf("1");
        Assert.True(index >= 0, "候補に 1: " + string.Join(",", k.Host.View.Candidates));
        k.SelectCandidate(index);
        k.Press(VirtualKeys.Return);
        Assert.Equal("1", k.Host.Document);
        Assert.Equal("1", history.Get("1"), "打ったままの数字を選んだら覚える");
        var again = new Keyboard(history: history);
        again.Type("1 ");
        Assert.Equal("1", again.Showing, "次に 1 を変換すると 1");
    }
}
