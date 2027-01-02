// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace Meltype.Libraries.Chars;

/// <summary>
/// 絵文字・顔文字と記号の見分け。絵文字の辞書 (dictionaries/special/emoji*.txt) には 【 や → も入っている。
/// 記号か絵文字かは Unicode の既定の見せ方で決める: ⭐・❌ は絵文字、★・→・☀ は記号 (☀️ のように U+FE0F が付けば絵文字)。顔の ☹☺☻ は、既定では文字として見せるが絵文字とする。
/// </summary>
public static class EmojiChars
{
    /// <summary>U+FFFF までの、既定で絵文字として見せる文字 (Unicode の Emoji_Presentation) と ☹☺☻ の範囲。</summary>
    private static readonly ImmutableArray<(int First, int Last)> Presentation =
    [
        (0x231A, 0x231B), (0x23E9, 0x23EC), (0x23F0, 0x23F0), (0x23F3, 0x23F3), (0x25FD, 0x25FE), (0x2614, 0x2615), (0x2639, 0x263B), (0x2648, 0x2653),
        (0x267F, 0x267F), (0x2693, 0x2693), (0x26A1, 0x26A1), (0x26AA, 0x26AB), (0x26BD, 0x26BE), (0x26C4, 0x26C5), (0x26CE, 0x26CE),
        (0x26D4, 0x26D4), (0x26EA, 0x26EA), (0x26F2, 0x26F3), (0x26F5, 0x26F5), (0x26FA, 0x26FA), (0x26FD, 0x26FD), (0x2705, 0x2705),
        (0x270A, 0x270B), (0x2728, 0x2728), (0x274C, 0x274C), (0x274E, 0x274E), (0x2753, 0x2755), (0x2757, 0x2757), (0x2795, 0x2797),
        (0x27B0, 0x27B0), (0x27BF, 0x27BF), (0x2B1B, 0x2B1C), (0x2B50, 0x2B50), (0x2B55, 0x2B55),
    ];

    /// <summary>Mozc の語の辞書にある顔文字 (絵文字の辞書には無い)。</summary>
    public static bool IsMozcKaomoji(string text) => text is "><" or "川^▽^)";

    /// <summary>text が 1 つの絵文字か。</summary>
    public static bool IsEmoji(string text) =>
        text.Length > 0 && StringInfo.GetNextTextElementLength(text) == text.Length && text.EnumerateRunes().Any(IsEmojiRune);

    /// <summary>絵文字の辞書の text が顔文字か。1 文字の記号と、漢字のある (笑) は顔文字にしない。</summary>
    public static bool IsKaomoji(string text) =>
        StringInfo.GetNextTextElementLength(text) < text.Length && !text.Any(KanaChars.IsKanji);

    // U+200D は絵文字をつなぐ字、U+20E3 は 1️⃣ の囲み、U+FE0F は絵文字として見せる指定
    private static bool IsEmojiRune(Rune rune) =>
        rune.Value is 0x200D or 0x20E3 or 0xFE0F or (>= 0x1F000 and <= 0x1FAFF) || Presentation.Any(range => rune.Value >= range.First && rune.Value <= range.Last);
}
