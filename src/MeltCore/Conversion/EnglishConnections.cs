// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
using MeltCore.Lexicon;

namespace MeltCore.Conversion;

/// <summary>What it costs to put an English word next to a word of the dictionary: it is a noun or a verbal noun to the Japanese around it
/// (pushする, googleで).</summary>
internal sealed class EnglishConnections
{
    /// <summary>An English word after a number may be what is counted (3 commits), like a counter.</summary>
    private const int Counted = 1500;

    /// <summary>An English word right next to a Japanese noun (最新version, main関数).</summary>
    private const int Compound = 100;

    private readonly int[] _before, _after;

    public EnglishConnections(SystemDictionary dict)
    {
        Connect = (_, left) => After(left);
        var pos = dict.Pos;
        int noun = pos.FindFirst("名詞,一般"), verbal = pos.FindFirst("名詞,サ変接続"), number = pos.FindFirst("名詞,数"), counter = pos.FindFirst("名詞,接尾,助数詞");
        (_before, _after) = (new int[pos.Count], new int[pos.Count]);
        for (int id = 0; id < pos.Count; id++)
        {
            // days and times stand alone as well (明日meeting)
            int compound = pos.Kind(id) is PosKind.Noun or PosKind.ProperNoun && pos.Row(id)[1] != "副詞可能" ? Compound : 0;
            _before[id] = Math.Min(dict.Connection(id, noun), dict.Connection(id, verbal)) + compound;
            _after[id] = Math.Min(dict.Connection(noun, id), dict.Connection(verbal, id)) + compound;
        }
        _before[number] = Math.Min(_before[number], dict.Connection(number, counter) + Counted);
        // a number is at home right after an English word (step2)
        _after[number] = 0;
    }

    public Func<int, int, int> Connect { get; }

    internal static EnglishConnections For(SystemDictionary dict) =>
        Volatile.Read(ref dict.CachedEnglishConnections) ?? CreateCached(dict);

    private static EnglishConnections CreateCached(SystemDictionary dict)
    {
        var built = new EnglishConnections(dict);
        return Interlocked.CompareExchange(ref dict.CachedEnglishConnections, built, null) ?? built;
    }

    /// <summary>An English word after a word with this right side.</summary>
    public int Before(int right) => _before[right];

    /// <summary>A word with this left side after an English word.</summary>
    public int After(int left) => _after[left];
}
