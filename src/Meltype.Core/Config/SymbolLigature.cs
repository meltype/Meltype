// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Immutable;
using System.ComponentModel;

namespace Meltype.Config;

/// <summary>設定「記号の合成」: 続けて打った記号を、どの分野の記号にするか。コード・Markdown を書く人は Off にする。</summary>
public enum LigatureStyle
{
    [Description("しない")] Off,
    [Description("数学")] Math,
    /// <summary>《》 や ―― を使う硬めの文章。長音を続ける書き方 (すごーーい) は想定しない。</summary>
    [Description("和文")] Japanese,
    [Description("欧文")] Western,
}

/// <summary>
/// 設定「記号の合成」(<see cref="Settings.Ligatures"/>) の表の 1 行。Typed は打った記号、ほかは設定ごとの字 (null はこの設定が関わらない)。
/// ... と /// は、4 つ以上続けて打っても 3 つごとに 1 字にする (<see cref="Repeats"/>)。
/// 記号 1 つの形は「記号の形」(<see cref="SymbolRow"/>) が決めるので、行にしない。
/// </summary>
public sealed record SymbolLigature(string Typed, string? Math, string? Japanese, string? Western)
{
    // 同じ文章で別の意味で打つ並びは入れない: |= |- |_ (|x|=3・|x|-1・|x|_2)、=== (区切り線)、!= (/= が ≠ の見た目どおり)
    public static readonly ImmutableArray<SymbolLigature> All =
    [
        Common("->", "→"),
        Common("<-", "←"),
        Common("<->", "↔"),
        Common("=>", "⇒"),
        Common("<=>", "⇔"),
        Common("/=", "≠"),
        Common(":=", "≔"),
        // 否定は、字形のとおり、元の記号の 1 つ目の字の後ろに / を挟む。≒ の否定は 1 字に無いので、和文でも ≉
        Common("-/>", "↛"),
        Common("</-", "↚"),
        Common("</->", "↮"),
        Common("=/>", "⇏"),
        Common("</=>", "⇎"),
        Common("~/=", "≉"),
        Common("</=", "≰"),
        Common(">/=", "≱"),
        Common("+-", "±"),
        Common("-+", "∓"),
        Common("/\\", "∧"),
        Common("\\/", "∨"),
        Common("_|_", "⊥"),
        Common("...", "…"),
        new("<<", "≪", "《", "«"),
        new(">>", "≫", "》", "»"),
        new("<=", "≤", "≦", "≤"),
        new(">=", "≥", "≧", "≥"),
        new("~=", "≈", "≒", "≈"),
        // 数学だけにする: ほかの文章では、/< と /> は顔文字 (>/<) や HTML のタグ (<br/>)、// はコメントや区切り
        new("/<", "≮", null, null),
        new("/>", "≯", null, null),
        new("//", "∥", null, null),
        new("||", "‖", "‖", null),
        new("--", null, "――", "–"),
        new("---", null, null, "—"),
        new("///", "⋯", "…", null),
        new("[[", "⟦", "【", null),
        new("]]", "⟧", "】", null),
    ];

    private static SymbolLigature Common(string typed, string form) => new(typed, form, form, form);

    /// <summary>「しない」のほかの、どの設定でも同じ字にするか。</summary>
    public bool IsCommon => Math is not null && Math == Japanese && Japanese == Western;

    /// <summary>続けて打った数だけ字を増やす記号か (...... → ……)。</summary>
    public bool Repeats => Typed is "..." or "///";

    public string? For(LigatureStyle style) => style switch
    {
        LigatureStyle.Off => null,
        LigatureStyle.Math => Math,
        LigatureStyle.Japanese => Japanese,
        LigatureStyle.Western => Western,
        _ => throw new ArgumentOutOfRangeException(nameof(style), style, "不明な LigatureStyle"),
    };
}
