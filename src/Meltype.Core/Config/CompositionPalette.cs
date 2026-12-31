// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

namespace Meltype.Config;

/// <summary>
/// 変換ボックスの色のプリセット (#rrggbb)。Meltype キーボードの変換ボックスと Meltype IME の候補の一覧が、同じ 4 色から残りの色 (選んでいる行の地など) を作る。
/// Secondary は番号・案内などの小さい文字、Accent は枠・選んでいる候補の印と注記。
/// 文字にする色は、選んでいる行に Accent を重ねた地の上でも 4.5:1 を満たす値にする (CompositionPaletteTests)。
/// </summary>
public sealed record CompositionPalette(string Background, string Text, string Secondary, string Accent)
{
    /// <summary>theme の色。プリセットでない (ダーク・ライト・Windows の設定に合わせる) なら null で、色はそれぞれの描画の側が持つ。</summary>
    public static CompositionPalette? Of(CompositionTheme theme) => theme switch
    {
        CompositionTheme.Sky => new("#EAF6FD", "#3A3348", "#574E66", "#075985"),
        CompositionTheme.Sakura => new("#FFEFF5", "#3A3348", "#5F5570", "#982252"),
        CompositionTheme.Mint => new("#E6F6EF", "#2F3A38", "#4A5C56", "#0F5A42"),
        CompositionTheme.Lemon => new("#FFF6E0", "#40382C", "#665A45", "#7A4700"),
        CompositionTheme.NightSky => new("#1B2440", "#EAF0FF", "#A9B6D6", "#8FC7FF"),
        CompositionTheme.NightSakura => new("#33222B", "#F8EAF0", "#D0B3C0", "#FFA3C5"),
        CompositionTheme.Grape => new("#2B2340", "#F1EAFB", "#BDB0D3", "#CDB0FF"),
        _ => null,
    };
}
