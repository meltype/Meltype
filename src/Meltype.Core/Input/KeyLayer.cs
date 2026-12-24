// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

// キーの位置から打鍵を置き換える (配列) だけを受け持つ。英字の列をかなに読むローマ字の表 (標準・AZIK・romaji.txt) は KeyReader が受け持ち、ここでは扱わない。
// 英語の自動判定がローマ字の表と同じ英字の列を読むので、ローマ字の表を判定より前のこの層に移すと、判定が打った英字を読めなくなる。

using System.Collections.Frozen;

namespace Meltype.Input;

/// <summary>キーの配列。設定 (<see cref="RomajiLayout"/>) から作る。</summary>
internal abstract record KeyLayout
{
    private KeyLayout() { }

    /// <summary>打鍵をそのまま使う (QWERTY のローマ字入力)。</summary>
    public sealed record None : KeyLayout;

    /// <summary>キーの位置 (<see cref="PhysicalKey.JisPosition"/> の仮想キーコード) を、そのキーの代わりに打つ英字の列にする。</summary>
    public sealed record Table(FrozenDictionary<int, string> Keys) : KeyLayout;

    private static readonly KeyLayout NoneLayout = new None();
    private static readonly KeyLayout SkyLayoutTable = new Table(SkyLayout.Keys);

    public static KeyLayout Of(RomajiLayout layout) => layout switch
    {
        RomajiLayout.Qwerty => NoneLayout,
        RomajiLayout.Sky => SkyLayoutTable,
        _ => throw new InvalidOperationException($"不明な RomajiLayout: {layout}"),
    };
}

internal static class KeyLayer
{
    /// <summary>
    /// 押したキーの代わりに打つ英字の列。そのキーをそのまま使うなら null。
    /// plain は Shift・Ctrl・Alt・Command を押していないか (押していれば配列で置き換えない)。
    /// </summary>
    public static string? Step(KeyLayout layout, int vk, PhysicalKey? physical, bool plain) => layout switch
    {
        KeyLayout.None => null,
        KeyLayout.Table table => plain ? table.Keys.GetValueOrDefault(Position(vk, physical)) : null,
        _ => throw new InvalidOperationException(),
    };

    /// <summary>
    /// キーの位置。物理キーが分からないフロント (端末・Android) と文字の無いキーは、仮想キーコードの位置のキーとみなす
    /// (Vk を文字から決めたなら、QWERTY のキーボードでその文字を打つキー)。
    /// </summary>
    private static int Position(int vk, PhysicalKey? physical) => physical?.JisPosition() ?? vk;
}
