// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Frozen;
using System.Text;

namespace Meltype.Config;

/// <summary>
/// 設定「記号の合成」の字の、名前 (Name) と使う場面・意味 (Description)。見た目の似た字 (≤ と ≦、– と — と ―) を候補の一覧で見分けるために出す。
/// Description の \ で始まる語は LaTeX のコマンド。
/// </summary>
public sealed record SymbolName(string Name, string Description)
{
    private static readonly FrozenDictionary<Rune, SymbolName> All = new Dictionary<char, SymbolName>
    {
        ['≪'] = new("非常に小さい", @"左が右よりはるかに小さい (\ll)"),
        ['≫'] = new("非常に大きい", @"左が右よりはるかに大きい (\gg)"),
        ['《'] = new("始め二重山括弧", "書名・作品名や、強調する語を囲む"),
        ['》'] = new("終わり二重山括弧", "書名・作品名や、強調する語を囲む"),
        ['«'] = new("始めギュメ", "フランス語などの引用符"),
        ['»'] = new("終わりギュメ", "フランス語などの引用符"),
        ['≤'] = new("小なりイコール", @"以下。国際的に使われる形 (\leq)"),
        ['≥'] = new("大なりイコール", @"以上。国際的に使われる形 (\geq)"),
        ['≦'] = new("小なりイコール (二重線)", @"以下。日本の教科書などで使われる形 (\leqq)"),
        ['≧'] = new("大なりイコール (二重線)", @"以上。日本の教科書などで使われる形 (\geqq)"),
        ['‖'] = new("双柱", @"ノルム ‖x‖ など (\|)"),
        ['―'] = new("ダッシュ", "和文で、間や言い換えを表す。2 つ続けて使う"),
        ['–'] = new("en ダッシュ", "欧文で、範囲を表す (3–5)"),
        ['—'] = new("em ダッシュ", "欧文で、挿入や中断を表す"),
        ['…'] = new("三点リーダー", @"省略や余韻。数式では並びの省略 a, b, … (\ldots)"),
        ['⋯'] = new("中央の三点リーダー", @"数式で、演算の省略 a + b + ⋯ (\cdots)"),
        ['⟦'] = new("始め二重角括弧", @"プログラムの意味 ⟦e⟧ など (\llbracket)"),
        ['⟧'] = new("終わり二重角括弧", @"プログラムの意味 ⟦e⟧ など (\rrbracket)"),
        ['【'] = new("始めすみ付き括弧", "見出しや、目立たせる語を囲む"),
        ['】'] = new("終わりすみ付き括弧", "見出しや、目立たせる語を囲む"),
    }.ToFrozenDictionary(p => new Rune(p.Key), p => p.Value);

    /// <summary>記号 text (…… のように同じ字を並べたものも) の名前。</summary>
    public static SymbolName? Of(string text) => Single(text) is { } rune ? All.GetValueOrDefault(rune) : null;

    /// <summary>記号 text を見分ける文字: 名前、名前の無い字は文字コード (U+22EE)。ほかの字を混ぜたものは null。</summary>
    public static string? Identifier(string text) => Of(text)?.Name ?? (Single(text) is { } rune ? $"U+{rune.Value:X4}" : null);

    private static Rune? Single(string text) => text.EnumerateRunes().Distinct().ToList() is [var rune] ? rune : null;
}
