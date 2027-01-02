// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Config;
using Meltype.Notation;

namespace Meltype.Tests;

/// <summary>
/// 変換ボックスの区間 (<see cref="ComposedText"/>) の作り方と、句読点・Markdown の記号の当て方。
/// 入力中のほとんどを通る道 (句読点も打った記号も無い読み) が、区間を 1 つだけ作ることも確かめる。
/// </summary>
public static class ComposedTextTests
{
    [Fact]
    public static void Kana_IsOneSpan_WithoutMarks()
    {
        var text = ComposedText.Kana("きょうは");
        Assert.Equal("きょうは", text.Text);
        var span = Assert.Single(text.Spans);
        Assert.Equal(SpanKind.Japanese, span.Kind);
        Assert.Empty(ComposedText.Kana("").Spans);
    }

    [Fact]
    public static void Kana_SplitsTheTypedMarksIntoPunctuationSpans()
    {
        var text = ComposedText.Kana("あ、い。う");
        Assert.Equal("あ、い。う", text.Text);
        Assert.Equal(
            new[] { (SpanKind.Japanese, "あ"), (SpanKind.Punctuation, "、"), (SpanKind.Japanese, "い"), (SpanKind.Punctuation, "。"), (SpanKind.Japanese, "う") },
            text.Spans.Select(span => (span.Kind, span.Text)));
    }

    [Fact]
    public static void Reading_MakesTheTypedSymbolsSymbolSpans()
    {
        var text = ComposedText.Reading("あ/い");
        Assert.Equal("あ/い", text.Text);
        Assert.Equal(
            new[] { (SpanKind.Japanese, "あ"), (SpanKind.Symbol, "/"), (SpanKind.Japanese, "い") },
            text.Spans.Select(span => (span.Kind, span.Text)));
        // 記号の無い読みは、かなと同じ
        Assert.Equal(ComposedText.Kana("あい").Spans, ComposedText.Reading("あい").Spans);
    }

    [Fact]
    public static void AddingEmptyText_IsTheOtherSide()
    {
        var text = ComposedText.Kana("あ");
        Assert.Same(text, ComposedText.Empty + text);
        Assert.Same(text, text + ComposedText.Empty);
        Assert.Equal("あい", (text + ComposedText.Kana("い")).Text);
    }

    [Fact]
    public static void Write_AppliesThePunctuationSetting_OnlyToTheTypedMarks()
    {
        Assert.Equal("あ，い", Punctuation.Write(ComposedText.Kana("あ、い"), PunctuationStyle.FullWidthCommaPeriod));
        Assert.Equal("あ、い", Punctuation.Write(ComposedText.Kana("あ、い"), PunctuationStyle.Japanese));
        // 語の中の 、。 (モーニング娘。) は変えない
        Assert.Equal("モーニング娘。", Punctuation.Write(ComposedText.Of(SpanKind.Japanese, "モーニング娘。"), PunctuationStyle.FullWidthCommaPeriod));
        Assert.Equal("", Punctuation.Write(ComposedText.Empty, PunctuationStyle.FullWidthCommaPeriod));
        Assert.Throws<InvalidOperationException>(() => Punctuation.Write(ComposedText.Of(SpanKind.Symbol, "*"), PunctuationStyle.Japanese));
    }

    [Fact]
    public static void MarkdownSymbols_AreHalfWidth_ForTheMarkdownMarkers()
    {
        foreach (var (text, typed, expected) in new[]
                 {
                     ("＊あ＊", "*a*", "*あ*"), ("＊＊", "**", "**"), ("＊", "a*", "＊"), ("＋", "+", "+"), ("｀あ｀", "`a`", "`あ`"),
                 })
        {
            Assert.Equal(expected, MarkdownSymbols.Apply(ComposedText.Kana(text), typed).Text, typed);
        }
    }

    [Fact]
    public static void InlineSingleSpan_ImplementsReadOnlyListAndMapsCleanly()
    {
        Assert.Empty(ComposedText.Empty);
        Assert.Equal("", ComposedText.Empty.Text);
        Assert.Throws<ArgumentOutOfRangeException>(() => ComposedText.Empty[0]);

        var single = ComposedText.Of(SpanKind.Japanese, "きょう");
        Assert.Same(single, single.Spans);
        Assert.Single(single);
        Assert.Equal(new TextSpan(SpanKind.Japanese, "きょう"), single[0]);
        Assert.Throws<ArgumentOutOfRangeException>(() => single[1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => single[-1]);
        Assert.Equal([new TextSpan(SpanKind.Japanese, "きょう")], single.ToArray());

        // 1 要素の OfSpans・Concat も単一区間として扱う
        var fromList = ComposedText.OfSpans([new TextSpan(SpanKind.English, "abc")]);
        Assert.Single(fromList);
        Assert.Equal("abc", fromList.Text);
        var fromConcat = ComposedText.Concat([ComposedText.Empty, single, ComposedText.Empty]);
        Assert.Single(fromConcat);
        Assert.Equal(single[0], fromConcat[0]);

        // 遅延列挙でも 0 / 1 / 複数区間が正しく動く
        IEnumerable<ComposedText> Lazy(params ComposedText[] items)
        {
            foreach (var item in items) yield return item;
        }
        Assert.Same(ComposedText.Empty, ComposedText.Concat(Lazy(ComposedText.Empty)));
        Assert.Equal("きょう", ComposedText.Concat(Lazy(single)).Text);
        Assert.Equal("きょうabc", ComposedText.Concat(Lazy(single, fromList)).Text);

        // 変更が無ければ MapChars は同じインスタンスを返す
        Assert.Same(single, single.MapChars(s => s));
        Assert.Equal("きょう!", single.MapChars(s => s + "!").Text);
    }

    /// <summary>区間の数をいくつにしても、つないだ文字が区間の文字の並びになる (2・3・4 つ以上は、それぞれの速い道を通る)。</summary>
    [Fact]
    public static void BuildText_JoinsEverySpanCount()
    {
        TextSpan[] spans =
        [
            new(SpanKind.Japanese, "きょう"), new(SpanKind.Punctuation, "、"), new(SpanKind.English, "abc"),
            new(SpanKind.Symbol, "/"), new(SpanKind.Japanese, "い"), new(SpanKind.Protected, "https://example.com"),
        ];
        for (var count = 0; count <= spans.Length; count++)
        {
            var text = ComposedText.OfSpans([.. spans.Take(count)]);
            Assert.Equal(string.Concat(spans.Take(count).Select(span => span.Text)), text.Text);
            Assert.Equal(count, text.Count);
            Assert.Equal(spans.Take(count).ToArray(), text.Spans.ToArray());
        }
        // 文字の無い区間が混じっても、区間の数はそのまま
        var withEmpty = ComposedText.OfSpans([new(SpanKind.Japanese, "あ"), new(SpanKind.Punctuation, ""), new(SpanKind.Japanese, "い")]);
        Assert.Equal("あい", withEmpty.Text);
        Assert.Equal(3, withEmpty.Count);
    }

    /// <summary>区間が 1 つだけの並びは、その区間の値をそのまま使う (作った値を組み直さない)。</summary>
    [Fact]
    public static void Concat_KeepsTheSingleSpanValue()
    {
        var single = ComposedText.Of(SpanKind.Japanese, "きょう");
        Assert.Same(single, ComposedText.Concat([single]));
        Assert.Same(single, ComposedText.Concat([ComposedText.Empty, single, ComposedText.Empty]));
        Assert.Same(ComposedText.Empty, ComposedText.Concat([]));
        Assert.Same(ComposedText.Empty, ComposedText.Concat([ComposedText.Empty, ComposedText.Empty]));
    }

    /// <summary>2 つ以上の区間は、区間の種類のまま順に並べる。</summary>
    [Fact]
    public static void Concat_JoinsTheSpansInOrder()
    {
        var joined = ComposedText.Concat([ComposedText.Of(SpanKind.Japanese, "きょう"), ComposedText.Kana("は、い"), ComposedText.English("ab")]);
        Assert.Equal("きょうは、いab", joined.Text);
        Assert.Equal(
            [(SpanKind.Japanese, "きょう"), (SpanKind.Japanese, "は"), (SpanKind.Punctuation, "、"), (SpanKind.Japanese, "い"), (SpanKind.English, "ab")],
            joined.Spans.Select(span => (span.Kind, span.Text)));
    }
}
