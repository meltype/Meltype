// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Meltype.Libraries.Lexicon;

namespace Meltype.Conversion.Utility;

/// <summary>
/// 数学・物理の定数の名前の読み全体を変換すると、値と記号を候補に足す (dictionaries/special/constants.txt)。
/// 書式だけを覚えるので、値を選び続けても、次の変換の最初の候補は定数の名前 (円周率) のまま。
/// </summary>
internal sealed partial class ConstantConversion : IUtilityConversion
{
    private static readonly Lazy<FrozenDictionary<string, ImmutableArray<(string Format, string Text)>>> Constants = new(() =>
        DictionarySource.DataLines(DictionarySource.ReadEmbedded("constants.txt"))
            .Select(line => line.Split('\t'))
            .ToFrozenDictionary(fields => fields[0], fields => Candidates(symbol: fields[1], number: fields[2], unit: fields[3]), StringComparer.Ordinal));

    public UtilityCandidates? Convert(UtilityInput input) =>
        input.Reading is { } reading && Constants.Value.TryGetValue(reading, out var candidates) ? UtilityCandidates.Rankable("constant", candidates) : null;

    private static ImmutableArray<(string Format, string Text)> Candidates(string symbol, string number, string unit)
    {
        var value = Superscript(number.Replace("-", "−", StringComparison.Ordinal).Replace("e−", "×10^-", StringComparison.Ordinal).Replace("e", "×10^", StringComparison.Ordinal));
        return
        [
            ("value", unit == "-" ? value : value + " " + Superscript(unit.Replace(" ", "·", StringComparison.Ordinal))),
            // 計算式・コードに貼れる数
            ("number", number),
            ("symbol", symbol),
        ];
    }

    private static string Superscript(string text) =>
        Exponent().Replace(text, m => string.Concat(m.Groups[1].Value.Select(c => c == '-' ? '⁻' : "⁰¹²³⁴⁵⁶⁷⁸⁹"[c - '0'])));

    [GeneratedRegex(@"\^(-?[0-9]+)")]
    private static partial Regex Exponent();
}
