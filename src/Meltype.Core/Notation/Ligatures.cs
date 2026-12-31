// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Text.RegularExpressions;
using Meltype.Config;

namespace Meltype.Notation;

/// <summary>
/// 続けて打った記号を、設定「記号の合成」の表 (<see cref="SymbolLigature.All"/>) の行と、ほかの記号に分ける (|x|-&gt;0 の |-&gt; → | と -&gt;)。
/// ほかの記号が隣の行とつながって読める並び (--&gt;・&lt;&lt;&lt;・[[[・&gt;&gt;=) は、別の記号として打っているので分けない。
/// </summary>
internal static partial class Ligatures
{
    /// <summary>打った文字 text を、表の行とほかの部分に分ける。</summary>
    public static IEnumerable<string> Split(string text, LigatureStyle style)
    {
        var start = 0;
        foreach (var (at, row) in Find(text, style, next: null))
        {
            if (at > start) yield return text[start..at];
            yield return row;
            start = at + row.Length;
        }
        if (start < text.Length) yield return text[start..];
    }

    /// <summary>打った文字 text の中の表の行と、その位置。next は text のすぐ後ろに打った字。</summary>
    public static IEnumerable<(int Start, string Row)> Find(string text, LigatureStyle style, char? next)
    {
        foreach (Match run in Runs().Matches(text))
        {
            var at = run.Index;
            var end = at + run.Length;
            foreach (var part in Parts(run.Value, style, end < text.Length ? text[end] : next) ?? [])
            {
                if (Is(part)) yield return (at, part);
                at += part.Length;
            }
        }
    }

    /// <summary>part が表の行か (<see cref="Split"/> の 1 つ)。</summary>
    public static bool Is(string part) => RowOf(part) is not null;

    /// <summary>表の行 part を、設定 style の字にしたもの。設定が関わらない行なら null。</summary>
    public static string? Form(string part, LigatureStyle style) => RowOf(part) is { } row && row.For(style) is { } form ? Repeat(row, part, form) : null;

    /// <summary>表の行 part の、どれかの設定の字すべて。</summary>
    public static IEnumerable<string> Forms(string part) =>
        Enum.GetValues<LigatureStyle>().Select(style => Form(part, style)).OfType<string>().Distinct();

    /// <summary>text に、設定 style で字が変わる記号があるか。</summary>
    public static bool Any(string text, LigatureStyle style) => style != LigatureStyle.Off && Find(text, style, next: null).Any(found => Form(found.Row, style) is not null);

    private static SymbolLigature? RowOf(string part) =>
        SymbolLigature.All.FirstOrDefault(row => row.Typed == part || row.Repeats && part.Length > row.Typed.Length && part.All(c => c == row.Typed[0]));

    private static string Repeat(SymbolLigature row, string part, string form) =>
        row.Repeats ? string.Concat(Enumerable.Repeat(form, (part.Length + 2) / 3)) : form;

    /// <summary>記号の並び run を、表の行と、行でない記号 1 つずつに分ける。分けないなら null。</summary>
    private static List<string>? Parts(string run, LigatureStyle style, char? next)
    {
        // x<-1 は x < -1
        if (run.EndsWith("<-", StringComparison.Ordinal) && next is { } after && char.IsAsciiDigit(after)) return null;
        // 設定が関わらない行も、並び全体なら分ける (Space の候補に、ほかの設定の字を出す)
        if (Is(run)) return [run];
        var parts = new List<string>();
        for (var rest = run; rest.Length > 0; rest = rest[parts[^1].Length..])
        {
            // --- (欧文の —) を -- と - に分けないように、長い行から当てる
            var row = SymbolLigature.All.Where(row => row.For(style) is not null && rest.StartsWith(row.Typed, StringComparison.Ordinal)).MaxBy(row => row.Typed.Length);
            parts.Add(row?.Typed ?? rest[..1]);
        }
        var boundary = 0;
        foreach (var (left, right) in parts.Zip(parts.Skip(1)))
        {
            boundary += left.Length;
            if ((!Is(left) || !Is(right)) && Joined(run, boundary, left.Length)) return null;
        }
        return parts;
    }

    /// <summary>run の boundary の前後 (前の部分の長さは left) が、つながった 1 つの記号に読めるか: 同じ字が続く (&lt;&lt;|&lt;) か、またいで表の行がある (--|&gt; の -&gt;)。</summary>
    private static bool Joined(string run, int boundary, int left) =>
        run[boundary - 1] == run[boundary] ||
        Enumerable.Range(boundary - left, left).Any(start => SymbolLigature.All.Any(row =>
            start + row.Typed.Length > boundary && string.CompareOrdinal(run, start, row.Typed, 0, row.Typed.Length) == 0));

    // : の後ろの / は URL (file:///)
    [GeneratedRegex(@"(?::(?!/)|(?<!:)/|[-<>=+~|_\\])+|[\[\]]+|\.{3,}")]
    private static partial Regex Runs();
}
