// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

namespace Meltype.Conversion.Utility;

/// <summary>
/// 略称の読み (語の辞書の SHORTENED) の全体を変換すると、その語を候補に足す (みんぱくほう → 住宅宿泊事業法)。
/// 略称の読みは Mozc のデータに無く、Mozc は 民泊|法 のように文節を分けるので、文節ごとに引く補助辞書では候補に出ない (#3579)。
/// </summary>
internal sealed class ShortenedReadingConversion : IUtilityConversion
{
    public UtilityCandidates? Convert(UtilityInput input) =>
        input.Reading is { } reading && input.Context.Candidates?.LookupShortened(reading) is [_, ..] words
            ? new(words, UtilityPlacement.AfterFirst) { Learnable = true } : null;
}
