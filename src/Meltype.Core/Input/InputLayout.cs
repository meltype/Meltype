// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.ComponentModel;

namespace Meltype.Input;

/// <summary>キーの配列 (設定「配列」)。ローマ字入力の配列 (QWERTY・SKY 配列) と、かなの配列。QWERTY 以外の表は dictionaries/special/input-layouts.txt。</summary>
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
