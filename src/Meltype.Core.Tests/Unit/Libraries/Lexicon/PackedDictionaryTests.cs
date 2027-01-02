// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Globalization;
using Meltype.Detection;
using Meltype.Dictionary;
using Meltype.Libraries.Lexicon;

namespace Meltype.Tests;

public static class PackedDictionaryTests
{
    [Fact]
    public static void PackedWordSet_ContainsExactlyTheListedWords()
    {
        // 並んでいない行・同じ語・前後の空白・空行・# の行があっても、書いた語だけを引ける
        var set = PackedWordSet.FromLines("# 見出し\nたなか\n  あおき \n\nたなか\nあい\n#すずき\nあおきの\n");
        Assert.Equal(4, set.Count);
        Assert.Equal(4, set.MaxLength);
        foreach (var word in (string[])["たなか", "あおき", "あい", "あおきの"]) Assert.True(set.Contains(word), word);
        foreach (var word in (string[])["すずき", "あお", "たな", "たなかさん", "", "# 見出し"]) Assert.True(!set.Contains(word), word);
    }

    [Fact]
    public static void PackedWordSet_EmptyTextHasNoWords()
    {
        var set = PackedWordSet.FromLines("");
        Assert.Equal(0, set.Count);
        Assert.True(!set.Contains("あ"), "あ");
    }

    [Fact]
    public static void PackedWordSet_FirstFieldTakesTheTextBeforeTheTab()
    {
        // readings.generated.txt の形 (読み [TAB] 活用の種類、行末の \r)
        var set = PackedWordSet.FromLines("# 読み\r\nかく\tv5k\r\nたべる\tv1\r\nきょう\r\n", firstField: true);
        Assert.Equal(3, set.Count);
        foreach (var word in (string[])["かく", "たべる", "きょう"]) Assert.True(set.Contains(word), word);
        foreach (var word in (string[])["v5k", "かく\tv5k", "きょう\r"]) Assert.True(!set.Contains(word), word);
    }

    [Fact]
    public static void PackedWordSet_HasPrefixOfListedWords()
    {
        var set = PackedWordSet.FromLines("たなか\nあおき\nあい\nあおきの\n");
        foreach (var prefix in (string[])["", "あ", "あお", "あおき", "あおきの", "たな", "たなか"]) Assert.True(set.HasPrefix(prefix), prefix);
        foreach (var prefix in (string[])["あう", "あおきのこ", "た な", "ん"]) Assert.True(!set.HasPrefix(prefix), prefix);
        Assert.True(!PackedWordSet.FromLines("").HasPrefix(""), "空の集合");
    }

    [Fact]
    public static void PackedWordSet_FromWordsDropsRepeatedWords()
    {
        var words = Enumerable.Range(0, 5000).Select(i => $"w{i % 3000}").ToList();
        var set = PackedWordSet.FromWords(words);
        Assert.Equal(3000, set.Count);
        Assert.True(words.All(w => set.Contains(w)), "どの語も引ける");
        Assert.True(!set.Contains("") && !set.Contains("w3000") && !set.Contains("w"), "無い語は引けない");
    }

    [Fact]
    public static void PackedLines_FindsLinesByKeyInTextOrder()
    {
        // 同じ見出しの行は本文の順。欄が足りない行・# の行・空行は飛ばす
        var lines = PackedLines.FromText("# 見出し\r\nはし\tn\tbridge\r\nあめ\tn\train\r\nはし\tn\tchopsticks\r\nはし\tn\r\n\r\nあ\tn\tah\r\n");
        Assert.Equal(3, lines.Count);
        Assert.Equal(4, lines.LineCount);
        Assert.Equal(2, lines.MaxKeyLength);
        var (first, count) = lines.Find("はし");
        Assert.Equal(2, count);
        Assert.Equal("bridge", lines.Field(first, 2).ToString());
        Assert.Equal("chopsticks", lines.Field(first + 1, 2).ToString());
        Assert.Equal("はし", lines.Key(first).ToString());
        Assert.Equal(0, lines.Find("は").Count);
        Assert.Equal(0, lines.Find("はしご").Count);
        Assert.Equal(1, lines.Find("あ").Count);
    }

    [Fact]
    public static void WordList_KeepsEveryPrefix()
    {
        var words = Enumerable.Range(0, 2000).Select(i => "w" + i.ToString("x", CultureInfo.InvariantCulture)).ToList();
        // 同じ語が 2 度あっても、頭の数から作った表で、どの語のどの先頭も引ける
        foreach (var (name, list) in new[] { ("まとめて", new WordList(words.Concat(words))) })
        {
            Assert.Equal(words.Count, list.Count);
            Assert.True(words.All(w => Enumerable.Range(1, w.Length).All(n => list.HasPrefix(w[..n]))), $"{name}: 語の先頭");
            Assert.True(words.All(list.ContainsWord), $"{name}: 語");
            Assert.True(!list.HasPrefix("") && !list.HasPrefix("x") && !list.HasPrefix("w7d0q"), $"{name}: 無い先頭");
            Assert.True(!list.ContainsWord("w"), $"{name}: 先頭だけの語");
        }
    }

    [Fact]
    public static void Meanings_StemPicksTheWordWrittenFirst()
    {
        // 同じ語幹 (持) の語がいくつかあれば、本文で先に書いてある語の意味を出す
        Assert.Equal("A", MeaningDictionary.Parse("持つ\t\tA\n持る\t\tB\n").Lookup("持って", null));
        Assert.Equal("B", MeaningDictionary.Parse("持る\t\tB\n持つ\t\tA\n").Lookup("持って", null));
        Assert.Equal("① A\n② B", MeaningDictionary.Parse("持る\t\tA\n持つ\t\tC\n持る\t\tB\n").Lookup("持って", null));
        // 語幹と同じ書き方の名詞があれば、続きが活用か助詞かで分ける
        var noun = MeaningDictionary.Parse("会う\t\tA\n会\t\tC\n");
        Assert.Equal("A", noun.Lookup("会った", null));
        Assert.Equal("C", noun.Lookup("会を", null));
        Assert.Equal("C", noun.Lookup("会", null));
        Assert.Equal("A", MeaningDictionary.Parse("強い\t\tA\n強か\t\tC\n").Lookup("強かった", null), "語幹の後ろまで入った別の語より、活用");
        Assert.Equal("C", MeaningDictionary.Parse("会\t\tC\n").Lookup("会った", null), "語幹が無ければ名詞");
    }

    [Fact]
    public static void Meanings_SelectReadingsBeforeLimitingSenses()
    {
        var meanings = MeaningDictionary.Parse("橋\t\t共通\n橋\tはし\t渡る\n橋\tはし\t架かる\n橋\tきょう\t脳\n");
        Assert.Equal("① 渡る\n② 架かる", meanings.Lookup("橋を", "はしを"));
        Assert.Equal("共通", meanings.Lookup("橋", "ほか"));
        var marked = MeaningDictionary.Parse("橋\tはし\t渡る\n橋\tきょう\t脳\n橋\tはし\t架かる\n");
        Assert.Equal("① 渡る\n② 脳", marked.Lookup("橋", "ほか"));
        Assert.Equal("① 渡る\n② 脳", marked.Lookup("橋", null));
        var oneMatch = MeaningDictionary.Parse("橋\tはし\t端\n橋\t\t印なし\n橋\tきょう\t京\n");
        Assert.Equal("① 京\n② 印なし", oneMatch.Lookup("橋", "きょう"));
    }

    [Fact]
    public static void Meanings_DoNotUseKatakanaOnlyStems()
    {
        var meanings = MeaningDictionary.Parse("ナウい\t\t流行に合っている\n");
        Assert.Equal("流行に合っている", meanings.Lookup("ナウい", null));
        Assert.Null(meanings.Lookup("ナウかった", null));
    }

    [Fact]
    public static void Meanings_DoNotMatchPartOfAKanjiWord()
    {
        Assert.Null(MeaningDictionary.Parse("橋\t\tA\n").Lookup("橋渡し", null));
    }

    [Fact]
    public static void Translations_KeepKindOrderAndDropRepeatedWords()
    {
        var translations = TranslationDictionary.Parse("複雑\tna\tcomplex,complicated\n複雑\tn\tcomplexity\n複雑\tna\tcomplex\n複雑\tv\n");
        // な が付くなら な形容詞の訳を先に (同じ訳は 1 つ)。を が付くなら名詞を先にして、を を付けたまま
        Assert.Equal("complex|complicated|complexity", string.Join("|", translations.Lookup("複雑な", "")));
        Assert.Equal("complexityを|complexを|complicatedを", string.Join("|", translations.Lookup("複雑を", "")));
        Assert.Equal("complexityです|complexです|complicatedです", string.Join("|", translations.Lookup("複雑です", "")));
        // 助詞・だ・です などでないもの (複雑|ます) が続くなら出さない
        Assert.Empty(translations.Lookup("複雑ます", ""));
    }

    [Fact]
    public static void Translations_LimitDistinctWordsInPriorityOrder()
    {
        var translations = TranslationDictionary.Parse("複雑\tn\tA,B,A,C,D,E,F\n複雑\tna\tG,H,G,I,J,K,L\n");
        Assert.Equal("G|H|I|J|K", string.Join("|", translations.Lookup("複雑な", "")));
    }

    [Fact]
    public static void Candidates_KeepAddedOrderAndDropRepeatedWords()
    {
        var dictionary = new CandidateDictionary();
        dictionary.AddText("はし 橋 箸\nはし 端 橋\n");
        dictionary.Add("はし", ["箸", "嘴"]);
        dictionary.AddTabText("はし\t🌉\t🥢\n");
        Assert.Equal("橋|箸|端|嘴", string.Join("|", dictionary.LookupWords("はし")));
        Assert.Equal("🌉|🥢", string.Join("|", dictionary.LookupEmoji("はし")));
        Assert.Equal("橋|箸|端|嘴|🌉|🥢", string.Join("|", dictionary.Lookup("はし")));
    }

    [Fact]
    public static void JapaneseLexicon_KnowsReadingsAndTheirForms()
    {
        var romaji = new RomajiDetector(null);
        // 読みそのもの・活用した形 (たべ・たべろ、かき・かい・かいた、はやく)・付属語
        var lexicon = new JapaneseLexicon(romaji, "# 読み\nたべる\tv1\nかく\tv5k\nはやい\ti\nきょう\n");
        foreach (var word in (string[])["たべる", "たべ", "たべろ", "かく", "かき", "かか", "かい", "かいて", "かいた", "はやい", "はやく", "はやかっ", "きょう", "ます", "は"]) Assert.True(lexicon.IsWord(word), word);
        foreach (var word in (string[])["たべり", "かくる", "きょ", "v1", "# 読み"]) Assert.True(!lexicon.IsWord(word), word);
    }

    [Theory]
    [InlineData("デプロイ", "deploy")] // 手で書いた語
    [InlineData("エクスポート", "export")] // katakana-spellings.generated.txt を逆に引く語
    [InlineData("サーバー", "server")]
    [InlineData("サーバ", "server")]
    [InlineData("ライト", "light", "right", "write")]
    [InlineData("プルリクエスト", "pull request")]
    [InlineData("バグ", "bug")]
    [InlineData("シーシャープ", "C#")]
    public static void EnglishSpellings_StartWithTheCommonWords(string katakana, params string[] expected) =>
        Assert.Equal(expected, CandidateDictionary.Load(null).EnglishSpellings(katakana).Take(expected.Length));

    [Theory]
    [InlineData("アイ")] // 短い読みは手で書いた語だけ
    [InlineData("デス")] // です
    [InlineData("カレ")] // カレー (curry) の ー を省いた形とは見ない
    [InlineData("ー")]
    [InlineData("")]
    public static void EnglishSpellings_AreNotOfferedForShortJapaneseReadings(string katakana) =>
        Assert.Empty(CandidateDictionary.Load(null).EnglishSpellings(katakana));

    [Fact]
    public static void CandidateDictionary_BuiltInPackedTablesAndIsolation()
    {
        var first = CandidateDictionary.Load(null);
        var second = CandidateDictionary.Load(null);
        var baseCount = first.Count;
        // 組み込みの英字の語・カタカナ表記がパック表から引け、インスタンス間の追加が共有データへ漏れない
        Assert.Contains("Xiaomi", first.LookupWords("しゃおみ"));
        Assert.Contains("エクスポート", first.KatakanaSpellings("export"));
        first.Add("てすとどくじ", ["独自候補"]);
        Assert.Equal(baseCount + 1, first.Count);
        Assert.Equal(baseCount, second.Count);
        Assert.Contains("独自候補", first.LookupWords("てすとどくじ"));
        Assert.DoesNotContain("独自候補", second.LookupWords("てすとどくじ"));
        // 組み込みの同じ読みに足しても、見出しの数 (Count) は重複加算されない
        first.Add("はし", ["独自橋"]);
        Assert.Equal(baseCount + 1, first.Count);
        Assert.Contains("独自橋", first.LookupWords("はし"));
        // PackedKeyTable の重複排除・Count・コメント処理
        var spaceTable = PackedKeyTable.FromSpaceText("# comment\nはし 橋 箸 # inline\nはし 端 橋\n空行のみ \n");
        var tabTable = PackedKeyTable.FromTabText("  # comment\nはし\t🌉\t🥢\nえがお\t(#^.^#)\n");
        Assert.Equal(1, spaceTable.Count);
        Assert.Equal(["橋", "箸", "端"], spaceTable.Lookup("はし"));
        Assert.Equal(1, tabTable.CountKeysNotIn(spaceTable));
        Assert.Equal(["(#^.^#)"], tabTable.Lookup("えがお"));
        // PackedWordSet.MaxLength は空・非空ともに最大長を返す
        Assert.Equal(0, PackedWordSet.FromLines("").MaxLength);
        Assert.Equal(4, PackedWordSet.FromLines("a\nabcd\nab\n").MaxLength);
    }

    [Fact]
    public static void CandidateDictionary_ContainsMatchesWholeReadingsEmojiAndUserEntries()
    {
        var empty = new CandidateDictionary();
        Assert.False(empty.Contains("おしのこ"));
        empty.Add("どくじ", ["独自"]);
        Assert.True(empty.Contains("どくじ"));

        var builtIn = CandidateDictionary.Load(null);
        // 組み込みの RARE でない読み・絵文字の読みは含まれ、ユーザー追加分とも両立する
        Assert.True(builtIn.Contains("おしのこ"));
        Assert.True(builtIn.Contains("めるたいぷ"));
        Assert.True(builtIn.Contains("えがお"));

        // RARE のみの読み (どの非 RARE 読み・絵文字にも含まれない) は Contains に含めない
        var nonRare = new HashSet<string>(StringComparer.Ordinal);
        var rareOnly = new List<string>();
        foreach (var name in WordDictionary.EmbeddedNames)
        {
            foreach (var word in WordDictionary.ReadEmbedded(name, DictionarySource.Words))
            {
                foreach (var r in word.Readings)
                {
                    if (!r.Rare) nonRare.Add(r.Text);
                    else rareOnly.Add(r.Text);
                }
            }
        }
        foreach (var name in WordDictionary.EmojiNames)
        {
            foreach (var word in WordDictionary.ReadEmbedded(name, DictionarySource.Special))
                foreach (var r in word.Readings) nonRare.Add(r.Text);
        }
        var excludedRare = rareOnly.First(r => !nonRare.Contains(r));
        Assert.False(builtIn.Contains(excludedRare), excludedRare);

        builtIn.AddText("ゆーざーついか ユーザー追加\n");
        builtIn.AddTabText("ゆーざーえもじ\t😀\n");
        Assert.True(builtIn.Contains("ゆーざーついか"));
        Assert.True(builtIn.Contains("ゆーざーえもじ"));
        Assert.False(CandidateDictionary.Load(null).Contains("ゆーざーついか"));

        var proper = ProperNouns.Load(null);
        Assert.True(proper.Contains("github"));
        Assert.Equal("GitHub", proper.Canonical("github"));
        Assert.Contains("github", proper.LowercaseWords);
    }

    [Fact]
    public static void Translations_LookupParityAcrossEndingsAndFallback()
    {
        var translations = TranslationDictionary.Parse(
            "静か\tna\tquiet\n静か\tadv\tquietly\n静か\tn\tquietness\n" +
            "ゆっくり\tadv\tslowly\n川\tn\triver\n");
        Assert.Equal(["quietness", "quiet", "quietly"], translations.Lookup("静か", "しずか"));
        Assert.Equal(["quiet", "quietness", "quietly"], translations.Lookup("静かな", "しずかな"));
        // に: adv, na が先で に を外し、n は に を残す
        Assert.Equal(["quietly", "quiet", "quietnessに"], translations.Lookup("静かに", "しずかに"));
        Assert.Equal(["riverから"], translations.Lookup("川から", "かわから"));
        Assert.Empty(translations.Lookup("川ます", "かわます"));
        // text で見つからなければ reading にフォールバックする
        Assert.Equal(["slowly"], translations.Lookup("ユックリ", "ゆっくり"));
        Assert.Empty(translations.Lookup("未知", "みち"));
        Assert.Empty(translations.Lookup("みち", "みち"));
    }
}
