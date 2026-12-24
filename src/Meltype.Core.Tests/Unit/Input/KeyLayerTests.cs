// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Input;

namespace Meltype.Tests;

/// <summary>キー入力層: キーの位置から、打鍵を置き換える英字を引く。</summary>
public static class KeyLayerTests
{
    private static readonly KeyLayout Sky = KeyLayout.Of(RomajiLayout.Sky);

    [Fact]
    public static void Qwerty_KeepsEveryKey()
    {
        var qwerty = KeyLayout.Of(RomajiLayout.Qwerty);
        Assert.Null(KeyLayer.Step(qwerty, 'U', physical: null, plain: true));
        Assert.Null(KeyLayer.Step(qwerty, 'U', new PhysicalKey.Evdev(22), plain: true));
    }

    [Fact]
    public static void Sky_ReplacesKeyWithLetters()
    {
        // U のキーは二重母音 ai、K のキーは o、Q のキーは読点
        Assert.Equal("ai", KeyLayer.Step(Sky, 'U', physical: null, plain: true));
        Assert.Equal("o", KeyLayer.Step(Sky, 'K', physical: null, plain: true));
        Assert.Equal(",", KeyLayer.Step(Sky, 'Q', physical: null, plain: true));
    }

    [Fact]
    public static void Sky_ReadsPhysicalKeyPosition()
    {
        // Dvorak で J の位置のキー (evdev 36) は H を打つ。配列は打った文字でなくキーの位置で引く
        Assert.Equal("a", KeyLayer.Step(Sky, 'H', new PhysicalKey.Evdev(36), plain: true));
        Assert.Equal("a", KeyLayer.Step(Sky, 'H', new PhysicalKey.Mac(0x26), plain: true));
        Assert.Equal("a", KeyLayer.Step(Sky, 'H', new PhysicalKey.Windows(0x24, Extended: false), plain: true));
    }

    [Fact]
    public static void Sky_KeepsShiftedAndNonLayoutKeys()
    {
        // Shift・Ctrl などと押したキーと、配列に無いキー (数字・Enter) はそのまま
        Assert.Null(KeyLayer.Step(Sky, 'U', physical: null, plain: false));
        Assert.Null(KeyLayer.Step(Sky, '1', physical: null, plain: true));
        Assert.Null(KeyLayer.Step(Sky, VirtualKeys.Return, physical: null, plain: true));
    }
}
