// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Frozen;
using System.ComponentModel;

namespace Meltype.Input;

/// <summary>キーの配列 (設定「配列」)。ローマ字入力の配列 (QWERTY・SKY 配列) と、かなの配列。</summary>
public enum InputLayout
{
    [Description("ローマ字 (QWERTY)")] Qwerty,
    /// <summary>SKY 配列 (白鳥・小橋 1987 の基本配列。左手が子音、右手が母音・二重母音・撥音)。</summary>
    [Description("ローマ字 (SKY 配列)")] Sky,
    /// <summary>JIS かな配列 (キーボードの刻印どおり)。</summary>
    [Description("JIS かな")] Jis,
    /// <summary>月配列 (U9。D・K などの前置シフト)。</summary>
    [Description("月配列 (U9)")] Tsuki,
    /// <summary>月配列 2-263 式 (D・K の前置シフト)。</summary>
    [Description("月配列 (2-263)")] Tsuki2263,
    /// <summary>花配列 (D・K の前置シフト)。</summary>
    [Description("花配列")] Hana,
    /// <summary>NICOLA (親指シフト。無変換・変換が左右の親指キー)。</summary>
    [Description("NICOLA (親指シフト)")] Nicola,
    /// <summary>中指 NICOLA (NICOLA に加え、K + 左手のキーで左シフト、D + 右手のキーで右シフト)。</summary>
    [Description("中指NICOLA")] NakayubiNicola,
    /// <summary>TRON 配列 (親指シフト。無変換・変換が左右の親指キー)。</summary>
    [Description("TRON 配列")] Tron,
}

/// <summary>SKY 配列の表: JIS キーボードの位置のキーを、ローマ字の綴りにする。</summary>
internal static class SkyLayout
{
    // 二重母音・撥音のキーは、そのまま読めるローマ字にする (ん は nn。un + a が う + な にならないように)
    public static readonly FrozenDictionary<int, string> Keys = new Dictionary<int, string>()
    {
        [0x51] = ",", [0x57] = "w", [0x45] = "r", [0x52] = "m", [0x54] = "h",
        [0x59] = "uu", [0x55] = "ai", [0x49] = "ou", [0x4F] = ".", [0x50] = "ei",
        [0x41] = "n", [0x53] = "t", [0x44] = "s", [0x46] = "k", [0x47] = "y",
        [0x48] = "u", [0x4A] = "a", [0x4B] = "o", [0x4C] = "i", [0xBB] = "e",
        [0x5A] = "p", [0x58] = "d", [0x43] = "z", [0x56] = "g", [0x42] = "b",
        [0x4E] = "unn", [0x4D] = "ann", [0xBC] = "onn", [0xBE] = "inn", [0xBF] = "enn",
    }.ToFrozenDictionary();
}
