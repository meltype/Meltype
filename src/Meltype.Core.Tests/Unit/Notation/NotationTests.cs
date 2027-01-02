// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Config;
using Meltype.Notation;

namespace Meltype.Tests;

/// <summary>見せる表記の規則 (<see cref="NotationRules"/>) の表。</summary>
public static class NotationTests
{
    private static TextSpan E(string text) => new(SpanKind.English, text);

    private static TextSpan J(string text) => new(SpanKind.Japanese, text);

    private static TextSpan P(string text) => new(SpanKind.Protected, text);

    private static ComposedText Text(params TextSpan[] spans) => ComposedText.Concat(spans.Select(s => ComposedText.Of(s.Kind, s.Text)));

    [Fact]
    public static void MarkdownSymbols_AreHalfWidth_WhenTypedTwice()
    {
        foreach (var (text, typed, expected) in new[]
                 {
                     ("＊あ＊", "*a*", "*あ*"), ("＊＊太字＊＊", "**futoji**", "**太字**"), ("＊", "*", "*"), ("＋", "+", "+"), ("＊＊あ＋＊＊", "**a+**", "**あ＋**"), ("あ＊", "a*", "あ＊"), ("＊＊", "", "＊＊"), ("｀あ｀", "`a`", "`あ`"), ("｀", "`", "`"),
                 })
        {
            Assert.Equal(expected, NotationRules.Show(ComposedText.Kana(text), typed, SymbolStyle.Auto, OpenQuotes.None).Text, text);
        }
    }

    [Fact]
    public static void Spaces_FollowTheSettings()
    {
        foreach (var (text, before, after, english, numbers, expected) in new (string, string?, string?, bool, bool, string)[]
                 {
                     ("今日はGitHubに3回", null, null, false, false, "今日はGitHubに3回"),
                     ("今日はGitHubに3回", null, null, true, false, "今日は GitHub に3回"),
                     ("今日はGitHubに3回", null, null, false, true, "今日はGitHubに 3 回"),
                     ("今日はGitHubに3回", null, null, true, true, "今日は GitHub に 3 回"),
                     ("に", "GitHub", null, true, false, " に"),
                     ("GitHub", "今日は", "に", true, false, " GitHub "),
                     ("、", "GitHub", null, true, true, "、"),
                 })
        {
            var settings = new Settings { SpaceAroundEnglish = english, SpaceAroundNumbers = numbers };
            Assert.Equal(expected, NotationRules.Commit(ComposedText.Of(SpanKind.Japanese, text), before, after, settings).Text, $"{before}|{text}|{after}");
        }
    }

    [Fact]
    public static void Spaces_KeepTheKindsOfSpans()
    {
        var spaced = NotationRules.Commit(Text(J("今日は"), E("GitHub")) + ComposedText.Kana("、"), null, null, new Settings { SpaceAroundEnglish = true });
        Assert.Equal("今日は GitHub，", NotationRules.Write(spaced, PunctuationStyle.FullWidthCommaPeriod));
    }

    [Fact]
    public static void Spaces_AreNotAddedInsideEnglishAndProtectedSpans()
    {
        var settings = new Settings { SpaceAroundEnglish = true, SpaceAroundNumbers = true };
        foreach (var (text, expected) in new (ComposedText, string)[]
                 {
                     // 保護区間の中の日本語と英字の間には入れない。前後の日本語との間には、区間の端が英数字なら入れる
                     (Text(J("見て"), P("~/資料abc/x.md"), J("です")), "見て~/資料abc/x.md です"),
                     (Text(J("ここ"), P("https://x.com/日本3"), J("に")), "ここ https://x.com/日本3 に"),
                     (Text(E("Hello."), J("今日は")), "Hello.今日は"),
                     (Text(J("今日は"), E("GitHub"), J("に3回")), "今日は GitHub に 3 回"),
                 })
        {
            Assert.Equal(expected, NotationRules.Commit(text, null, null, settings).Text, expected);
        }
        // 保護区間のすぐ後ろの日本語の区間の数字は、保護区間の語に含めない。英語の区間と、日本語で始まる保護区間の間にも入れる
        foreach (var (text, english, numbers, expected) in new (ComposedText, bool, bool, string)[]
                 {
                     (Text(J("は"), P("https://a.jp/資料"), J("3つ")), false, true, "はhttps://a.jp/資料 3 つ"),
                     (Text(J("は"), P("https://a.jp/資料"), J("3つ")), true, false, "は https://a.jp/資料3つ"),
                     (Text(J("は"), E("x"), P("資料"), J("に")), true, false, "は x 資料に"),
                     (Text(J("今日は"), E("GitHub"), P("資料"), J("です")), true, false, "今日は GitHub 資料です"),
                 })
        {
            Assert.Equal(expected, NotationRules.Commit(text, null, null, new Settings { SpaceAroundEnglish = english, SpaceAroundNumbers = numbers }).Text, expected);
        }
        // 区切りの記号だけの英語の区間 (, / !) をまたいで語をつながない。3 は数字だけの語
        foreach (var mark in new[] { ",", "/", "!" })
        {
            Assert.Equal($"GitHub{mark}3 かい", NotationRules.Commit(Text(E("GitHub"), E(mark), J("3かい")), null, null, new Settings { SpaceAroundNumbers = true }).Text, mark);
        }
        // 英語の区間は 1 語。英字があれば、数字で始まっても英単語の設定に従う (3,000en を 3 と 000en に分けない)
        Assert.Equal("今日は 3,000en", NotationRules.Commit(Text(J("今日は"), E("3,000en")), null, null, new Settings { SpaceAroundEnglish = true }).Text);
    }

    [Fact]
    public static void Punctuation_IsWrittenOnlyInTypedMarks_AndReadBack()
    {
        foreach (var (style, written) in new[]
                 {
                     (PunctuationStyle.Japanese, "モーニング娘。、。"), (PunctuationStyle.FullWidthCommaPeriod, "モーニング娘。，．"),
                     (PunctuationStyle.FullWidthCommaKuten, "モーニング娘。，。"), (PunctuationStyle.ToutenFullWidthPeriod, "モーニング娘。、．"),
                 })
        {
            Assert.Equal(written, NotationRules.Write(Text(J("モーニング娘。")) + ComposedText.Kana("、。"), style), style.ToString());
            Assert.Equal("モーニング娘。、。", NotationRules.Read(written, style), style.ToString());
        }
    }

    /// <summary>
    /// 読みのまま見せる文字を設定の句読点にする (<see cref="Punctuation.Rewrite"/>) と、区間から書いた文字 (<see cref="NotationRules.Write"/>) と同じになる。
    /// 変換の候補は 1 語ずつなので、区間を作らずにこちらで書く (ClauseCandidates.DistinctShown)。
    /// </summary>
    [Fact]
    public static void Punctuation_RewritingAReadingEqualsWritingItsSpans()
    {
        foreach (var style in Enum.GetValues<PunctuationStyle>())
            foreach (var reading in new[] { "、", "。", "、。", "きょう、は。", "モーニング娘。", "、a、", "あ。い、う" })
                Assert.Equal(NotationRules.Write(ComposedText.Kana(reading), style), Punctuation.Rewrite(reading, style), $"{style} {reading}");
    }

    [Fact]
    public static void Text_IsTheSpansAndIsBuiltOnlyWhenRead()
    {
        Assert.Equal("", ComposedText.Empty.Text);
        Assert.Equal("", ComposedText.Of(SpanKind.Japanese, "").Text);
        var text = Text(J("今日は"), E("GitHub"), P("資料")) + ComposedText.Kana("、");
        TextSpan[] spans =
        [
            new(SpanKind.Japanese, "今日は"), new(SpanKind.English, "GitHub"), new(SpanKind.Protected, "資料"), new(SpanKind.Punctuation, "、"),
        ];
        Assert.Equal(spans, text.Spans);
        Assert.Equal("今日はGitHub資料、", text.Text);
        Assert.Equal(text.Text.Length, text.Length);
        Assert.Equal("今日はGitHub資料、", text.ToString());
    }
}
