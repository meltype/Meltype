// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Dictionary;
using Meltype.Conversion;
using Meltype.Conversion.Engines;

namespace Meltype.Tests;

/// <summary>ユーザー辞書の語を変換エンジンに渡す (#1262)。</summary>
public static class UserDictionaryEngineTests
{
    [Fact]
    public static void BuiltInConjugatingWords_AreGivenToTheEngine()
    {
        var dictionary = new UserDictionary(null);
        dictionary.Add("ほんあか", "本垢");
        var words = dictionary.EngineWords().Words;
        Assert.True(words.Contains(new UserWord("あげあしとる", "揚げ足取る", "動詞ラ行五段")), "変換エンジンの補正の活用する語句を、品詞と一緒に渡す");
        Assert.True(words.Contains(new UserWord("ごかいうむ", "誤解生む", "動詞マ行五段")), "語の辞書の活用する語も渡す");
        Assert.Equal("ほんあか", string.Join(" ", dictionary.Words.Select(w => w.Reading)), "同梱の語はユーザー辞書の一覧に出さない");
        Assert.True(!words.Any(w => w.Word is "ブルアカ" or "メスガキ口調" or "所詮"), "活用しない語と語句は変換辞書に入っているので渡さない");
        Assert.Empty(dictionary.Lookup("あげあしとる"));
        Assert.Empty(new UserDictionary(null, builtIn: false).EngineWords().Words);
        Assert.True(new UserDictionary(null).EngineWords().Words.Count <= 50, "同梱の語をユーザー辞書に渡しすぎない (#3047)");
    }

    [Fact]
    public static void UserReading_HidesTheSameBuiltInWord()
    {
        var dictionary = new UserDictionary(null);
        Assert.True(dictionary.EngineWords().Words.Any(w => w.Word == "揚げ足取る"), "同梱の語も渡す");
        dictionary.Add("あげあしとる", "上げ足取る");
        Assert.True(dictionary.EngineWords().Words.Where(w => w.Reading == "あげあしとる").Select(w => w.Word).SequenceEqual(["上げ足取る"]), "同じ読みの同梱の語は渡さない");
        dictionary.Add("いちがっき", "壱学期");
        var k = new TypingHarness.Keyboard(converter: new TypingHarness.SplitConverter(new() { ["いちがっき"] = [new("いちがっき", "壱学期")] }), userDictionary: dictionary);
        k.Type("ichigakki ");
        Assert.Equal("壱学期", string.Concat(k.Host.View!.Clauses!));
    }

    [Fact]
    public static void UserWordInsideAnEngineClause_KeepsTheEngineResult()
    {
        var dictionary = new UserDictionary(null, builtIn: false);
        dictionary.Add("にこ", "(*>ω<*)");
        dictionary.Add("へん", "返信が遅くなり、誠に申し訳ありません。");
        var engine = new TypingHarness.SplitConverter(new()
        {
            ["にこみはんばーぐ"] = [new("にこみ", "煮込み"), new("はんばーぐ", "ハンバーグ")],
            ["へんかんこうりつがよくない"] = [new("へんかんこうりつが", "変換効率が"), new("よくない", "良くない")],
            ["にこ"] = [new("にこ", "(*>ω<*)")],
        });
        var k = new TypingHarness.Keyboard(converter: engine, userDictionary: dictionary);
        k.Type("nikomihannba-gu ");
        Assert.Equal("煮込みハンバーグ", string.Concat(k.Host.View!.Clauses!));
        k = new TypingHarness.Keyboard(converter: engine, userDictionary: dictionary);
        k.Type("hennkannkouritugayokunai ");
        Assert.Equal("変換効率が良くない", string.Concat(k.Host.View!.Clauses!));
        k = new TypingHarness.Keyboard(converter: engine, userDictionary: dictionary);
        k.Type("niko ");
        Assert.Equal("(*>ω<*)", string.Concat(k.Host.View!.Clauses!), "登録した読みだけなら、変換エンジンが選んだ登録語");
    }

    [Fact]
    public static void UserSymbolWord_IsNotTurnedBackIntoKana()
    {
        var registered = new TypingHarness.Keyboard(converter: new TypingHarness.SplitConverter(new() { ["なかてん"] = [new("なかてん", "・") { UserWord = true }] }));
        registered.Type("nakaten ");
        Assert.Equal("・", string.Concat(registered.Host.View!.Clauses!));
        var plain = new TypingHarness.Keyboard(converter: new TypingHarness.SplitConverter(new() { ["から"] = [new("から", "～")] }));
        plain.Type("kara ");
        Assert.Equal("から", string.Concat(plain.Host.View!.Clauses!));
    }

    /// <summary>手で登録した語は、ほかの語をいくつ登録していても (辞書をまとめて取り込んでも) 変換に出る。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(30)]
    [InlineData(10000)]
    public static void RegisteredWord_IsUsedHoweverManyOthersAreRegistered(int others)
    {
        var engine = WithWords(others);
        Assert.Equal("鈴樹さんが来た", engine.ConvertText("すずきさんがきた", null));
        Assert.Equal("浩嗣さんに連絡する", engine.ConvertText("こうじさんにれんらくする", null));
    }

    /// <summary>登録した語の読みを含む別の語と、登録した語と関係の無い文は、いくつ登録していても変わらない。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(10000)]
    public static void RegisteredWord_DoesNotBreakOtherWords(int others)
    {
        var engine = WithWords(others);
        Assert.Equal("工事中の道路", engine.ConvertText("こうじちゅうのどうろ", null));
        Assert.Equal("工場を見る", engine.ConvertText("こうじょうをみる", null));
        Assert.Equal("会議の資料を確認する", engine.ConvertText("かいぎのしりょうをかくにんする", null));
    }

    /// <summary>よくある語と同じ読みの名前と、関係の無い others 語を登録した変換エンジン。</summary>
    private static EngineConverter WithWords(int others)
    {
        var engine = ConverterCalls.Engine();
        // 読みは ぬ と 0〜9 に当てたかな 5 文字。文の読みに重ならない
        var unrelated = Enumerable.Range(0, others).Select(i => (Reading: "ぬ" + string.Concat($"{i:D5}".Select(d => "ぬへほむめゆよらりろ"[d - '0'])), Word: $"語{i}", Pos: UserWord.Noun));
        engine.SetUserDictionary([("すずき", "鈴樹", UserWord.Noun), ("こうじ", "浩嗣", UserWord.Noun), .. unrelated]);
        return engine;
    }
}
