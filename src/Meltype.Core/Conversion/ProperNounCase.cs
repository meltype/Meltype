// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

namespace Meltype.Conversion;

/// <summary>
/// すべて小文字で打った固有名詞を一覧の表記にする (iphone → iPhone・google → Google)。
/// 一覧は小文字で引くので、自分で大文字を混ぜて打った語 (IPHONE) は打ったまま。小文字で書きたい語は、ユーザーの propernouns.txt に小文字で書く。
/// </summary>
internal static class ProperNounCase
{
    /// <summary>打った語 raw を一覧の表記にした形 (iphone → iPhone、iphone's → iPhone's)。直さないなら null。</summary>
    internal static string? Recase(string raw, TypedEnglishContext context)
    {
        if (raw.EndsWith("'s", StringComparison.Ordinal))
            return Recase(raw[..^2], context) is { } stem ? stem + "'s" : null;
        if (context.Canonical(raw) is not { } canonical || canonical == raw) return null;
        // ワークアラウンド: 普通の英単語の綴り (apple・zoom・line) は、英単語として書くことが多いので直さない。ただし表記が小文字と語の途中の大文字を含む語 (TypeScript) は直す。
        // 普通の英単語は途中に大文字を含まないので取り違えない。英単語の辞書から固有名詞として書く語を除く仕組みが無いための代わり
        if (context.Common(raw) && !(canonical.Any(char.IsAsciiLetterLower) && canonical.Skip(1).Any(char.IsAsciiLetterUpper))) return null;
        return canonical;
    }
}
