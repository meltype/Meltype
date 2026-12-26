// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Frozen;
using System.Collections.Immutable;
using Meltype.Libraries.Lexicon;

namespace Meltype.Dictionary;

/// <summary>
/// 変換エンジンの補正の語句 (dictionaries/special/ の <see cref="WordDictionary.EngineFixNames"/>)。語句は Mozc の辞書に入れてあり
/// (活用しない語句は mozc.data、活用する語句は Mozc のユーザー辞書)、Mozc がこの語句にした文節は Zenzai の答えで置き換えない
/// (<see cref="Engines.ConversionClause.UserWord"/>)。mozc.data の語には、どの辞書の語かを表す印が Mozc の候補に付かないので、読みと表記で見分ける。
/// 変換エンジンは Meltype の辞書を読まないので、<see cref="Contains"/> を MozcZenzaiEngine.MozcConverter に渡す。
/// </summary>
internal static class EngineFixes
{
    // 読み → 表記。同じ読みの語句が 2 つあることもある
    private static readonly Lazy<FrozenDictionary<string, ImmutableArray<string>>> Surfaces = new(() =>
        WordDictionary.EngineFixNames.SelectMany(name => WordDictionary.ReadEmbedded(name, DictionarySource.Special))
            .SelectMany(w => w.Readings.Where(r => !r.Rare && !r.Shortened && !r.Misspelled).Select(r => (r.Text, w.Surface)))
            .GroupBy(p => p.Text, StringComparer.Ordinal)
            .ToFrozenDictionary(g => g.Key, g => g.Select(p => p.Surface).Distinct().ToImmutableArray(), StringComparer.Ordinal));

    /// <summary>
    /// 文節 (読み reading・表記 text) が語句で始まり、後ろが表記のままのかな (本垢だね の だね) か。
    /// Mozc の文節は語句の後ろに助詞・助動詞を付けたものになる。Mozc のユーザー辞書の語の印 (語を含む候補に付く) と同じ範囲にする。
    /// </summary>
    public static bool Contains(string reading, string text)
    {
        var surfaces = Surfaces.Value;
        for (var length = reading.Length; length > 0; length--)
        {
            if (!surfaces.TryGetValue(reading[..length], out var candidates)) continue;
            var rest = reading[length..];
            if (candidates.Any(s => text.Length == s.Length + rest.Length && text.StartsWith(s, StringComparison.Ordinal) && text.EndsWith(rest, StringComparison.Ordinal))) return true;
        }
        return false;
    }
}
