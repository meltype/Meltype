// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace Meltype.Libraries.Lexicon;

/// <summary>
/// タブ区切りの辞書を、本文と行の位置で保持する。行ごとの文字列は作らず、見出しをハッシュ表で引いて必要な欄を取り出す。
/// </summary>
internal sealed class PackedLines
{
    private readonly string _text;
    // 行の始まり (上位 24 ビット) と見出しの長さ (下位 8 ビット)。同じ見出しの行をまとめ、見出しもその中の行も本文の順。
    // 見出しを切り出すたびにタブを探さずに済む。
    private readonly ImmutableArray<int> _lines;
    private readonly HashIndex<int> _index; // 見出しごとの最初の行の番号 + 1

    private PackedLines(string text, int[] lines, int count)
    {
        (_text, _lines, Count) = (text, ImmutableCollectionsMarshal.AsImmutableArray(lines), count);
        var index = new HashIndex<int>.Builder(count);
        for (var k = 0; k < lines.Length; k += GroupAt(k).Count)
        {
            var key = Key(k);
            MaxKeyLength = Math.Max(MaxKeyLength, key.Length);
            index.Add(HashIndex.Of(key), k + 1);
        }
        _index = index.Build();
    }

    /// <summary>
    /// 意味・英訳辞書の本文から作る。空行と # で始まる行、タブ区切りで 3 欄に満たない行は飛ばす。
    /// </summary>
    public static PackedLines FromText(string text)
    {
        if (text.Length >= 1 << 24) throw new ArgumentException("本文が長すぎます。", nameof(text));
        var lines = new List<int>();
        foreach (var (at, line) in DictionarySource.ScanDataLines(text))
        {
            var keyLength = line.IndexOf('\t');
            if (keyLength < 0 || !line[(keyLength + 1)..].Contains('\t')) continue;
            if (keyLength >= 1 << 8) throw new ArgumentException("見出しが長すぎます。", nameof(text));
            lines.Add(at << 8 | keyLength);
        }
        ReadOnlySpan<char> Key(int line) => text.AsSpan(line >>> 8, line & 0xFF);

        // 見出しごとの最初の行を引きながら、離れた行にも同じ見出しがあるかを見る。
        // 起動のたびに読むので、並べ替えは離れた行があるときだけにする (組み込みの辞書は、同じ見出しの行を続けて書いてある)。
        var firsts = new HashIndex<int>.Builder(lines.Count);
        var order = new long[lines.Count]; // 見出しの最初の行の番号 (上位) と、行の番号 (下位)
        var (count, scattered) = (0, false);
        for (var k = 0; k < order.Length; k++)
        {
            var key = Key(lines[k]);
            var first = k;
            if (k > 0 && Key(lines[k - 1]).SequenceEqual(key)) first = (int)(order[k - 1] >> 32);
            else
            {
                var hash = HashIndex.Of(key);
                foreach (var found in firsts.Candidates(hash))
                {
                    if (!Key(lines[found - 1]).SequenceEqual(key)) continue;
                    (first, scattered) = (found - 1, true);
                    break;
                }
                if (first == k)
                {
                    firsts.Add(hash, k + 1);
                    count++;
                }
            }
            order[k] = (long)first << 32 | (uint)k;
        }
        if (!scattered) return new PackedLines(text, [.. lines], count);
        Array.Sort(order);
        return new PackedLines(text, Array.ConvertAll(order, line => lines[(int)line]), count);
    }

    /// <summary>見出しの数 (同じ見出しの行はまとめて 1 つ)。</summary>
    public int Count { get; }

    public int MaxKeyLength { get; }

    public int LineCount => _lines.Length;

    /// <summary>index 番目の行の見出し。</summary>
    public ReadOnlySpan<char> Key(int index) => _text.AsSpan(_lines[index] >>> 8, _lines[index] & 0xFF);

    private int Position(int index) => _lines[index] >>> 8;

    /// <summary>見出しが key の行の範囲 (最初の番号と数)。無ければ数が 0。</summary>
    public (int First, int Count) Find(ReadOnlySpan<char> key)
    {
        foreach (var k in _index.Candidates(HashIndex.Of(key)))
        {
            if (Key(k - 1).SequenceEqual(key)) return GroupAt(k - 1);
        }
        return default;
    }

    /// <summary>同じ見出しの先頭行 first から、その見出しの行の範囲を返す。</summary>
    public (int First, int Count) GroupAt(int first)
    {
        var key = Key(first);
        var last = first + 1;
        while (last < _lines.Length && Key(last).SequenceEqual(key)) last++;
        return (first, last - first);
    }

    /// <summary>
    /// index 番目の行の、タブで区切った n 番目 (1 から。見出しの次が 1) の欄 (行末の \r を除く)。無ければ空。
    /// 見出しの後から読むので、手前の欄だけを見るなら行の終わりまでは探さない。
    /// </summary>
    public ReadOnlySpan<char> Field(int index, int n)
    {
        // 見出しの後ろには必ずタブがある (3 欄に満たない行は FromText で飛ばしている)
        var rest = _text.AsSpan(Position(index) + Key(index).Length + 1);
        for (; n > 1; n--)
        {
            var end = rest.IndexOfAny('\t', '\n');
            if (end < 0 || rest[end] == '\n') return [];
            rest = rest[(end + 1)..];
        }
        var stop = rest.IndexOfAny('\t', '\n');
        return (stop < 0 ? rest : rest[..stop]).TrimEnd('\r');
    }
}
