// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Libraries.Lexicon;

namespace Meltype.Detection;

/// <summary>
/// 同梱のよく使う英単語の一覧 (dictionaries/special/english-words.generated.txt、SCOWL から作成) で英単語かを調べる。
/// 全 OS で同じ判定にするため、OS のスペルチェッカーは使わない (#1508)。
/// </summary>
internal sealed class BuiltInWordChecker
{
    public static BuiltInWordChecker Shared { get; } = new();

    private readonly PackedWordSet _common = DictionarySource.CommonEnglishWords;
    private readonly PackedWordSet _extra = DictionarySource.ExtraEnglishWords;

    private BuiltInWordChecker() { }

    /// <summary>小文字の英単語 (a-z だけ) が、一覧にあるか。</summary>
    public bool IsWord(string lower) => IsWord(lower.AsSpan());
    internal bool IsWord(ReadOnlySpan<char> lower) => _common.Contains(lower) || _extra.Contains(lower);
    internal bool HasPrefix(ReadOnlySpan<char> lower) => _common.HasPrefix(lower) || _extra.HasPrefix(lower);
}
