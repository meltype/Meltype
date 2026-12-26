// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Frozen;
using Meltype.Libraries.Lexicon;

namespace Meltype.Detection;

/// <summary>Zenzai の英字の答えを、かなの読みに当ててよい語 (Meltype.MozcZenzaiEngine の HybridConverter に渡す)。知っている英単語と英語の固有名詞。</summary>
internal static class KnownEnglish
{
    private static readonly Lazy<FrozenSet<string>> Words = new(() => [.. DictionarySource.LoadEnglish(null), .. ProperNouns.Load(null).LowercaseWords]);

    public static bool Contains(string word)
    {
        var lower = word.ToLowerInvariant();
        return Words.Value.Contains(lower) || DictionarySource.EnglishWords.Contains(lower);
    }
}
