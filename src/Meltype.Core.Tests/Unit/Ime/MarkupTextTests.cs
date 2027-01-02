// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Libraries.CodeText;

namespace Meltype.Tests;

/// <summary>HTML・JSX の、タグの後ろの本文か (#3718)。</summary>
public static class MarkupTextTests
{
    [Theory]
    [InlineData("<p>")]
    [InlineData("    <p>今日は")]
    [InlineData("<p class=\"a > b\" hidden>")]
    [InlineData("<p>今日は<b>明日</b>")]
    [InlineData("<p>今日は<br>")]
    [InlineData("<p>今日は<br />")]
    [InlineData("<br>")]
    [InlineData("<label><input type=\"checkbox\"> ")]
    [InlineData("<p>Don't ")]
    [InlineData("<p>A &amp; ")]
    [InlineData("<li><a href='/'>")]
    [InlineData("<!-- 説明 --><p>")]
    [InlineData("</ul><p>")]
    public static void TextInBoth(string line)
    {
        Assert.True(MarkupText.IsText(line, Markup.Html));
        Assert.True(MarkupText.IsText(line, Markup.Jsx));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<")]
    [InlineData("<p")]
    [InlineData("<p class=\"")]
    [InlineData("<p title=\"今日は")]
    [InlineData("<p>今日は<")]
    [InlineData("<p>今日は</")]
    [InlineData("<p>今日は</p>")]
    [InlineData("<p>&nb")]
    [InlineData("</p>")]
    [InlineData("<p>\n")]
    [InlineData("<!-- <p>")]
    [InlineData("const html = \"<p>")]
    [InlineData("a < b")]
    public static void CodeInBoth(string line)
    {
        Assert.False(MarkupText.IsText(line, Markup.Html));
        Assert.False(MarkupText.IsText(line, Markup.Jsx));
    }

    [Theory]
    [InlineData("<!DOCTYPE html>", false)]
    [InlineData("<meta charset=\"utf-8\">", false)]
    [InlineData("<script>", false)]
    [InlineData("<style>p { color: red }", false)]
    [InlineData("<script>\nif (a) b = <p>", false)]
    [InlineData("<script>\n</script>\n<p>", true)]
    [InlineData("Hello<b>", true)]
    [InlineData("<p>{", true)]
    public static void Html(string text, bool expected) => Assert.Equal(expected, MarkupText.IsText(text, Markup.Html));

    [Theory]
    [InlineData("return <p>", true)]
    [InlineData("return (<>", true)]
    [InlineData("<button onClick={() => save('>')}>", true)]
    [InlineData("<p>{name}", true)]
    [InlineData("<ul>{items.map(i => <li>", true)]
    [InlineData("<ul>{items.map(i => { return <li>", true)]
    [InlineData("{ok ? <b>はい</b> : <i>", true)]
    [InlineData("<p>{", false)]
    [InlineData("<p>{name", false)]
    [InlineData("<ul>{items.map(i => <li>項目</li>", false)]
    [InlineData("<Icon />", false)]
    [InlineData("const a: Array<string>", false)]
    [InlineData("const [n, setN] = useState<number>(0);", false)]
    [InlineData("const m = new Map<string, Array<number>>();", false)]
    [InlineData("const f = <T,>(x: T) => ", false)]
    [InlineData("const f = <T extends object>(x: T) => ", false)]
    [InlineData("// <p>", false)]
    public static void Jsx(string text, bool expected) => Assert.Equal(expected, MarkupText.IsText(text, Markup.Jsx));
}
