// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

namespace Meltype.Conversion.Utility;

/// <summary>英語の短縮語だけを打って変換すると、ひらいた形を候補に足す (idk → I don't know)。</summary>
internal sealed class EnglishAbbreviationConversion : IUtilityConversion
{
    // ローマ字としても読める語 (imo → 芋) では、日本語の候補を選ぶ人の邪魔にならないように、かなの後ろに足す
    public UtilityCandidates? Convert(UtilityInput input) =>
        EnglishAbbreviations.Expand(input.Text.Raw) is { Length: > 0 } expanded
            ? new(expanded, input.Reading is null ? UtilityPlacement.AfterFirst : UtilityPlacement.Append) : null;
}
