// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Frozen;

namespace Meltype.Detection;

/// <summary>
/// 空白で区切って書く名前 (Google Chrome・Visual Studio Code) の、2 語目より後ろの語の表記。
/// 英単語の後ろの Space は前の語を確定するので、名前の全体を 1 つの入力として見ることがない。確定した語から、続きの語を引く。
/// </summary>
internal sealed class SpacedNames
{
    public static readonly SpacedNames Empty = new([]);

    /// <summary>「前の語までの表記 + 空白 + 小文字の語」(Visual Studio code) → その語の表記 (Code)。</summary>
    private readonly FrozenDictionary<string, string> _next;
    private readonly int _longest;

    public SpacedNames(IEnumerable<string> names)
    {
        var next = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            for (var space = name.IndexOf(' '); space >= 0; space = name.IndexOf(' ', space + 1))
            {
                var end = name.IndexOf(' ', space + 1);
                var word = end < 0 ? name[(space + 1)..] : name[(space + 1)..end];
                next.TryAdd(name[..(space + 1)] + word.ToLowerInvariant(), word);
            }
        }
        _next = next.ToFrozenDictionary(StringComparer.Ordinal);
        _longest = next.Keys.Select(k => k.Length).DefaultIfEmpty().Max();
    }

    /// <summary>
    /// before の末尾が名前の途中なら、続きの小文字の語 lower の表記。
    /// before は表記のとおりのときだけ当てる: 小文字で確定した語 (visual) の後ろだけを大文字にすると、表記がそろわない (visual Studio)。
    /// </summary>
    public string? Continued(ReadOnlySpan<char> before, ReadOnlySpan<char> lower)
    {
        if (before is not [.., ' ']) return null;
        var lookup = _next.GetAlternateLookup<ReadOnlySpan<char>>();
        var tail = string.Concat(before[Math.Max(0, before.Length - _longest)..], lower);
        // 名前の頭は語の頭 (MyGoogle chrome は当てない)。切り詰めた頭は、語の途中かが分からないので見ない
        for (var start = tail.Length - lower.Length - 1; start >= 0; start--)
        {
            if (start > 0 ? char.IsAsciiLetterOrDigit(tail[start - 1]) : before.Length > _longest) continue;
            if (lookup.TryGetValue(tail.AsSpan(start), out var word)) return word;
        }
        return null;
    }
}
