// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Frozen;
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
    public static readonly ImmutableArray<SymbolLigature> All =
    [
        new("<<", "≪", "《", "«"),
        new(">>", "≫", "》", "»"),
        new("<=", "≤", "≦", "≤"),
        new(">=", "≥", "≧", "≥"),
        new("||", "‖", "‖", null),
        new("--", null, "――", "–"),
        new("---", null, null, "—"),
        new("...", "…", "…", "…"),
        new("///", "⋯", "…", null),
        new("[[", "⟦", "【", null),
        new("]]", "⟧", "】", null),
    ];

    /// <summary>続けて打った数だけ字を増やす記号か (...... → ……)。</summary>
    public bool Repeats => Typed is "..." or "///";

    // 見分けにくい字 (≤ と ≦、– と — と ―) を候補で見分けるための名前。\ で始まるのは LaTeX のコマンド
    private static readonly FrozenDictionary<char, string> Names = new Dictionary<char, string>
    {
        ['≪'] = @"非常に小さい \ll", ['≫'] = @"非常に大きい \gg",
        ['《'] = "始め二重山括弧", ['》'] = "終わり二重山括弧",
        ['«'] = "始めギュメ", ['»'] = "終わりギュメ",
        ['≤'] = @"小なりイコール \leq", ['≥'] = @"大なりイコール \geq",
        ['≦'] = @"小なりイコール (下が二重線) \leqq", ['≧'] = @"大なりイコール (下が二重線) \geqq",
        ['‖'] = @"双柱 \|",
        ['―'] = "ダッシュ", ['–'] = "en ダッシュ (範囲)", ['—'] = "em ダッシュ (文の挿入・中断)",
        ['…'] = @"三点リーダー \ldots", ['⋯'] = @"中央の三点リーダー \cdots",
        ['⟦'] = @"始め白角括弧 \llbracket", ['⟧'] = @"終わり白角括弧 \rrbracket",
        ['【'] = "始めすみ付き括弧", ['】'] = "終わりすみ付き括弧",
    }.ToFrozenDictionary();

    /// <summary>表の字 text (…… のように並べたものも) の名前と文字コード。表の字でなければ null。</summary>
    public static string? Describe(string text) =>
        text is [var c, ..] && text.All(other => other == c) && Names.TryGetValue(c, out var name) ? $"{name} U+{(int)c:X4}" : null;

    public string? For(LigatureStyle style) => style switch
    {
        LigatureStyle.Off => null,
        LigatureStyle.Math => Math,
        LigatureStyle.Japanese => Japanese,
        LigatureStyle.Western => Western,
        _ => throw new ArgumentOutOfRangeException(nameof(style), style, "不明な LigatureStyle"),
    };
}
