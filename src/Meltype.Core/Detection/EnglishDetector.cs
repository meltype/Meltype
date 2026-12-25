// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

namespace Meltype.Detection;

/// <summary>知っている英単語 (DictionarySource.LoadEnglish) と固有名詞の小文字の一覧。</summary>
internal sealed class EnglishDetector
{
    internal WordList Words { get; }

    public EnglishDetector(IEnumerable<string> words) => Words = new(words);

    public bool IsPrefix(ReadOnlySpan<char> letters) => letters.Length >= 2 && Words.HasPrefix(letters);
}
