// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Text.RegularExpressions;
using Meltype.Config;

namespace Meltype.Notation;

/// <summary>
/// 続けて打った記号を、設定「記号の合成」の表 (<see cref="SymbolLigature.All"/>) の行に分ける。
/// 記号の並びは、全体が表の行だけに分かれるときに分ける。&lt;=&gt;・--&gt;・[[[ のように余りが出る並びは、別の記号として打っているので分けない。
/// </summary>
internal static partial class Ligatures
{
    /// <summary>打った文字 text を、表の行とほかの部分に分ける。</summary>
    public static IEnumerable<string> Split(string text, LigatureStyle style)
    {
        var start = 0;
        foreach (Match run in Runs().Matches(text))
        {
            if (Rows(run.Value, style) is not { } rows) continue;
            if (run.Index > start) yield return text[start..run.Index];
            foreach (var row in rows) yield return row;
            start = run.Index + run.Length;
        }
        if (start < text.Length) yield return text[start..];
    }

    /// <summary>part が表の行か (<see cref="Split"/> の 1 つ)。</summary>
    public static bool Is(string part) => RowOf(part) is not null;

    /// <summary>表の行 part を、設定 style の字にしたもの。設定が関わらない行なら null。</summary>
    public static string? Form(string part, LigatureStyle style) => RowOf(part) is { } row && row.For(style) is { } form ? Repeat(row, part, form) : null;

    /// <summary>表の行 part の、どれかの設定の字すべて。</summary>
    public static IEnumerable<string> Forms(string part) =>
        Enum.GetValues<LigatureStyle>().Select(style => Form(part, style)).OfType<string>().Distinct();

    /// <summary>text に、設定 style で字が変わる記号があるか。</summary>
    public static bool Any(string text, LigatureStyle style) => style != LigatureStyle.Off && Split(text, style).Any(part => Form(part, style) is not null);

    private static SymbolLigature? RowOf(string part) =>
        SymbolLigature.All.FirstOrDefault(row => row.Typed == part || row.Repeats && part.Length > row.Typed.Length && part.All(c => c == row.Typed[0]));

    private static string Repeat(SymbolLigature row, string part, string form) =>
        row.Repeats ? string.Concat(Enumerable.Repeat(form, (part.Length + 2) / 3)) : form;

    private static List<string>? Rows(string run, LigatureStyle style)
    {
        if (RowOf(run) is { Repeats: true }) return [run];
        var rows = new List<string>();
        for (var rest = run; rest.Length > 0; rest = rest[rows[^1].Length..])
        {
            // --- (欧文の —) を -- と - に分けないように、長い行から当てる
            if (SymbolLigature.All.Where(row => row.For(style) is not null && rest.StartsWith(row.Typed, StringComparison.Ordinal)).MaxBy(row => row.Typed.Length) is not { } row)
                return RowOf(run) is null ? null : [run];
            rows.Add(row.Typed);
        }
        return rows;
    }

    // : の後ろの / は URL (file:///)
    [GeneratedRegex(@"[-<>=]+|[\[\]]+|\|+|\.{3,}|(?<!:)/{3,}")]
    private static partial Regex Runs();
}
