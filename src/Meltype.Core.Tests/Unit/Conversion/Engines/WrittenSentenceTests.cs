// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Detection;

namespace Meltype.Tests;

/// <summary>Zenzai の答えを、辞書の語とカタカナで読みに当てはめる。</summary>
public static class WrittenSentenceTests
{
    [Theory]
    // 辞書に無いカタカナの語があっても、答えを使う (キチゲ解放 が 基地げ解放 になっていた)
    [InlineData("ぎょむりんがきた", "ギョムリンが来た", "ギョムリンが来た")]
    [InlineData("ともだちとぎょむりーぬした", "友達とギョムリーヌした", "友達とギョムリーヌした")]
    // 読みと違うカタカナは、Zenzai が作った語なので使わない
    [InlineData("ぎょむりんがきた", "ギョムランが来た", null)]
    [InlineData("ぎょむりんがきた", "ギョムリンゴが来た", null)]
    public static void WordsInKatakana_NeedNotBeListed(string reading, string answer, string? expected)
    {
        var converter = CompositionDetector.CreateDefault().Engine.Converter;
        var written = converter.Read(answer, reading, "", null);
        Assert.Equal(expected, written is null ? null : string.Concat(converter.Convert(reading, null, 1, converter.After(""), written).Select(s => s.Current.Surface)));
    }

    [Theory]
    // 辞書の値段が大きく離れた答えは、Zenzai が作った言い方なので使わない
    [InlineData("きのうのよる", "機能の夜", "昨日の夜")]
    [InlineData("はんかせいのう", "半可精嚢", "汎化性能")]
    [InlineData("せいてきかたづけ", "性的片付け", "静的型付け")]
    // 辞書に 1 語で無く継ぎはぎになる語 (基地+げ) と、Meltype の辞書に載せた語は、値段が離れていても使う
    [InlineData("きちげかいほう", "キチゲ解放", "キチゲ解放")]
    [InlineData("よあそびのらいぶ", "YOASOBIのライブ", "YOASOBIのライブ")]
    // 前の て の品詞が違う答えは、その品詞から続けて値段を比べる (寝てて草 が 寝ててくさ になっていた)
    [InlineData("おくれててくさ", "遅れてて草", "遅れてて草")]
    // 値段が近ければ、文全体を読む Zenzai の答えを使う
    [InlineData("ひなんしじがでている", "避難指示が出ている", "避難指示が出ている")]
    public static void WordsTooDear_AreNotTakenOver(string reading, string answer, string expected)
    {
        var converter = CompositionDetector.CreateDefault().Engine.Converter;
        var written = converter.Read(answer, reading, "", null);
        Assert.NotNull(written);
        Assert.Equal(expected, string.Concat(converter.Convert(reading, null, 1, converter.After(""), written).Select(s => s.Current.Surface)));
    }

    [Theory]
    // 話し言葉やあだ名は辞書に無く、知っている語になる。答えが打ったままのひらがななら、値段を比べずに使う (しゅごい が 主語い、さくちゃん が 咲ちゃん になっていた)
    [InlineData("しゅごい", "しゅごい", "しゅごい")]
    [InlineData("やばたにえん", "やばたにえん", "やばたにえん")]
    [InlineData("さくちゃんかわいい", "さくちゃんかわいい", "さくちゃんかわいい")]
    [InlineData("めめのしんきょく", "めめの新曲", "めめの新曲")]
    // 1 文字の語としては辞書に無いひらがな (ぴ・ぺ) のある答えも読む
    [InlineData("うれぴー", "うれぴー", "うれぴー")]
    [InlineData("よわぺだがすき", "よわぺだが好き", "よわぺだが好き")]
    // ー は前の語の一部なので、ー の前では語を分けない (さむ だけを 寒 と比べない)
    [InlineData("さむーい", "さむーい", "さむーい")]
    public static void HiraganaAsTyped_IsTakenOver(string reading, string answer, string expected)
    {
        var converter = CompositionDetector.CreateDefault().Engine.Converter;
        var written = converter.Read(answer, reading, "", null);
        Assert.NotNull(written);
        Assert.Equal(expected, string.Concat(converter.Convert(reading, null, 1, converter.After(""), written).Select(s => s.Current.Surface)));
    }
}
