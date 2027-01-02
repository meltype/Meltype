// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

namespace Meltype.Detection;

/// <summary>
/// Segment 1 回分の units の、原文・かなの連結と各単位の位置。Unreadable は、ローマ字として読めなかった英字の単位 (zoom の m) の数の累積。
/// </summary>
internal sealed record Prepared(int[] Unreadable, string Raw, int[] RawOffsets, string Kana, int[] KanaOffsets)
{
    /// <summary>
    /// かなのすぐ後ろに続く w の単位 (きた|w|w): 笑いとして w のまま残したもの。ローマ字として読めなかった英字 (zoom の m) とは違うので、
    /// 英単語の根拠にしない (kiyagat|ta|w の ta + w を英単語 taw にしていた)。
    /// </summary>
    private static bool IsLaughter(IReadOnlyList<CompositionUnit> units, int k)
    {
        var i = k;
        while (i >= 0 && units[i].Raw is "w" or "W" && units[i].Kana == units[i].Raw) i--;
        if (i == k || i < 0 || units[i].Kana is not [var kana, ..] || kana is < 'ぁ' or > 'ヺ') return false;
        for (var j = k + 1; j < units.Count; j++)
        {
            var r = units[j].Raw;
            if (r.Length == 0 || !char.IsAsciiLetter(r[0])) break;
            if (r is not ("w" or "W")) return false;
        }
        return true;
    }

    /// <summary>この Segment 呼び出しの units で、原文の連結と位置を用意する (Segment の先頭で必ず呼ぶ)。</summary>
    public static Prepared Of(IReadOnlyList<CompositionUnit> units)
    {
        var count = units.Count;
        var unreadable = new int[count + 1];
        var rawOffsets = new int[count + 1];
        var kanaOffsets = new int[count + 1];
        var rawLen = 0;
        var kanaLen = 0;
        for (var i = 0; i < count; i++)
        {
            var unit = units[i];
            unreadable[i + 1] = unreadable[i] + (unit is { Raw.Length: 1 } && unit.Kana == unit.Raw &&
                char.IsAsciiLetter(unit.Raw[0]) && !IsLaughter(units, i) ? 1 : 0);
            rawOffsets[i] = rawLen;
            rawLen += unit.Raw.Length;
            kanaOffsets[i] = kanaLen;
            kanaLen += unit.Kana.Length;
        }
        rawOffsets[count] = rawLen;
        kanaOffsets[count] = kanaLen;
        var raw = string.Create(rawLen, units, static (dst, src) =>
        {
            var pos = 0;
            for (var i = 0; i < src.Count; i++)
            {
                var s = src[i].Raw;
                s.CopyTo(dst[pos..]);
                pos += s.Length;
            }
        });
        var kana = string.Create(kanaLen, units, static (dst, src) =>
        {
            var pos = 0;
            for (var i = 0; i < src.Count; i++)
            {
                var s = src[i].Kana;
                s.CopyTo(dst[pos..]);
                pos += s.Length;
            }
        });
        return new Prepared(unreadable, raw, rawOffsets, kana, kanaOffsets);
    }

    /// <summary>start 番目から end 番目の手前までの単位のかな。</summary>
    public string KanaRange(int start, int end) => Kana[KanaOffsets[start]..KanaOffsets[end]];

    /// <summary>start 番目から end 番目の手前までの単位の原文。</summary>
    public string RawRange(int start, int end) => Raw[RawOffsets[start]..RawOffsets[end]];
}
