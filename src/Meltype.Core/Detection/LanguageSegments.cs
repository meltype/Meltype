// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Buffers;
using MeltCore.Detection;

namespace Meltype.Detection;

/// <summary>打った文字を日英の語に分けたもの (<see cref="KeyReading"/>) を、変換ボックスの区間にする。</summary>
/// <param name="units">打った文字を読んだ単位。読みはここから取る。</param>
/// <param name="pending">単位の後ろの、入力途中の子音。</param>
/// <param name="conditions">英文の続きか・英単語の後ろの , . の扱い。</param>
internal readonly ref struct LanguageSegments(Prepared units, string pending, LanguageDetector detector, SegmentConditions conditions)
{
    private static readonly SearchValues<char> Letters = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");

    private readonly string _text = pending.Length == 0 ? units.Raw : units.Raw + pending;

    /// <summary>
    /// 英語の語は 1 つずつの区間、続く日本語・数字・記号・空白はまとめて 1 つの区間にする。
    /// 入力途中の子音は、最後の日本語の区間の Raw には入れて Kana には入れない (表示・変換のときに読みを足す)。
    /// </summary>
    public List<CompositionSegment> Of(KeyReading reading)
    {
        var segments = new List<CompositionSegment>();
        var words = reading.Words;
        // 日本語を英字で打ったか。英字だけの入力 (Hello!) の記号は英文の記号とみなす
        var japanese = false;
        for (int i = 0, next; i < words.Count; i = next)
        {
            next = i + 1;
            var start = words[i].Start;
            if (IsEnglish(words[i]))
            {
                var raw = _text[start..words[i].End];
                // - でつないだ英単語 (e-mail・lo-fi) は 1 語
                if ((words[i].IsHyphen || i > 0 && words[i - 1].IsHyphen) && segments is [.., { IsEnglish: true } last]) segments[^1] = last with { Raw = last.Raw + raw };
                else segments.Add(new CompositionSegment(true, "", raw));
                continue;
            }
            if (words[i].Reading is { } withLetters)
            {
                // 英字の入った読みの語 (みとうjr → 未踏ジュニア) は、語の読みをそのまま使う
                AddJapanese(segments, withLetters[..^Math.Max(0, words[i].End - units.Raw.Length)], _text[start..words[i].End]);
                continue;
            }
            // 続く語はまとめて読む。っ は次の語の最初の子音で打つ (kikaet|ta) ので、1 語ずつでは読めない
            var isLiteral = words[i].Kind == SpanKind.Literal;
            while (next < words.Count && words[next].Kind == SpanKind.Literal == isLiteral && words[next].Reading is null && !IsEnglish(words[next])) next++;
            var end = words[next - 1].End;
            if (!isLiteral)
            {
                japanese |= HasLetters(_text.AsSpan(start, end - start));
                List<int>? loneNs = null;
                if (!conditions.KeepUnitReadings)
                {
                    for (int k = i; k < next; k++)
                    {
                        if (words[k].LoneNs.Count == 0) continue;
                        loneNs ??= [];
                        for (int m = 0; m < words[k].LoneNs.Count; m++) loneNs.Add(words[k].LoneNs[m]);
                    }
                }
                AddJapanese(segments, Kana(start, end, loneNs), _text[start..end]);
                continue;
            }
            // 記号は、打鍵で 1 つの単位にしたもの (/// → …) ごとに見る
            for (int at = start, unit; at < end; at = unit)
            {
                unit = UnitEnd(at) is var stop and >= 0 && stop <= end ? stop : at + 1;
                AddLiteral(segments, at, unit, keepsSymbols: !japanese);
            }
        }
        return segments.Count > 0 ? segments : [new CompositionSegment(false, "", _text)];
    }

    /// <summary>英字のまま見せる語か。変換した表記が打った英字と同じ語 (fanza → ふぁんざ → FANZA) も、英字で打った語。</summary>
    private bool IsEnglish(KeyWord word) => word.Kind switch
    {
        SpanKind.English or SpanKind.Verbatim => !word.IsLaughter,
        SpanKind.Japanese => _text.AsSpan(word.Start, word.End - word.Start) is var raw && HasLetters(raw) && raw.Equals(word.Surface, StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    private static bool HasLetters(ReadOnlySpan<char> text) => text.IndexOfAny(Letters) >= 0;

    /// <summary>at から始まる単位の終わり。at が単位の境目でなければ -1。</summary>
    private int UnitEnd(int at) => Array.BinarySearch(units.RawOffsets, at) is var unit and >= 0 && unit + 1 < units.RawOffsets.Length ? units.RawOffsets[unit + 1] : -1;

    private static void AddJapanese(List<CompositionSegment> segments, string kana, string raw)
    {
        if (segments is [.., { IsEnglish: false } last]) segments[^1] = last with { Kana = last.Kana + kana, Raw = last.Raw + raw };
        else segments.Add(new CompositionSegment(false, kana, raw));
    }

    /// <summary>数字・記号。英文の中の記号 (Hello!) は半角の英語の区間にする。</summary>
    private void AddLiteral(List<CompositionSegment> segments, int start, int end, bool keepsSymbols)
    {
        var afterEnglish = segments.Count > 0 ? segments[^1].IsEnglish : conditions.AfterEnglish;
        if (keepsSymbols && afterEnglish && end == start + 1 && IsAsciiSymbol(_text[start]) && KeepsPunctuation(start))
            segments.Add(new CompositionSegment(true, "", _text[start..end]));
        else AddJapanese(segments, Kana(start, end, loneNs: null), _text[start..end]);
    }

    /// <summary>英文の中では半角のままにする記号。[ ] は日本語の入力では「」なので含めない (英単語の後ろでも「」: bot「Thinking」)。</summary>
    private static bool IsAsciiSymbol(char c) => c is >= '!' and <= '~' && !char.IsAsciiLetterOrDigit(c) && c is not ('[' or ']');

    /// <summary>英単語のすぐ後ろの , . を半角のままにするか。すぐ後ろに英数字が続く . は、語の中の区切り。</summary>
    private bool KeepsPunctuation(int at) =>
        _text[at] is not (',' or '.') || !conditions.PunctuateAfterEnglish || _text[at] == '.' && at + 1 < _text.Length && char.IsAsciiLetterOrDigit(_text[at + 1]);

    /// <summary>
    /// [start, end) の読み。単位の境目どうしなら単位の読み。単位の途中 (commit|suru の つ) で分けたときと、単位と違う n を ん と読むとき
    /// (単位は たん|い、読みは たん|に) は、打った文字を読み直す。
    /// </summary>
    private string Kana(int start, int end, List<int>? loneNs)
    {
        end = Math.Min(end, units.Raw.Length);
        if (start >= end) return "";
        var (first, last) = (Array.BinarySearch(units.RawOffsets, start), Array.BinarySearch(units.RawOffsets, end));
        if (first >= 0 && last >= 0 && MatchesLoneNs(first, last, loneNs)) return units.KanaRange(first, last);
        // 単位の途中で終わるのは、後ろの語が英語か、ん を n 1 つで打ったとき (hon|note)
        if (loneNs is null || loneNs.Count == 0) return detector.Romaji.ToKana(_text.AsSpan(start, end - start));
        Span<int> from = loneNs.Count <= 32 ? stackalloc int[loneNs.Count] : new int[loneNs.Count];
        for (var i = 0; i < from.Length; i++) from[i] = loneNs[i] - start;
        return detector.Romaji.Convert(_text.AsSpan(start, end - start), flush: true, from).Kana;
    }

    /// <summary>単位 [first, last) の、次のキーと合わせて読めるのに 1 つで ん にした n の位置が、loneNs と同じか (並びを作らずに比べる)。</summary>
    private bool MatchesLoneNs(int first, int last, List<int>? loneNs)
    {
        var count = loneNs?.Count ?? 0;
        var next = 0;
        for (var i = first; i < last; i++)
        {
            if (!IsLoneN(i)) continue;
            if (next >= count || loneNs![next] != units.RawOffsets[i]) return false;
            next++;
        }
        return next == count;
    }

    /// <summary>単位 i が、次のキーと合わせて読めるのに 1 つで ん にした n か。</summary>
    private bool IsLoneN(int i) =>
        units.RawRange(i, i + 1) is "n" or "N" && units.RawOffsets[i + 1] < units.Raw.Length && units.Raw[units.RawOffsets[i + 1]] is 'n' or 'N' or 'y' or 'Y';
}
