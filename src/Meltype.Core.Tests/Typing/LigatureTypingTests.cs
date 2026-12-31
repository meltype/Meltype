// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Config;
using Meltype.Input;
using static Meltype.DevTools.TypingHarness;

namespace Meltype.Tests.Typing;

/// <summary>設定「記号の合成」(<see cref="Settings.Ligatures"/>) を打鍵で確かめる。</summary>
public static class LigatureTypingTests
{
    private static string Commit(LigatureStyle style, string typed, bool live = true, string before = "")
    {
        var k = new Keyboard(live: live) { Ligatures = style };
        k.Host.PrecedingText = before;
        k.Type(typed + "\n");
        return k.Host.Document;
    }

    [Theory]
    [InlineData(LigatureStyle.Math, "sore<<", "それ≪")]
    [InlineData(LigatureStyle.Math, "sore>=", "それ≥")]
    [InlineData(LigatureStyle.Math, "sore~=kore", "それ≈これ")]
    [InlineData(LigatureStyle.Math, "sore||", "それ‖")]
    [InlineData(LigatureStyle.Math, "AB//CD", "AB∥CD")]
    [InlineData(LigatureStyle.Math, "tyokusenn//tyokusenn", "ちょくせん∥ちょくせん")]
    [InlineData(LigatureStyle.Math, "x/<y", "x≮y")]
    [InlineData(LigatureStyle.Math, "x/>y", "x≯y")]
    [InlineData(LigatureStyle.Math, "sore...", "それ…")]
    [InlineData(LigatureStyle.Math, "sore///", "それ⋯")]
    [InlineData(LigatureStyle.Math, "[[sore]]", "⟦それ⟧")]
    [InlineData(LigatureStyle.Japanese, "<<sore>>", "《それ》")]
    [InlineData(LigatureStyle.Japanese, "sore<=", "それ≦")]
    [InlineData(LigatureStyle.Japanese, "sore~=kore", "それ≒これ")]
    [InlineData(LigatureStyle.Japanese, "[[sore]]", "【それ】")]
    [InlineData(LigatureStyle.Japanese, "sore--", "それ――")]
    [InlineData(LigatureStyle.Japanese, "sore--sore", "それ――それ")]
    [InlineData(LigatureStyle.Japanese, "--", "――")]
    [InlineData(LigatureStyle.Japanese, "sore...", "それ…")]
    [InlineData(LigatureStyle.Japanese, "sore......", "それ……")]
    [InlineData(LigatureStyle.Japanese, "sore///", "それ…")]
    [InlineData(LigatureStyle.Western, "<<bonjour>>", "«bonjour»")]
    [InlineData(LigatureStyle.Western, "wow--great", "wow–great")]
    [InlineData(LigatureStyle.Western, "wow---great", "wow—great")]
    [InlineData(LigatureStyle.Western, "x~=y", "x≈y")]
    [InlineData(LigatureStyle.Western, "3--5", "3–5")]
    [InlineData(LigatureStyle.Western, "---", "—")]
    [InlineData(LigatureStyle.Western, "wow...", "wow…")]
    [InlineData(LigatureStyle.Japanese, "github///", "GitHub…")]
    public static void Ligatures_FollowTheStyle(LigatureStyle style, string typed, string expected) => Assert.Equal(expected, Commit(style, typed));

    [Fact]
    public static void Ellipsis_InAnEnglishSentence() => Assert.Equal("GitHub…", Commit(LigatureStyle.Western, "github...", before: "I like "));

    [Theory]
    // 余りの出る記号の並びは、別の記号として打っている
    [InlineData(LigatureStyle.Math, "sore>>=", "それ＞＞＝")]
    [InlineData(LigatureStyle.Japanese, "sore<<<", "それ＜＜＜")]
    // 1 つの - は長音
    [InlineData(LigatureStyle.Japanese, "sa-ba-", "さーばー")]
    [InlineData(LigatureStyle.Western, "sugo--i", "すごーーい")]
    // 保護区間
    [InlineData(LigatureStyle.Japanese, "file:///", "file:///")]
    [InlineData(LigatureStyle.Western, "https://example.com/a--b", "https://example.com/a--b")]
    [InlineData(LigatureStyle.Math, "https://example.com", "https://example.com")]
    // 平行は数学だけ
    [InlineData(LigatureStyle.Japanese, "AB//CD", "AB//CD")]
    // 記号 1 つは「記号の形」
    [InlineData(LigatureStyle.Japanese, "[sore]", "「それ」")]
    public static void OtherSymbols_AreUnchanged(LigatureStyle style, string typed, string expected) => Assert.Equal(expected, Commit(style, typed));

    [Theory]
    [InlineData("sore<<", "それ＜＜")]
    [InlineData("sore///", "それ///")]
    [InlineData("sore...", "それ...")]
    [InlineData("[[sore]]", "[[それ]]")]
    [InlineData("sugo--i", "すごーーい")]
    [InlineData("---", "---")]
    [InlineData("wow--great", "wow--great")]
    public static void Off_KeepsTheTypedSymbols(string typed, string expected)
    {
        Assert.Equal(LigatureStyle.Off, new Settings().Ligatures);
        Assert.Equal(expected, Commit(LigatureStyle.Off, typed));
    }

    // ライブ変換が OFF なら、変換するまで別の文字にしない (#3606)
    [Theory]
    [InlineData("sore<<", "それ＜＜", "それ《")]
    [InlineData("sore///", "それ///", "それ…")]
    [InlineData("<<", "＜＜", "《")]
    public static void WithoutLiveConversion_SpaceMakesTheLigature(string typed, string shown, string converted)
    {
        var k = new Keyboard { Ligatures = LigatureStyle.Japanese };
        k.Type(typed);
        Assert.Equal(shown, k.Showing);
        k.Type(" \n");
        Assert.Equal(converted, k.Host.Document);
    }

    [Fact]
    public static void EveryForm_IsACandidate()
    {
        foreach (var style in Enum.GetValues<LigatureStyle>())
        {
            foreach (var row in SymbolLigature.All)
            {
                // 入力欄の先頭の /// は、/command と同じくアプリに渡す (#193)
                var k = new Keyboard { Ligatures = style, SigilWords = false };
                k.Type(row.Typed);
                // 「しない」の _|_ は、_ の入った語 (a_b) と同じく Space で打ったまま確定するので、Shift+Space で変換する
                var shift = style == LigatureStyle.Off && row.Typed.Contains('_');
                if (shift) k.Key(VirtualKeys.LShift);
                k.Press(VirtualKeys.Space);
                if (shift) k.Key(VirtualKeys.LShift, up: true);
                var candidates = k.Host.View!.Candidates;
                foreach (var form in new[] { row.Math, row.Japanese, row.Western, row.Typed }.OfType<string>())
                    Assert.True(candidates.Contains(form), $"{style} の {row.Typed} の候補に {form} が無い: {string.Join(" ", candidates)}");
            }
        }
    }

    // どの設定でも同じ字にする記号
    [Theory]
    [InlineData("sore->kore", "それ→これ")]
    [InlineData("sore<-kore", "それ←これ")]
    [InlineData("sore<->kore", "それ↔これ")]
    [InlineData("sore=>kore", "それ⇒これ")]
    [InlineData("sore<=>kore", "それ⇔これ")]
    [InlineData("sore/=kore", "それ≠これ")]
    [InlineData("sore:=kore", "それ≔これ")]
    [InlineData("P/\\Q", "P∧Q")]
    [InlineData("P\\/Q", "P∨Q")]
    [InlineData("a_|_b", "a⊥b")]
    [InlineData("x->y", "x→y")]
    [InlineData("x/=y", "x≠y")]
    [InlineData("5+-2", "5±2")]
    [InlineData("5-+2", "5∓2")]
    [InlineData("/=", "≠")]
    [InlineData("x~/=y", "x≉y")]
    [InlineData("x</=y", "x≰y")]
    [InlineData("x>/=y", "x≱y")]
    [InlineData("x-/>y", "x↛y")]
    [InlineData("x</-y", "x↚y")]
    [InlineData("x</->y", "x↮y")]
    [InlineData("P=/>Q", "P⇏Q")]
    [InlineData("P</=>Q", "P⇎Q")]
    // ほかの記号と続けて打つ
    [InlineData("x=+-1", "x=±1")]
    [InlineData("|x|->0", "|x|→0")]
    [InlineData("sore->/", "それ→/")]
    // かなの後ろの 1 つ目の - は、残りが矢印なら長音
    [InlineData("sa-ba-->", "さーばー→")]
    [InlineData("sa-ba-=>", "さーばー⇒")]
    public static void CommonLigatures_AreTheSameInEveryStyle(string typed, string expected)
    {
        foreach (var style in new[] { LigatureStyle.Math, LigatureStyle.Japanese, LigatureStyle.Western }) Assert.Equal(expected, Commit(style, typed));
    }

    // 同じ文章で別の意味で打つ並びは、「しない」と同じ字にする
    [Theory]
    [InlineData("x<-1")]
    [InlineData("sore<-1")]
    [InlineData("|x|=3")]
    [InlineData("|x|-1")]
    [InlineData("x!=y")]
    [InlineData("sore======")]
    [InlineData("<b></b>")]
    [InlineData("foo_bar")]
    [InlineData("https://example.com/a->b")]
    public static void SymbolsWithAnotherMeaning_StayTheSame(string typed)
    {
        foreach (var style in new[] { LigatureStyle.Math, LigatureStyle.Japanese, LigatureStyle.Western }) Assert.Equal(Commit(LigatureStyle.Off, typed), Commit(style, typed));
    }

    // 「しない」で /// を … にしたい人は、→ で /// の文節を選んで候補から選ぶ
    [Theory]
    [InlineData("sorede///")]
    [InlineData("kareha///")]
    public static void Off_EllipsisIsACandidateOfTheSlashes(string typed)
    {
        var k = new Keyboard();
        k.Type(typed + " ");
        k.Press(VirtualKeys.Right);
        var candidates = k.Host.View!.Candidates;
        Assert.Contains("///", candidates);
        k.SelectCandidate(candidates.ToList().IndexOf("…"));
        k.Type("\n");
        Assert.EndsWith("…", k.Host.Document);
    }

    // 空の入力欄で打ち始めた / は ・ にするが、続けて打った / は打ったまま
    [Theory]
    [InlineData("/", "・")]
    [InlineData("//", "//")]
    [InlineData("///", "///")]
    [InlineData("///sore", "///それ")]
    public static void Off_SlashesAtTheStartOfTheField(string typed, string expected)
    {
        foreach (var live in new[] { true, false }) Assert.Equal(expected, Commit(LigatureStyle.Off, typed, live));
    }

    // 「記号の形」で / を ・ にした人は、/// で中点を並べられる
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public static void Off_SlashesAreMiddleDots_WhenChosen(bool live)
    {
        var k = new Keyboard(live: live) { Symbols = { ["/"] = "・" } };
        k.Type("sore///\n");
        Assert.Equal("それ・・・", k.Host.Document);
    }

    // 候補の横に名前 (名前の無い字は文字コード)、選んでいる候補には使う場面を出す
    [Fact]
    public static void Candidates_ShowTheirNames_AndTheSelectedOneItsUse()
    {
        var k = new Keyboard { Ligatures = LigatureStyle.Math };
        k.Type("... ");
        var view = k.Host.View!;
        string? Note(string candidate) => view.Notes![view.Candidates.ToList().IndexOf(candidate)].Text;
        Assert.Equal("三点リーダー", Note("…"));
        Assert.Equal("U+3002", Note("。。。"));
        Assert.Equal("半角", Note("..."));
        Assert.Equal(SymbolName.Of("…")!.Description + "\n\\ldots と打って Shift+Space でも変換できます", view.Meaning);
    }

    [Fact]
    public static void OtherCandidates_HaveNoSymbolName()
    {
        var k = new Keyboard { Ligatures = LigatureStyle.Math };
        k.Type("hashi ");
        Assert.DoesNotContain(k.Host.View!.Notes ?? [], note => note.Text?.StartsWith("U+", StringComparison.Ordinal) == true);
    }

    // 表に字を足して名前を足し忘れると、候補に名前と説明が出ない
    [Fact]
    public static void EveryForm_HasAName()
    {
        foreach (var form in SymbolLigature.All.SelectMany(row => new[] { row.Math, row.Japanese, row.Western }).OfType<string>())
            Assert.NotNull(SymbolName.Of(form));
    }
}
