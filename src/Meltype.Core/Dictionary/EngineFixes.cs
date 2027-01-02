// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Frozen;
using System.Collections.Immutable;
using Meltype.Libraries.Lexicon;

namespace Meltype.Dictionary;

/// <summary>
/// Mozc がこの語にした文節を、Zenzai の答えで置き換えない語 (<see cref="Engines.ConversionClause.UserWord"/>)。
/// 変換エンジンの補正の語句 (dictionaries/special/ の <see cref="WordDictionary.EngineFixNames"/>) と、語の辞書から mozc.data に入れた RARE でない読みの語。
/// mozc.data の語には、どの辞書の語かを表す印が Mozc の候補に付かないので、読みと表記で見分ける。
/// 変換エンジンは Meltype の辞書を読まないので、<see cref="Contains"/> を MozcZenzaiEngine.MozcConverter に渡す。
/// <para>
/// ワークアラウンド (#3429): 語の辞書の語を守るのは、Zenzai が語の辞書を知らず、辞書にしかない語を別の語に置き換えるため (競プロ → 今日プロ)。
/// Mozc と Zenzai の答えからはどちらが正しいか決められないので、語の RARE の印で決める。RARE でない語は、文脈によらず Zenzai より優先される。
/// 語の辞書の語を Zenzai にも渡して選ばせられるようになったら、語の辞書の分を消す。
/// </para>
/// </summary>
internal static class EngineFixes
{
    // 読み → 表記。同じ読みの語が 2 つあることもある
    private static readonly Lazy<FrozenDictionary<string, ImmutableArray<string>>> Surfaces = new(() =>
        WordDictionary.EngineFixNames.SelectMany(name => WordDictionary.ReadEmbedded(name, DictionarySource.Special))
            .SelectMany(w => w.Readings.Where(r => !r.Rare && !r.Shortened && !r.Misspelled).Select(r => (r.Text, w.Surface)))
            .Concat(WordDictionary.CommonMozcDataReadings())
            .GroupBy(p => p.Text, StringComparer.Ordinal)
            .ToFrozenDictionary(g => g.Key, g => g.Select(p => p.Surface).Distinct().ToImmutableArray(), StringComparer.Ordinal));

    /// <summary>表を先に作る。語の辞書を読むので 100 ms ほどかかり、最初の変換で作ると入力スレッドが待つ。</summary>
    public static void Load() => _ = Surfaces.Value;

    /// <summary>
    /// 文節 (読み reading・表記 text) が語で始まり、後ろが表記のままのかな (本垢だね の だね) か。
    /// Mozc の文節は語の後ろに助詞・助動詞を付けたものになる。Mozc のユーザー辞書の語の印 (語を含む候補に付く) と同じ範囲にする。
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
