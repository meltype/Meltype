// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion;
using Meltype.Notation;

namespace Meltype.Tests;

/// <summary>固有名詞の表記 (<see cref="ProperNounCase"/>) の表。</summary>
public static class ProperNounCaseTests
{
    private static readonly TypedEnglishContext Context = new(
        word => word switch
        {
            "github" => "GitHub",
            "iphone" => "iPhone",
            "google" => "Google",
            "nec" => "NEC",
            "php" => "PHP",
            "pr" => "PR",
            "arm64" => "ARM64",
            "apple" => "Apple",
            "typescript" => "TypeScript",
            "mine" => "mine",
            _ => null,
        },
        word => word is "apple" or "typescript");

    private static TextSpan E(string text) => new(SpanKind.English, text);

    private static TextSpan J(string text) => new(SpanKind.Japanese, text);

    private static TextSpan P(string text) => new(SpanKind.Protected, text);

    private static string Recase(TextSpan[] clauses, TypedEnglishContext context) => string.Join(" ", TypedEnglish.Apply(clauses, context).Select(r => r.Text));

    [Fact]
    public static void ProperNouns_AreRecasedOnlyInEnglishSpans()
    {
        foreach (var (clauses, expected) in new (TextSpan[], string[])[]
                 {
                     ([E("github")], ["GitHub"]),
                     ([E("google")], ["Google"]),
                     ([E("nec")], ["NEC"]),
                     ([E("hello")], ["hello"]),
                     ([E("IPHONE")], ["IPHONE"]), // 自分で大文字を混ぜて打った語
                     ([E("Iphone")], ["Iphone"]),
                     ([E("iphone's")], ["iPhone's"]),
                     ([E("mine")], ["mine"]), // ユーザーの propernouns.txt に小文字で書いた語
                     ([J("github"), P("github")], ["github", "github"]),
                     ([J("kyouha"), E("github"), J("ni")], ["kyouha", "GitHub", "ni"]),
                     ([E("apple")], ["apple"]), // 普通の英単語の綴り
                     ([E("typescript")], ["TypeScript"]), // 普通の英単語の綴りでも、表記が語の途中に大文字を含む
                 })
        {
            Assert.Equal(string.Join(" ", expected), Recase(clauses, Context));
        }
    }

    [Fact]
    public static void ProperNouns_AreRecasedOnlyWhenBothNeighborsSeparateTheWord()
    {
        // (区間の並び, キャレットの前の確定済みの文字, キャレットの後ろの確定済みの文字, 直すか)
        foreach (var (clauses, preceding, following, recased) in new (TextSpan[], string?, string?, bool)[]
                 {
                     ([E("github"), E(" "), J("no")], null, null, true),
                     ([E("github"), J("no")], null, null, true), // 日本語の区間の英字はかなで見せる
                     ([E("github"), E(".")], null, null, true), // 文末
                     ([E("github"), E("...")], null, null, true),
                     ([E("..."), E("github")], null, null, true),
                     ([E("github"), E(",")], null, "です", true),
                     ([E("("), E("github"), E(")")], null, null, true),
                     ([E("#"), E("github")], null, null, true),
                     ([E("-"), E("github")], null, null, true),
                     ([E("github"), E(" - ")], null, "説明", true),
                     ([E("github")], "今日は", "について", true),
                     ([E("github"), E(".")], "I use ", null, true),
                     ([E("github"), E("."), E("com")], null, null, false),
                     ([E("github"), E("."), J("io")], null, null, true), // 日本語の区間の英字は記号の先でも ASCII 以外 (github.io を判定し誤った入力)
                     ([J("nanto"), E("!"), E("google")], null, null, true),
                     ([J("1"), E("github")], null, null, false), // 日本語の区間の数字は数字のまま見せる (1stkara)
                     ([E("google"), E("."), E("github")], null, null, false),
                     ([E("src"), E("/"), E("github")], null, null, false),
                     ([E("github")], "src/", null, false),
                     ([E("github")], "GitHub", null, false),
                     ([E("github")], null, ".com", false),
                     ([E("github"), E("-"), E("actions")], null, null, false),
                     ([E("github"), E("_"), E("token")], null, null, false),
                     ([E("/usr/bin/"), E("php")], null, null, false),
                     ([E("pr"), E("-"), E("template")], null, null, false),
                     ([E("google"), E("IME")], null, null, false),
                     ([E("x64"), E(","), E("arm64")], null, null, false),
                     ([E("name"), E("="), E("github")], null, null, false),
                     ([E("github"), E(":"), E("repo")], null, null, false),
                     ([E("github"), E(","), E("foo")], null, null, false),
                     ([P("1"), E("github")], null, null, false),
                 })
        {
            var context = Context with { Preceding = () => preceding, Following = () => following };
            var expected = string.Join(" ", clauses.Select(c => recased && c.Kind == SpanKind.English && Context.Canonical(c.Text) is { } canonical ? canonical : c.Text));
            Assert.Equal(expected, Recase(clauses, context), $"{preceding}|{string.Concat(clauses.Select(c => c.Text))}|{following}");
        }
    }

    [Fact]
    public static void ProperNouns_AreNotRecasedWhereQuoted()
    {
        // Quoted には、同じ入力の中で語より前に打った文字を渡す
        var context = Context with { Quoted = typed => typed.EndsWith('"') };
        Assert.Equal("\" iphone", Recase([E("\""), E("iphone")], context));
        Assert.Equal("iPhone", Recase([E("iphone")], context));
    }

    [Fact]
    public static void Word_IsRecasedLikeASpan()
    {
        Assert.Equal("GitHub", TypedEnglish.Word("github", Context));
        Assert.Equal("hello", TypedEnglish.Word("hello", Context));
        Assert.Equal("apple", TypedEnglish.Word("apple", Context));
        Assert.Equal("github", TypedEnglish.Word("github", Context with { Preceding = () => "src/" }), "1 語もキャレットの前後の文字を見る");
    }
}
