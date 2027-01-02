// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Libraries.Chars;

namespace Meltype.Tests;

public static class KanaCharsTests
{
    [Fact]
    public static void Combine_AttachesSoundMarks()
    {
        // 濁点 (゛) と半濁点 (゜) は、付けられる直前のかなに付けて 1 文字にする。カタカナと踊り字 (ゝ) にも付く
        Assert.Equal('が', KanaChars.Combine('か', '゛'));
        Assert.Equal('ば', KanaChars.Combine('は', '゛'));
        Assert.Equal('ゔ', KanaChars.Combine('う', '゛'));
        Assert.Equal('ガ', KanaChars.Combine('カ', '゛'));
        Assert.Equal('ゞ', KanaChars.Combine('ゝ', '゛'));
        Assert.Equal('ぱ', KanaChars.Combine('は', '゜'));
        Assert.Equal('パ', KanaChars.Combine('ハ', '゜'));
    }

    [Fact]
    public static void Combine_ReturnsNullWhenTheMarkDoesNotFit()
    {
        // 付かない組 (あ + ゛・か + ゜) と、濁点・半濁点でない文字は null
        Assert.Null(KanaChars.Combine('あ', '゛'));
        Assert.Null(KanaChars.Combine('か', '゜'));
        Assert.Null(KanaChars.Combine('か', 'ー'));
    }

    [Fact]
    public static void ToHalfWidthKatakana_MatchesFormDReferenceAcrossAllBmpScalars()
    {
        static string Reference(string katakana)
        {
            const string full = "。「」、・ヲァィゥェォャュョッーアイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワンヵヶ";
            const string half = "｡｢｣､･ｦｧｨｩｪｫｬｭｮｯｰｱｲｳｴｵｶｷｸｹｺｻｼｽｾｿﾀﾁﾂﾃﾄﾅﾆﾇﾈﾉﾊﾋﾌﾍﾎﾏﾐﾑﾒﾓﾔﾕﾖﾗﾘﾙﾚﾛﾜﾝｶｹ";
            var builder = new System.Text.StringBuilder(katakana.Length);
            foreach (var c in katakana.Normalize(System.Text.NormalizationForm.FormD))
            {
                if (c is '゙' or '゛') { builder.Append('ﾞ'); continue; }
                if (c is '゚' or '゜') { builder.Append('ﾟ'); continue; }
                var index = full.IndexOf(c);
                builder.Append(index >= 0 ? half[index] : c);
            }
            return builder.ToString();
        }

        for (var code = 0; code <= 0xFFFF; code++)
        {
            var c = (char)code;
            if (char.IsSurrogate(c)) continue;
            var s = c.ToString();
            string expected;
            try
            {
                expected = Reference(s);
            }
            catch (ArgumentException)
            {
                Assert.Throws<ArgumentException>(() => KanaChars.ToHalfWidthKatakana(s));
                continue;
            }
            Assert.Equal(expected, KanaChars.ToHalfWidthKatakana(s));
        }

        foreach (var sample in new[] { "", "ascii123", "ガギグゲゴパピプペポヴヷヸヹヺ", "がぎぐげご", "ア漢字イ", "ẹ́", new string('ガ', 300) })
        {
            Assert.Equal(Reference(sample), KanaChars.ToHalfWidthKatakana(sample));
        }

        // 変換不要な文字列は同じ参照を返す
        var unchanged = "abc123漢字";
        Assert.Same(unchanged, KanaChars.ToHalfWidthKatakana(unchanged));
    }

    [Fact]
    public static void KanaAndTextChars_MatchReferenceAcrossAllBmpCharsAndKeepUnchangedReference()
    {
        static string RefToHiragana(string t) => new(t.Select(c => KanaChars.IsKatakana(c) ? (char)(c - 0x60) : c).ToArray());
        static string RefToKatakana(string t) => new(t.Select(c => KanaChars.IsHiragana(c) ? (char)(c + 0x60) : c).ToArray());
        static string RefToHalfWidth(string t) => new(t.Select(c => c is >= '！' and <= '～' ? (char)(c - 0xFEE0) : c == '　' ? ' ' : c).ToArray());
        static string RefToFullWidth(string t) => new(t.Select(c => c is >= '!' and <= '~' ? (char)(c + 0xFEE0) : c == ' ' ? '　' : c).ToArray());
        static string RefSymbolsToHalfWidth(string t) => new(t.Select(c => c switch
        {
            '’' => '\'',
            '”' => '"',
            '￥' => '¥',
            >= '！' and <= '～' when !char.IsLetterOrDigit(c) => (char)(c - 0xFEE0),
            _ => c,
        }).ToArray());

        for (var code = 0; code <= 0xFFFF; code++)
        {
            var s = ((char)code).ToString();
            Assert.Equal(RefToHiragana(s), KanaChars.ToHiragana(s));
            Assert.Equal(RefToKatakana(s), KanaChars.ToKatakana(s));
            Assert.Equal(RefToHalfWidth(s), TextChars.ToHalfWidth(s));
            Assert.Equal(RefToFullWidth(s), TextChars.ToFullWidth(s));
            Assert.Equal(RefSymbolsToHalfWidth(s), TextChars.SymbolsToHalfWidth(s));
            Assert.Equal(s.Any(KanaChars.IsJapanese), TextChars.IsJapaneseText(s));
        }

        var hiragana = "ひらがな";
        Assert.Same(hiragana, KanaChars.ToHiragana(hiragana));
        var katakana = "カタカナ";
        Assert.Same(katakana, KanaChars.ToKatakana(katakana));
        Assert.Same(hiragana, TextChars.ToHalfWidth(hiragana));
        Assert.Same(hiragana, TextChars.ToFullWidth(hiragana));
        Assert.Same(hiragana, TextChars.SymbolsToHalfWidth(hiragana));
        Assert.Same("2025年", TextChars.NormalizeHalfWidth("2025年", "2025ねん"));
        Assert.Same("漢字", TextChars.NormalizeHalfWidth("漢字", "かんじ"));
        Assert.Equal("2025a年", TextChars.NormalizeHalfWidth("２０２５ａ年", "2025aねん"));
    }
}
