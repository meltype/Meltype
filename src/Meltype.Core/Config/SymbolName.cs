// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Frozen;
using System.Text;

namespace Meltype.Config;

/// <summary>
/// 設定「記号の合成」の字の、名前 (Name) と使う場面・意味 (Description)。見た目の似た字 (≤ と ≦、– と — と ―) を候補の一覧で見分けるために出す。
/// </summary>
public sealed record SymbolName(string Name, string Description)
{
    private static readonly FrozenDictionary<Rune, SymbolName> All = new Dictionary<char, SymbolName>
    {
        ['→'] = new("右向き矢印", "手順・変化・写像 f: A → B"),
        ['←'] = new("左向き矢印", "逆向きの手順、代入"),
        ['↔'] = new("左右矢印", "双方向の関係や対応"),
        ['⇒'] = new("ならば", "左が成り立てば右も成り立つ"),
        ['⇔'] = new("同値", "左と右が互いに成り立つ"),
        ['≠'] = new("等号否定", "等しくない"),
        ['≈'] = new("ほとんど等しい (二重波線)", "近似。国際的に使われる形"),
        ['≒'] = new("ほとんど等しい", "近似。日本の教科書などで使われる形"),
        ['≔'] = new("定義", "左を右で定義する"),
        ['±'] = new("正負符号", "プラスとマイナスの両方、誤差の範囲"),
        ['∓'] = new("負正符号", "± と上下の順を合わせて使う"),
        ['∧'] = new("及び", "論理積。両方が成り立つ"),
        ['∨'] = new("又は", "論理和。少なくとも一方が成り立つ"),
        ['≉'] = new("二重波線の否定", "近似としても等しくない"),
        ['↛'] = new("右向き矢印の否定", "左から右への変化や対応が無い"),
        ['↚'] = new("左向き矢印の否定", "右から左への変化や対応が無い"),
        ['↮'] = new("左右矢印の否定", "双方向の関係や対応が無い"),
        ['⇏'] = new("ならばの否定", "左が成り立っても右が成り立つとは限らない"),
        ['⇎'] = new("同値の否定", "左と右が同値でない"),
        ['≰'] = new("小なりイコールの否定", "以下でない"),
        ['≱'] = new("大なりイコールの否定", "以上でない"),
        ['≮'] = new("小なりの否定", "より小さくない"),
        ['≯'] = new("大なりの否定", "より大きくない"),
        ['∥'] = new("平行", "直線や面が平行 (AB ∥ CD)"),
        ['⊥'] = new("垂直", "直線や面が直角に交わる。論理では矛盾"),
        ['≪'] = new("非常に小さい", "左が右よりはるかに小さい"),
        ['≫'] = new("非常に大きい", "左が右よりはるかに大きい"),
        ['《'] = new("始め二重山括弧", "書名・作品名や、強調する語を囲む"),
        ['》'] = new("終わり二重山括弧", "書名・作品名や、強調する語を囲む"),
        ['«'] = new("始めギュメ", "フランス語などの引用符"),
        ['»'] = new("終わりギュメ", "フランス語などの引用符"),
        ['≤'] = new("小なりイコール", "以下。国際的に使われる形"),
        ['≥'] = new("大なりイコール", "以上。国際的に使われる形"),
        ['≦'] = new("小なりイコール (二重線)", "以下。日本の教科書などで使われる形"),
        ['≧'] = new("大なりイコール (二重線)", "以上。日本の教科書などで使われる形"),
        ['‖'] = new("二重縦棒", "ノルム ‖x‖ など"),
        ['―'] = new("ダッシュ", "和文で、間や言い換えを表す。2 つ続けて使う"),
        ['–'] = new("en ダッシュ", "欧文で、範囲を表す (3–5)"),
        ['—'] = new("em ダッシュ", "欧文で、挿入や中断を表す"),
        ['…'] = new("三点リーダー", "省略や余韻。数式では並びの省略 a, b, …"),
        ['⋯'] = new("中央の三点リーダー", "数式で、演算の省略 a + b + ⋯"),
        ['⟦'] = new("始め二重角括弧", "プログラムの意味 ⟦e⟧ など"),
        ['⟧'] = new("終わり二重角括弧", "プログラムの意味 ⟦e⟧ など"),
        ['【'] = new("始めすみ付き括弧", "見出しや、目立たせる語を囲む"),
        ['】'] = new("終わりすみ付き括弧", "見出しや、目立たせる語を囲む"),
    }.ToFrozenDictionary(p => new Rune(p.Key), p => p.Value);

    /// <summary>記号 text (…… のように同じ字を並べたものも) の名前。</summary>
    public static SymbolName? Of(string text) => Single(text) is { } rune ? All.GetValueOrDefault(rune) : null;

    /// <summary>記号 text を見分ける文字: 名前、名前の無い字は文字コード (U+22EE)。ほかの字を混ぜたものは null。</summary>
    public static string? Identifier(string text) => Of(text)?.Name ?? (Single(text) is { } rune ? $"U+{rune.Value:X4}" : null);

    private static Rune? Single(string text) => text.EnumerateRunes().Distinct().ToList() is [var rune] ? rune : null;
}
