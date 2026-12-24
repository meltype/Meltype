// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Input;

namespace Meltype.Tests;

/// <summary>キー入力層: キーの位置と押した・離した順・時刻から、打鍵を英字キーの列かかなに置き換える。</summary>
public static class KeyLayerTests
{
    private const int L = VirtualKeys.NonConvert, R = VirtualKeys.Convert;

    private static KeyFact.Press Down(int position, long time = 0, bool shift = false, bool plain = true, bool repeat = false) =>
        new(position, shift, plain, repeat, time);

    private static KeyFact.Release Up(int position) => new(position);

    /// <summary>出来事を順に入れた出力。かなはそのまま、英字キーは [a]、親指キーの単独押しは [vk]、押した・離したキーをそのまま使うなら ↓。</summary>
    private static string Run(InputLayout layout, params KeyFact[] facts)
    {
        var (state, output) = (KeyLayerState.Empty, new List<string>());
        foreach (var fact in facts)
        {
            (state, var strokes) = KeyLayer.Step(KeyLayout.Of(layout), state, fact);
            output.AddRange(strokes.Select(stroke => stroke switch
            {
                Stroke.Through => "↓",
                Stroke.Key { Ch: { } c } => $"[{c}]",
                Stroke.Key key => $"[{key.Vk:X}]",
                Stroke.Kana kana => kana.Text,
                _ => throw new InvalidOperationException(),
            }));
        }
        return string.Join(" ", output);
    }

    [Fact]
    public static void Qwerty_KeepsEveryKey()
    {
        Assert.Equal("↓ ↓", Run(InputLayout.Qwerty, Down('U'), Up('U')));
    }

    [Fact]
    public static void Sky_ReplacesKeyWithLetterKeys()
    {
        // U のキーは二重母音 ai、Q のキーは読点。Shift・Ctrl などと押したキーと、配列に無いキーはそのまま
        Assert.Equal("[a] [i] [,]", Run(InputLayout.Sky, Down('U'), Down('Q')));
        Assert.Equal("↓ ↓ ↓", Run(InputLayout.Sky, Down('U', shift: true), Down('U', plain: false), Down(VirtualKeys.Return)));
    }

    [Fact]
    public static void Position_ReadsPhysicalKey()
    {
        // Dvorak で J の位置のキーは H を打つ。配列は打った文字でなくキーの位置で引く。物理キーが分からなければ仮想キーコードの位置
        Assert.Equal('J', KeyLayer.Position('H', new PhysicalKey.Evdev(36)));
        Assert.Equal('J', KeyLayer.Position('H', new PhysicalKey.Mac(0x26)));
        Assert.Equal('J', KeyLayer.Position('H', new PhysicalKey.Windows(0x24, Extended: false)));
        Assert.Equal('H', KeyLayer.Position('H', null));
    }

    [Fact]
    public static void Jis_KanaByPositionAndShift()
    {
        // T = か、@ = ゛、Shift+E = ぃ。Ctrl などと押したキーと、配列に無いキーはそのまま
        Assert.Equal("か ゛ ぃ", Run(InputLayout.Jis, Down('T'), Down(0xC0), Down('E', shift: true)));
        Assert.Equal("↓ ↓", Run(InputLayout.Jis, Down('T', plain: false), Down(VirtualKeys.Return)));
    }

    [Fact]
    public static void Tsuki_PrefixShift()
    {
        // 月配列: J = う、D J = お (D は前置シフトのキーで、それだけでは何も入れない)
        Assert.Equal("う", Run(InputLayout.Tsuki, Down('J')));
        Assert.Equal("お", Run(InputLayout.Tsuki, Down('D'), Up('D'), Down('J')));
    }

    [Fact]
    public static void Nicola_CharacterKeyWaitsForThumb()
    {
        // 文字キーは保留し、離したら単打 (F = け)
        Assert.Equal("け", Run(InputLayout.Nicola, Down('F', 0), Up('F')));
        // 窓の中で親指キーを押したら同時打鍵 (L+F = ゅ、R+F = げ)。親指キーが後でも先でもよい
        Assert.Equal("ゅ", Run(InputLayout.Nicola, Down('F', 0), Down(L, 50), Up('F'), Up(L)));
        Assert.Equal("げ", Run(InputLayout.Nicola, Down(R, 0), Down('F', 50), Up('F'), Up(R)));
        // 窓を過ぎてから押した親指キーは、前の文字キーと組まない
        Assert.Equal("け", Run(InputLayout.Nicola, Down('F', 0), Down(L, 300), Up('F')));
        // 別の文字キーを押したら、保留していたキーは単打 (F J = け と)
        Assert.Equal("け と", Run(InputLayout.Nicola, Down('F', 0), Down('J', 30), Up('F'), Up('J')));
        // 押したままの親指キーは、続く文字キーをすべてシフトする (L + F J = ゅ ど)
        Assert.Equal("ゅ ど", Run(InputLayout.Nicola, Down(L, 0), Down('F', 500), Up('F'), Down('J', 900), Up('J'), Up(L)));
    }

    [Fact]
    public static void Nicola_ThumbTapIsConvertKey()
    {
        // 文字に使わずに離した親指キーは、変換・無変換のキーとして流す。文字に使った親指キーは何もしない
        Assert.Equal($"[{L:X}]", Run(InputLayout.Nicola, Down(L, 0), Up(L)));
        Assert.Equal($"[{R:X}]", Run(InputLayout.Nicola, Down(R, 0), Down(R, 500, repeat: true), Up(R)));
        Assert.Equal("ゅ", Run(InputLayout.Nicola, Down(L, 0), Down('F', 30), Up('F'), Up(L)));
    }

    [Fact]
    public static void Nicola_OtherKeysFlushThePendingKey()
    {
        // 配列に無いキー (Enter) は、保留していた文字を出してから流す。フォーカスが移ったら保留を出す
        Assert.Equal("け ↓", Run(InputLayout.Nicola, Down('F', 0), Down(VirtualKeys.Return, 30)));
        Assert.Equal("け ↓", Run(InputLayout.Nicola, Down('F', 0), new KeyFact.Flush()));
        // 長押しの繰り返しは、保留を出してから同じ文字を足す
        Assert.Equal("け け", Run(InputLayout.Nicola, Down('F', 0), Down('F', 500, repeat: true)));
    }

    [Fact]
    public static void NakayubiNicola_MiddleFingerShift()
    {
        // 中指NICOLA: D を押したまま窓の中で J を押すと右シフト (D+J = お)。窓を過ぎたら単打 (て と)
        Assert.Equal("お", Run(InputLayout.NakayubiNicola, Down('D', 0), Down('J', 30), Up('J'), Up('D')));
        Assert.Equal("て と", Run(InputLayout.NakayubiNicola, Down('D', 0), Up('D'), Down('J', 300), Up('J')));
    }
}
