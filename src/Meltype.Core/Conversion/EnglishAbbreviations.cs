// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Frozen;
using System.Collections.Immutable;
using Meltype.Libraries.Lexicon;
using Meltype.Notation;

namespace Meltype.Conversion;

/// <summary>英語の短縮語 (idk) をひらいた形 (I don't know) にする (dictionaries/special/english-abbreviations.txt)。</summary>
internal static class EnglishAbbreviations
{
    private static readonly Lazy<FrozenDictionary<string, ImmutableArray<string>>> Words = new(() =>
        DictionarySource.DataLines(DictionarySource.ReadEmbedded("english-abbreviations.txt"))
            .Select(line => line.Split('\t'))
            .ToFrozenDictionary(fields => fields[0], fields => fields.AsSpan(1).ToImmutableArray(), StringComparer.Ordinal));

    /// <summary>打った語 raw をひらいた形。先頭が大文字なら、ひらいた形の先頭も大文字にする (Pls → Please)。短縮語でなければ空。</summary>
    public static ImmutableArray<string> Expand(string raw) =>
        !Words.Value.TryGetValue(raw.ToLowerInvariant(), out var expanded) ? []
        : char.IsAsciiLetterUpper(raw[0]) ? [.. expanded.Select(e => char.ToUpperInvariant(e[0]) + e[1..])]
        : expanded;

    /// <summary>
    /// 固有名詞の大文字と違い、ひらくと別の文字列になるので、文の記号でない ASCII の記号に接する語 (定型文の ;ty・コマンドの /pls・--msg・コードの msg=・msg()) はひらかない。
    /// 途中に大文字のある語 (ASAP) は、その形で書きたくて打っているので、打ったまま。
    /// </summary>
    public static string? ExpandInSentence(IReadOnlyList<TextSpan> spans, int i, TypedEnglishContext context) =>
        !spans[i].Text.Skip(1).Any(char.IsAsciiLetterUpper) && Expand(spans[i].Text) is [var expanded, ..] &&
        ReadsAsSentence(spans, i, -1, "(", context) && ReadsAsSentence(spans, i, 1, ",.!?)", context) ? expanded : null;

    private static bool ReadsAsSentence(IReadOnlyList<TextSpan> spans, int i, int step, string marks, TypedEnglishContext context) =>
        // 隣の 1 文字だけを見る。無ければ文の記号に接しているのと同じ
        !TypedEnglish.Outward(spans, i, step, context, 0, out var next) || !TypedEnglish.IsAscii(next) || marks.Contains(next.Char);
}
