// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Input;
using Meltype.Learning;
using static Meltype.DevTools.TypingHarness;

namespace Meltype.Tests;

/// <summary>英語の短縮語 (idk) をひらいた形 (I don't know) にする候補と、設定「英語の短縮語を自動でひらく」。</summary>
public static class EnglishAbbreviationTests
{
    private static string Committed(string typed, bool expand, bool live = true)
    {
        var k = new Keyboard(live: live) { ExpandEnglishAbbreviations = expand };
        k.Type(typed);
        return k.Host.Document;
    }

    [Theory]
    [InlineData("rly", "really")]
    [InlineData("pls", "please")]
    [InlineData("plz", "please")]
    [InlineData("idk", "I don't know")]
    [InlineData("sup", "What's up")]
    [InlineData("Pls", "Please")]
    [InlineData("IDK", "I don't know")]
    public static void ExpandedForm_IsTheSecondCandidate(string typed, string expected)
    {
        var k = new Keyboard();
        k.Type(typed);
        k.Press(VirtualKeys.Convert);
        Assert.Equal(typed, k.Host.View!.Candidates[0]);
        Assert.Equal(expected, k.Host.View!.Candidates[1]);
    }

    [Theory]
    [InlineData("imo", "in my opinion", "いも")]
    [InlineData("tho", "though", "てょ")]
    public static void WordAlsoReadAsRomaji_OffersTheExpandedFormAfterTheKana(string typed, string expected, string kana)
    {
        var k = new Keyboard();
        k.Type(typed);
        k.Press(VirtualKeys.Convert);
        var candidates = k.Host.View!.Candidates.ToList();
        Assert.Contains(expected, candidates);
        Assert.True(candidates.IndexOf(kana) >= 0 && candidates.IndexOf(kana) < candidates.IndexOf(expected), string.Join(" ", candidates));
    }

    [Fact]
    public static void ChosenExpandedForm_IsNotLearned()
    {
        var history = new ConversionHistory(null);
        foreach (var typed in new[] { "idk", "imo" })
        {
            var expected = typed == "idk" ? "I don't know" : "in my opinion";
            var k = new Keyboard(history: history);
            k.Type(typed);
            k.Press(VirtualKeys.Convert);
            var first = k.Host.View!.Candidates[0];
            for (var i = k.Host.View!.Candidates.ToList().IndexOf(expected); i > 0; i--) k.Press(VirtualKeys.Down);
            k.Type("\n");
            Assert.Equal(expected, k.Host.Document);

            var again = new Keyboard(history: history);
            again.Type(typed);
            again.Press(VirtualKeys.Convert);
            Assert.Equal(first, again.Host.View!.Candidates[0]);
        }
    }

    [Fact]
    public static void Typed_IsExpandedOnlyWhenEnabled()
    {
        foreach (var live in new[] { true, false })
        {
            Assert.Equal("idk", Committed("idk\n", expand: false, live));
            Assert.Equal("I don't know", Committed("idk\n", expand: true, live));
        }
        Assert.Equal("Please ", Committed("Pls ", expand: true));
        Assert.Equal("But I don't know", Committed("But idk\n", expand: true));
        Assert.Equal("(I don't know)", Committed("(idk)\n", expand: true));
        Assert.Equal("please!", Committed("pls!\n", expand: true));
        Assert.Equal("messageをおくる", Committed("msgwookuru\n", expand: true));
    }

    [Theory]
    [InlineData("IDK\n", "IDK")] // 大文字で書きたくて打った語
    [InlineData("imo\n", "いも")] // 日本語と判定した語
    [InlineData("support\n", "support")]
    [InlineData("pls.com\n", "pls.com")]
    [InlineData("\"pls\n", "\"pls")]
    [InlineData(";ty\n", ";ty")] // 定型文の読み
    [InlineData("--msg\n", "--msg")]
    [InlineData("msg=\n", "msg=")]
    [InlineData("msg()\n", "msg()")]
    [InlineData("#pls\n", "#pls")]
    [InlineData("github\n", "GitHub")]
    public static void OtherWords_AreNotExpanded_WhenEnabled(string typed, string expected) => Assert.Equal(expected, Committed(typed, expand: true));

    [Fact]
    public static void OriginalWord_CanBeChosen_WhenEnabled_AndIsNotLearned()
    {
        var history = new ConversionHistory(null);
        var k = new Keyboard(history: history) { ExpandEnglishAbbreviations = true };
        k.Type("idk");
        Assert.Equal("I don't know", k.Host.View!.Text);
        k.Press(VirtualKeys.Convert);
        Assert.Equal(["I don't know", "idk"], k.Host.View!.Candidates.Take(2));
        k.Press(VirtualKeys.Down);
        k.Type("\n");
        Assert.Equal("idk", k.Host.Document);

        var again = new Keyboard(history: history) { ExpandEnglishAbbreviations = true };
        again.Type("idk\n");
        Assert.Equal("I don't know", again.Host.Document);
    }
}
