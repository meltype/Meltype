// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion;
using Meltype.Notation;

namespace Meltype.Tests;

/// <summary>
/// 英語の区間の表記 (<see cref="TypedEnglish"/>) を直すかが、隣の区間とキャレットの前後の文字で決まること。
/// 直すのは、隣が ASCII の英数字でつながっていない語だけ (github.com・src/github は直さない)。
/// </summary>
public static class TypedEnglishTests
{
    private static readonly TypedEnglishContext Context = new(
        word => word == "github" ? "GitHub" : null,
        _ => false,
        Preceding: () => null,
        Following: () => null);

    private static TypedEnglishContext Around(string? preceding = null, string? following = null) =>
        Context with { Preceding = () => preceding, Following = () => following };

    private static string Apply(params TextSpan[] spans) =>
        string.Concat(TypedEnglish.Apply(spans, Context).Select(s => s.Text));

    [Fact]
    public static void Alone_IsRecased()
    {
        Assert.Equal("GitHub", TypedEnglish.Word("github", Context));
        // キャレットの前がかな・記号なら、語はつながらない
        Assert.Equal("GitHub", TypedEnglish.Word("github", Around(preceding: "の")));
        Assert.Equal("GitHub", TypedEnglish.Word("github", Around(preceding: "(")));
        Assert.Equal("GitHub", TypedEnglish.Word("github", Around(following: "の")));
        Assert.Equal("GitHub", TypedEnglish.Word("github", Around(following: "!")));
    }

    [Fact]
    public static void AdjacentAsciiLetters_StayAsTyped()
    {
        // ドメイン・パス・識別子の一部 (github.com・src/github) は表記を変えない
        Assert.Equal("github", TypedEnglish.Word("github", Around(following: "com")));
        Assert.Equal("github", TypedEnglish.Word("github", Around(preceding: "src")));
        Assert.Equal("github", TypedEnglish.Word("github", Around(preceding: "src/")));
    }

    [Fact]
    public static void PunctuationThenAscii_StaysAsTyped()
    {
        // 記号の先の英字まで見る (github.com の . の先の c)
        Assert.Equal("github", TypedEnglish.Word("github", Around(following: ".com")));
        Assert.Equal("github", TypedEnglish.Word("github", Around(preceding: "src.")));
        // 記号だけで終わるなら、語はつながらない
        Assert.Equal("GitHub", TypedEnglish.Word("github", Around(following: ".")));
        Assert.Equal("GitHub", TypedEnglish.Word("github", Around(preceding: "#")));
    }

    [Fact]
    public static void NeighbouringSpan_Decides()
    {
        // 日本語の区間の英字は、かなで見せるので ASCII 以外として扱う (githubno → GitHubの)。数字は数字のまま見せる
        Assert.Equal("GitHubの", Apply(new TextSpan(SpanKind.English, "github"), new TextSpan(SpanKind.Japanese, "の")));
        Assert.Equal("GitHuba", Apply(new TextSpan(SpanKind.English, "github"), new TextSpan(SpanKind.Japanese, "a")));
        Assert.Equal("github1", Apply(new TextSpan(SpanKind.English, "github"), new TextSpan(SpanKind.Japanese, "1")));
        // 英語の区間が続くなら、1 語の一部
        Assert.Equal("githubcom", Apply(new TextSpan(SpanKind.English, "github"), new TextSpan(SpanKind.English, "com")));
    }

    [Fact]
    public static void ApplyInPlace_SeesTheTextBeforeTheChange()
    {
        // 直す前の文字で、隣の区間とつながるか決める (直した GitHub の文字で決め直さない)
        var spans = new[] { new TextSpan(SpanKind.English, "github"), new TextSpan(SpanKind.English, "github") };

        var applied = TypedEnglish.ApplyInPlace(spans, Context);

        Assert.Equal(["github", "github"], applied.Select(s => s.Text));
        Assert.Same(spans, applied);
    }
}
