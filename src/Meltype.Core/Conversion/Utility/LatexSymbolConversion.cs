// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Immutable;
using System.Collections.Frozen;

namespace Meltype.Conversion.Utility;

/// <summary>
/// LaTeX の記号コマンド (\alpha・\sum・\to・\neq 等) を変換キーで Unicode 数学記号へ変換する。
/// Enter / Space では保護区間 (ProtectedKind.LatexCommand) として原文のまま確定されるため、LaTeX 本文の執筆を妨げない。
/// </summary>
internal sealed class LatexSymbolConversion : IUtilityConversion
{
    // 同じ記号のコマンドは、候補の説明で案内するもの (CommandFor) を先に書く
    private static readonly ImmutableArray<(string Command, ImmutableArray<string> Symbols)> Table =
    [
        // ギリシャ文字 (小文字)
        (@"\alpha", ["α"]),
        (@"\beta", ["β"]),
        (@"\gamma", ["γ"]),
        (@"\delta", ["δ"]),
        (@"\epsilon", ["ε"]),
        (@"\varepsilon", ["ε"]),
        (@"\zeta", ["ζ"]),
        (@"\eta", ["η"]),
        (@"\theta", ["θ"]),
        (@"\vartheta", ["ϑ", "θ"]),
        (@"\iota", ["ι"]),
        (@"\kappa", ["κ"]),
        (@"\lambda", ["λ"]),
        (@"\mu", ["μ"]),
        (@"\nu", ["ν"]),
        (@"\xi", ["ξ"]),
        (@"\pi", ["π"]),
        (@"\rho", ["ρ"]),
        (@"\sigma", ["σ"]),
        (@"\tau", ["τ"]),
        (@"\upsilon", ["υ"]),
        (@"\phi", ["φ"]),
        (@"\varphi", ["φ"]),
        (@"\chi", ["χ"]),
        (@"\psi", ["ψ"]),
        (@"\omega", ["ω"]),

        // ギリシャ文字 (大文字)
        (@"\Gamma", ["Γ"]),
        (@"\Delta", ["Δ"]),
        (@"\Theta", ["Θ"]),
        (@"\Lambda", ["Λ"]),
        (@"\Xi", ["Ξ"]),
        (@"\Pi", ["Π"]),
        (@"\Sigma", ["Σ"]),
        (@"\Phi", ["Φ"]),
        (@"\Psi", ["Ψ"]),
        (@"\Omega", ["Ω"]),

        // 演算子・関係記号
        (@"\pm", ["±"]),
        (@"\mp", ["∓"]),
        (@"\times", ["×"]),
        (@"\div", ["÷"]),
        (@"\cdot", ["·", "・"]),
        (@"\neq", ["≠"]),
        (@"\ne", ["≠"]),
        (@"\le", ["≤", "≦"]),
        (@"\leq", ["≤", "≦"]),
        (@"\ge", ["≥", "≧"]),
        (@"\geq", ["≥", "≧"]),
        (@"\approx", ["≈", "≒"]),
        (@"\napprox", ["≉"]),
        (@"\fallingdotseq", ["≒"]),
        (@"\coloneqq", ["≔"]),
        (@"\equiv", ["≡"]),
        (@"\sim", ["∼"]),
        (@"\propto", ["∝"]),
        (@"\leqq", ["≦"]),
        (@"\geqq", ["≧"]),
        (@"\nless", ["≮"]),
        (@"\ngtr", ["≯"]),
        (@"\nleq", ["≰"]),
        (@"\ngeq", ["≱"]),
        (@"\ll", ["≪"]),
        (@"\gg", ["≫"]),

        // 集合・論理・微積・その他
        (@"\in", ["∈"]),
        (@"\notin", ["∉"]),
        (@"\ni", ["∋"]),
        (@"\subset", ["⊂"]),
        (@"\supset", ["⊃"]),
        (@"\subseteq", ["⊆"]),
        (@"\supseteq", ["⊇"]),
        (@"\cup", ["∪"]),
        (@"\cap", ["∩"]),
        (@"\emptyset", ["∅"]),
        (@"\varnothing", ["∅"]),
        (@"\forall", ["∀"]),
        (@"\exists", ["∃"]),
        (@"\neg", ["¬"]),
        (@"\land", ["∧"]),
        (@"\lor", ["∨"]),
        (@"\perp", ["⊥"]),
        (@"\bot", ["⊥"]),
        (@"\parallel", ["∥"]),
        (@"\nparallel", ["∦"]),
        (@"\Vert", ["‖"]),
        (@"\llbracket", ["⟦"]),
        (@"\rrbracket", ["⟧"]),
        (@"\sum", ["∑"]),
        (@"\prod", ["∏"]),
        (@"\int", ["∫"]),
        (@"\oint", ["∮"]),
        (@"\partial", ["∂"]),
        (@"\nabla", ["∇"]),
        (@"\infty", ["∞"]),
        (@"\sqrt", ["√"]),
        (@"\degree", ["°"]),
        (@"\therefore", ["∴"]),
        (@"\because", ["∵"]),
        (@"\cdots", ["⋯"]),
        (@"\ldots", ["…"]),

        // 矢印
        (@"\to", ["→"]),
        (@"\rightarrow", ["→"]),
        (@"\leftarrow", ["←"]),
        (@"\leftrightarrow", ["↔"]),
        (@"\Rightarrow", ["⇒"]),
        (@"\Leftarrow", ["⇐"]),
        (@"\Leftrightarrow", ["⇔"]),
        (@"\iff", ["⇔"]),
        (@"\mapsto", ["↦"]),
        (@"\nrightarrow", ["↛"]),
        (@"\nleftarrow", ["↚"]),
        (@"\nleftrightarrow", ["↮"]),
        (@"\nRightarrow", ["⇏"]),
        (@"\nLeftrightarrow", ["⇎"]),
    ];

    private static readonly FrozenDictionary<string, ImmutableArray<string>> Symbols = Table.ToFrozenDictionary(row => row.Command, row => row.Symbols, StringComparer.Ordinal);

    /// <summary>記号 → その記号が最初の候補になるコマンド。複数あれば表で先に書いたもの。</summary>
    private static readonly FrozenDictionary<string, string> Commands =
        Table.GroupBy(row => row.Symbols[0], row => row.Command, StringComparer.Ordinal).ToFrozenDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

    /// <summary>変換すると記号 symbol になるコマンド。無ければ null。</summary>
    public static string? CommandFor(string symbol) => Commands.GetValueOrDefault(symbol);

    public UtilityCandidates? Convert(UtilityInput input)
    {
        if (input.Text.Mode != DisplayMode.Auto) return null;
        var raw = input.Text.Raw;
        return Symbols.TryGetValue(raw, out var symbols)
            ? new([.. symbols, raw], UtilityPlacement.Replace)
            : null;
    }
}
