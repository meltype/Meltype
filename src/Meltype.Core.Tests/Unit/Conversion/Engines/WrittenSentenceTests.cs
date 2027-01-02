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
}
