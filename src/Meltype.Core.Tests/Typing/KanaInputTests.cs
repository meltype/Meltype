// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Config;
using Meltype.Ime;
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
    public static void Jis_BackspaceDeletesTheLastSound()
    {
        // BackSpace は最後の音を消す。半濁点を付けた音 (F [ = ぱ) は 1 音で消し、付かない ゛ (E @ = い゛) は ゛ だけを消す
        var k = new Keyboard { Layout = InputLayout.Jis };
        k.Type("tf[");
        Assert.Equal("かぱ", k.Showing);
        k.Press(VirtualKeys.Back);
        Assert.Equal("か", k.Showing);
        var j = new Keyboard { Layout = InputLayout.Jis };
        j.Type("e@");
        Assert.Equal("い゛", j.Showing);
        j.Press(VirtualKeys.Back);
        Assert.Equal("い", j.Showing);
    }

    [Fact]
    public static void Jis_SoundMarkJoinsTheSoundLeftByBackspace()
    {
        // ゛ は変換ボックスに今ある最後の音に付ける (T U = かな、BackSpace、@ = が)
        var k = new Keyboard { Layout = InputLayout.Jis };
        k.Type("tu");
        k.Press(VirtualKeys.Back);
        k.Type("@");
        Assert.Equal("が", k.Showing);
    }

    [Theory]
    [InlineData("@", "゛")]
    [InlineData("3@", "あ゛")]
    public static void Jis_SoundMarkWithoutSoundToJoinIsAdded(string keys, string shown)
    {
        // 打ち始めの ゛ と、付かない音 (3 = あ) の後の ゛ は、そのまま足す
        var k = new Keyboard { Layout = InputLayout.Jis };
        k.Type(keys);
        Assert.Equal(shown, k.Showing);
    }

    [Fact]
    public static void Jis_SoundMarkDuringConversionCommitsFirst()
    {
        // 変換中の ゛ は、変換を確定してから足す (T = か、Space で変換、@)
        var k = new Keyboard { Layout = InputLayout.Jis };
        k.Type("t ");
        var converted = k.Showing;
        k.Type("@");
        Assert.Equal(converted, k.Host.Document);
        Assert.Equal("゛", k.Showing);
    }

    [Fact]
    public static void Nicola_PendingKeyComesOutWhenSwitchingToAlphanumeric()
    {
        // F を保留したまま英数キーを押すと、保留していた け を入れてから確定して英数にする
        var k = new Keyboard { Layout = InputLayout.Nicola };
        k.Type("j");
        k.Key('F');
        k.Key(VirtualKeys.OemAttn);
        Assert.Equal("とけ", k.Host.Document);
        Assert.True(k.Direct);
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

    [Theory]
    // 50ms 差で押した F と無変換は、届くのが 200ms 空いても同時打鍵 (ゅ)。200ms 差なら、続けて届いても別々の打鍵 (け)
    [InlineData(50, 200, "ゅ")]
    [InlineData(200, 0, "け")]
    public static void Nicola_ChordIsDecidedByWhenKeysWerePressed(int pressedApartMs, int arrivedApartMs, string shown)
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var session = new TestSession(() => new Settings { InputLayout = InputLayout.Nicola }, time: time);
        session.Send(new ImeEvent.KeyPressed(new ImeKey { Vk = 'F', Ch = 'f', PressedMs = 1000 }));
        time.Advance(TimeSpan.FromMilliseconds(arrivedApartMs));
        var result = session.Send(new ImeEvent.KeyPressed(new ImeKey { Vk = VirtualKeys.NonConvert, PressedMs = 1000 + pressedApartMs }));
        Assert.Equal(shown, result.View?.Text);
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
