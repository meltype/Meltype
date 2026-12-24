// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Input;
using static Meltype.DevTools.TypingHarness;

namespace Meltype.Tests;

/// <summary>かなの配列で打つ。かなは読みとして入り、英語の自動判定はしない。</summary>
public static class KanaInputTests
{
    [Fact]
    public static void Jis_KanaKeysNeverTurnEnglish()
    {
        // G O O G L E のキーは き ら ら き り い。打ったキーの英字が英単語でも英語にしない
        var k = new Keyboard { Layout = InputLayout.Jis };
        k.Type("google");
        Assert.Equal("きららきりい", k.Showing);
        k.Type("\n");
        Assert.Equal("きららきりい", k.Host.Document);
    }

    [Fact]
    public static void Jis_KeysWithoutAsciiStartInput()
    {
        // JIS 配列の Shift+0 は ASCII の文字を出さないが、打ち始めでも を を入れる (フロントは配列のキーを位置で受け取る: ImeCapture.LayoutKeys)
        var k = new Keyboard { Layout = InputLayout.Jis };
        k.TypeKeys((0x30, true));
        Assert.Equal("を", k.Showing);
    }

    [Fact]
    public static void Jis_SoundMarksJoinThePreviousSound()
    {
        // ゛ (@) と ゜ ([) は直前の音に付ける (T U T @ = かなが、F [ = ぱ)。BackSpace は付けた音ごと消す
        var k = new Keyboard { Layout = InputLayout.Jis };
        k.Type("tut@");
        Assert.Equal("かなが", k.Showing);
        k.Press(VirtualKeys.Back);
        Assert.Equal("かな", k.Showing);
        k.Type("f[");
        Assert.Equal("かなぱ", k.Showing);
    }

    [Fact]
    public static void Nicola_ChordWithThumbKey()
    {
        // F だけは け、F と左親指 (無変換) を重ねて押すと ゅ、右親指 (変換) は げ
        var k = new Keyboard { Layout = InputLayout.Nicola };
        k.Type("f");
        Assert.Equal("け", k.Showing);
        k.Key('F');
        k.Key(VirtualKeys.NonConvert);
        k.Key('F', up: true);
        k.Key(VirtualKeys.NonConvert, up: true);
        Assert.Equal("けゅ", k.Showing);
        k.Key(VirtualKeys.Convert);
        k.Key('F');
        k.Key('F', up: true);
        k.Key(VirtualKeys.Convert, up: true);
        Assert.Equal("けゅげ", k.Showing);
    }

    [Fact]
    public static void Nicola_ThumbKeyTappedAloneKeepsItsRole()
    {
        // 文字に使わずに離した左親指は、無変換キーの働きをする (入力中なら確定して英数にする)
        var k = new Keyboard { Layout = InputLayout.Nicola };
        k.Type("fj");
        Assert.Equal("けと", k.Showing);
        k.Press(VirtualKeys.NonConvert);
        Assert.Equal("けと", k.Host.Document);
        Assert.True(k.Direct);
    }
}
