// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Text;

namespace MeltCore.Text;

/// <summary>Character class helpers and conversions between hiragana, katakana and widths.</summary>
public static class Kana
{
    public static bool IsHiragana(char c) => c is >= '\u3041' and <= '\u3096' || c is 'ー' or 'ゝ' or 'ゞ' or 'ゔ';
    public static bool IsKatakana(char c) => c is >= '\u30A1' and <= '\u30FA' || c is 'ー' or 'ヽ' or 'ヾ';
    public static bool IsHalfWidthKatakana(char c) => c is >= '\uFF66' and <= '\uFF9F';
    public static bool IsKana(char c) => IsHiragana(c) || IsKatakana(c);
    public static bool IsKanji(char c) => c is >= '\u4E00' and <= '\u9FFF' || c is >= '\u3400' and <= '\u4DBF' || c is '々' or '〆' or 'ヶ' || char.IsSurrogate(c);
    public static bool IsAsciiLetter(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z';
    public static bool IsAsciiDigit(char c) => c is >= '0' and <= '9';

    public static bool IsAllHiragana(ReadOnlySpan<char> s)
    {
        if (s.IsEmpty) return false;
        ref ushort start = ref Unsafe.As<char, ushort>(ref MemoryMarshal.GetReference(s));
        nuint i = 0, len = (nuint)s.Length;
        if (Vector256.IsHardwareAccelerated && len >= (nuint)Vector256<ushort>.Count)
        {
            var min = Vector256.Create((ushort)0x3041);
            var range = Vector256.Create((ushort)(0x3096 - 0x3041));
            var repMin = Vector256.Create((ushort)0x309D);
            var repRange = Vector256.Create((ushort)1);
            var longMark = Vector256.Create((ushort)'ー');
            nuint step = (nuint)Vector256<ushort>.Count;
            for (; i <= len - step; i += step)
            {
                var v = Vector256.LoadUnsafe(ref start, i);
                var ok = Vector256.LessThanOrEqual(v - min, range)
                    | Vector256.LessThanOrEqual(v - repMin, repRange)
                    | Vector256.Equals(v, longMark);
                if (!Vector256.EqualsAll(ok, Vector256<ushort>.AllBitsSet)) return false;
            }
        }
        if (Vector128.IsHardwareAccelerated && len - i >= (nuint)Vector128<ushort>.Count)
        {
            var min = Vector128.Create((ushort)0x3041);
            var range = Vector128.Create((ushort)(0x3096 - 0x3041));
            var repMin = Vector128.Create((ushort)0x309D);
            var repRange = Vector128.Create((ushort)1);
            var longMark = Vector128.Create((ushort)'ー');
            nuint step = (nuint)Vector128<ushort>.Count;
            for (; i <= len - step; i += step)
            {
                var v = Vector128.LoadUnsafe(ref start, i);
                var ok = Vector128.LessThanOrEqual(v - min, range)
                    | Vector128.LessThanOrEqual(v - repMin, repRange)
                    | Vector128.Equals(v, longMark);
                if (!Vector128.EqualsAll(ok, Vector128<ushort>.AllBitsSet)) return false;
            }
        }
        for (; i < len; i++)
            if (!IsHiragana((char)Unsafe.Add(ref start, i))) return false;
        return true;
    }

    public static bool IsAllKatakana(ReadOnlySpan<char> s)
    {
        if (s.IsEmpty) return false;
        ref ushort start = ref Unsafe.As<char, ushort>(ref MemoryMarshal.GetReference(s));
        nuint i = 0, len = (nuint)s.Length;
        if (Vector256.IsHardwareAccelerated && len >= (nuint)Vector256<ushort>.Count)
        {
            var min = Vector256.Create((ushort)0x30A1);
            var range = Vector256.Create((ushort)(0x30FA - 0x30A1));
            // 'ー' (U+30FC), 'ヽ' (U+30FD), 'ヾ' (U+30FE) are contiguous.
            var extMin = Vector256.Create((ushort)0x30FC);
            var extRange = Vector256.Create((ushort)2);
            nuint step = (nuint)Vector256<ushort>.Count;
            for (; i <= len - step; i += step)
            {
                var v = Vector256.LoadUnsafe(ref start, i);
                var ok = Vector256.LessThanOrEqual(v - min, range)
                    | Vector256.LessThanOrEqual(v - extMin, extRange);
                if (!Vector256.EqualsAll(ok, Vector256<ushort>.AllBitsSet)) return false;
            }
        }
        if (Vector128.IsHardwareAccelerated && len - i >= (nuint)Vector128<ushort>.Count)
        {
            var min = Vector128.Create((ushort)0x30A1);
            var range = Vector128.Create((ushort)(0x30FA - 0x30A1));
            var extMin = Vector128.Create((ushort)0x30FC);
            var extRange = Vector128.Create((ushort)2);
            nuint step = (nuint)Vector128<ushort>.Count;
            for (; i <= len - step; i += step)
            {
                var v = Vector128.LoadUnsafe(ref start, i);
                var ok = Vector128.LessThanOrEqual(v - min, range)
                    | Vector128.LessThanOrEqual(v - extMin, extRange);
                if (!Vector128.EqualsAll(ok, Vector128<ushort>.AllBitsSet)) return false;
            }
        }
        for (; i < len; i++)
            if (!IsKatakana((char)Unsafe.Add(ref start, i))) return false;
        return true;
    }

    public static unsafe string ToKatakana(ReadOnlySpan<char> s)
    {
        if (s.IsEmpty) return "";
        fixed (char* src = s)
        {
            return string.Create(s.Length, (nint)src, static (dst, ptr) =>
                ToKatakana(new ReadOnlySpan<char>((char*)ptr, dst.Length), dst));
        }
    }

    internal static void ToKatakana(ReadOnlySpan<char> source, Span<char> destination)
    {
        ref ushort srcRef = ref Unsafe.As<char, ushort>(ref MemoryMarshal.GetReference(source));
        ref ushort dstRef = ref Unsafe.As<char, ushort>(ref MemoryMarshal.GetReference(destination));
        nuint i = 0, len = (nuint)source.Length;
        if (Vector256.IsHardwareAccelerated && len >= (nuint)Vector256<ushort>.Count)
        {
            var min = Vector256.Create((ushort)0x3041);
            var range = Vector256.Create((ushort)(0x3096 - 0x3041));
            var repMin = Vector256.Create((ushort)0x309D);
            var repRange = Vector256.Create((ushort)1);
            var delta = Vector256.Create((ushort)0x60);
            nuint step = (nuint)Vector256<ushort>.Count;
            for (; i <= len - step; i += step)
            {
                var v = Vector256.LoadUnsafe(ref srcRef, i);
                var mask = Vector256.LessThanOrEqual(v - min, range)
                    | Vector256.LessThanOrEqual(v - repMin, repRange);
                (v + (mask & delta)).StoreUnsafe(ref dstRef, i);
            }
        }
        if (Vector128.IsHardwareAccelerated && len - i >= (nuint)Vector128<ushort>.Count)
        {
            var min = Vector128.Create((ushort)0x3041);
            var range = Vector128.Create((ushort)(0x3096 - 0x3041));
            var repMin = Vector128.Create((ushort)0x309D);
            var repRange = Vector128.Create((ushort)1);
            var delta = Vector128.Create((ushort)0x60);
            nuint step = (nuint)Vector128<ushort>.Count;
            for (; i <= len - step; i += step)
            {
                var v = Vector128.LoadUnsafe(ref srcRef, i);
                var mask = Vector128.LessThanOrEqual(v - min, range)
                    | Vector128.LessThanOrEqual(v - repMin, repRange);
                (v + (mask & delta)).StoreUnsafe(ref dstRef, i);
            }
        }
        for (; i < len; i++)
        {
            char c = (char)Unsafe.Add(ref srcRef, i);
            Unsafe.Add(ref dstRef, i) = c is >= '\u3041' and <= '\u3096' or 'ゝ' or 'ゞ' ? (char)(c + 0x60) : c;
        }
    }

    public static char ToHiragana(char c) => c is >= '\u30A1' and <= '\u30F6' ? (char)(c - 0x60) : c;

    public static unsafe string ToHiragana(ReadOnlySpan<char> s)
    {
        if (s.IsEmpty) return "";
        fixed (char* src = s)
        {
            return string.Create(s.Length, (nint)src, static (dst, ptr) =>
                ToHiragana(new ReadOnlySpan<char>((char*)ptr, dst.Length), dst));
        }
    }

    internal static void ToHiragana(ReadOnlySpan<char> source, Span<char> destination)
    {
        ref ushort srcRef = ref Unsafe.As<char, ushort>(ref MemoryMarshal.GetReference(source));
        ref ushort dstRef = ref Unsafe.As<char, ushort>(ref MemoryMarshal.GetReference(destination));
        nuint i = 0, len = (nuint)source.Length;
        if (Vector256.IsHardwareAccelerated && len >= (nuint)Vector256<ushort>.Count)
        {
            var min = Vector256.Create((ushort)0x30A1);
            var range = Vector256.Create((ushort)(0x30F6 - 0x30A1));
            var repMin = Vector256.Create((ushort)0x30FD);
            var repRange = Vector256.Create((ushort)1);
            var halfMin = Vector256.Create((ushort)0xFF61);
            var halfRange = Vector256.Create((ushort)(0xFF9F - 0xFF61));
            var delta = Vector256.Create((ushort)0x60);
            nuint step = (nuint)Vector256<ushort>.Count;
            for (; i <= len - step; i += step)
            {
                var v = Vector256.LoadUnsafe(ref srcRef, i);
                var hasHalf = Vector256.LessThanOrEqual(v - halfMin, halfRange);
                if (!Vector256.EqualsAll(hasHalf, Vector256<ushort>.Zero))
                {
                    for (nuint k = i; k < i + step; k++)
                        Unsafe.Add(ref dstRef, k) = ToHiraganaChar((char)Unsafe.Add(ref srcRef, k));
                }
                else
                {
                    var mask = Vector256.LessThanOrEqual(v - min, range)
                        | Vector256.LessThanOrEqual(v - repMin, repRange);
                    (v - (mask & delta)).StoreUnsafe(ref dstRef, i);
                }
            }
        }
        if (Vector128.IsHardwareAccelerated && len - i >= (nuint)Vector128<ushort>.Count)
        {
            var min = Vector128.Create((ushort)0x30A1);
            var range = Vector128.Create((ushort)(0x30F6 - 0x30A1));
            var repMin = Vector128.Create((ushort)0x30FD);
            var repRange = Vector128.Create((ushort)1);
            var halfMin = Vector128.Create((ushort)0xFF61);
            var halfRange = Vector128.Create((ushort)(0xFF9F - 0xFF61));
            var delta = Vector128.Create((ushort)0x60);
            nuint step = (nuint)Vector128<ushort>.Count;
            for (; i <= len - step; i += step)
            {
                var v = Vector128.LoadUnsafe(ref srcRef, i);
                var hasHalf = Vector128.LessThanOrEqual(v - halfMin, halfRange);
                if (!Vector128.EqualsAll(hasHalf, Vector128<ushort>.Zero))
                {
                    for (nuint k = i; k < i + step; k++)
                        Unsafe.Add(ref dstRef, k) = ToHiraganaChar((char)Unsafe.Add(ref srcRef, k));
                }
                else
                {
                    var mask = Vector128.LessThanOrEqual(v - min, range)
                        | Vector128.LessThanOrEqual(v - repMin, repRange);
                    (v - (mask & delta)).StoreUnsafe(ref dstRef, i);
                }
            }
        }
        for (; i < len; i++)
            Unsafe.Add(ref dstRef, i) = ToHiraganaChar((char)Unsafe.Add(ref srcRef, i));
    }

    // Matches single-char HalfToFullKatakana followed by ToHiragana without combining voiced marks across chars.
    private static char ToHiraganaChar(char c)
    {
        if (c is >= '\u30A1' and <= '\u30F6') return (char)(c - 0x60);
        if (c == 'ヽ') return 'ゝ';
        if (c == 'ヾ') return 'ゞ';
        if (c is >= '\uFF66' and <= '\uFF9D') return ToHiragana(FullKanaForHalf[c - 0xFF66]);
        return c switch
        {
            'ﾞ' => '゛',
            'ﾟ' => '゜',
            '｡' => '。',
            '｢' => '「',
            '｣' => '」',
            '､' => '、',
            '･' => '・',
            _ => c,
        };
    }

    private static readonly string FullKanaForHalf =
        "ヲァィゥェォャュョッーアイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワン";

    private const char HalfMapStart = '、';
    private static readonly string?[] FullToHalfKana = BuildFullToHalf();

    private static string?[] BuildFullToHalf()
    {
        var map = new string?['ヾ' - HalfMapStart + 1];
        for (int i = 0; i < FullKanaForHalf.Length; i++)
            map[FullKanaForHalf[i] - HalfMapStart] = ((char)(0xFF66 + i)).ToString();
        const string voiced = "ガギグゲゴザジズゼゾダヂヅデドバビブベボ";
        const string voicedBase = "カキクケコサシスセソタチツテトハヒフヘホ";
        for (int i = 0; i < voiced.Length; i++) map[voiced[i] - HalfMapStart] = map[voicedBase[i] - HalfMapStart] + "ﾞ";
        const string semi = "パピプペポ";
        const string semiBase = "ハヒフヘホ";
        for (int i = 0; i < semi.Length; i++) map[semi[i] - HalfMapStart] = map[semiBase[i] - HalfMapStart] + "ﾟ";
        map['ヴ' - HalfMapStart] = "ｳﾞ";
        map['ヮ' - HalfMapStart] = "ﾜ";
        map['ヵ' - HalfMapStart] = "ｶ";
        map['ヶ' - HalfMapStart] = "ｹ";
        map['ヰ' - HalfMapStart] = "ｲ";
        map['ヱ' - HalfMapStart] = "ｴ";
        map['ヷ' - HalfMapStart] = "ﾜﾞ";
        map['ヺ' - HalfMapStart] = "ｦﾞ";
        map['。' - HalfMapStart] = "｡";
        map['「' - HalfMapStart] = "｢";
        map['」' - HalfMapStart] = "｣";
        map[0] = "､";
        map['・' - HalfMapStart] = "･";
        map['゛' - HalfMapStart] = "ﾞ";
        map['゜' - HalfMapStart] = "ﾟ";
        return map;
    }

    public static string ToHalfWidthKatakana(ReadOnlySpan<char> s)
    {
        Span<char> buffer = s.Length <= 128 ? stackalloc char[s.Length * 2] : new char[checked(s.Length * 2)];
        int written = 0;
        foreach (char raw in s)
        {
            char c = raw is >= 'ぁ' and <= 'ゖ' or 'ゝ' or 'ゞ' ? (char)(raw + 0x60) : raw;
            int index = c - HalfMapStart;
            if ((uint)index < (uint)FullToHalfKana.Length && FullToHalfKana[index] is { } half)
            {
                buffer[written++] = half[0];
                if (half.Length == 2) buffer[written++] = half[1];
            }
            else buffer[written++] = ToHalfWidthChar(c);
        }
        return new string(buffer[..written]);
    }

    public static string HalfToFullKatakana(ReadOnlySpan<char> s)
    {
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c is >= '\uFF66' and <= '\uFF9D')
            {
                char full = FullKanaForHalf[c - 0xFF66];
                if (i + 1 < s.Length && s[i + 1] == 'ﾞ')
                {
                    if (full == 'ウ') { sb.Append('ヴ'); i++; continue; }
                    int idx = "カキクケコサシスセソタチツテトハヒフヘホ".IndexOf(full);
                    if (idx >= 0) { sb.Append("ガギグゲゴザジズゼゾダヂヅデドバビブベボ"[idx]); i++; continue; }
                }
                if (i + 1 < s.Length && s[i + 1] == 'ﾟ')
                {
                    int idx = "ハヒフヘホ".IndexOf(full);
                    if (idx >= 0) { sb.Append("パピプペポ"[idx]); i++; continue; }
                }
                sb.Append(full);
            }
            else if (c == 'ﾞ') sb.Append('゛');
            else if (c == 'ﾟ') sb.Append('゜');
            else if (c == '｡') sb.Append('。');
            else if (c == '｢') sb.Append('「');
            else if (c == '｣') sb.Append('」');
            else if (c == '､') sb.Append('、');
            else if (c == '･') sb.Append('・');
            else sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>ASCII printable to full width (Ａ, ０, ！ …). Space becomes the ideographic space.</summary>
    public static char ToFullWidthChar(char c) => c switch
    {
        ' ' => '\u3000',
        >= '!' and <= '~' => (char)(c + 0xFEE0),
        _ => c,
    };

    public static char ToHalfWidthChar(char c) => c switch
    {
        '\u3000' => ' ',
        >= '\uFF01' and <= '\uFF5E' => (char)(c - 0xFEE0),
        '”' or '“' => '"',
        '’' or '‘' => '\'',
        'ー' => '-',
        '。' => '.',
        '、' => ',',
        '「' => '[',
        '」' => ']',
        '・' => '/',
        _ => c,
    };

    public static string ToFullWidth(ReadOnlySpan<char> s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s) sb.Append(ToFullWidthChar(c));
        return sb.ToString();
    }

    public static string ToHalfWidth(ReadOnlySpan<char> s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s) sb.Append(c is >= '\uFF01' and <= '\uFF5E' or '\u3000' ? ToHalfWidthChar(c) : c);
        return sb.ToString();
    }

    /// <summary>Hiragana reading → romaji in Hepburn style, used for spelling lookups and displays.</summary>
    public static string ToRomaji(ReadOnlySpan<char> hiragana)
    {
        var sb = new StringBuilder(hiragana.Length * 2);
        var s = ToHiragana(hiragana);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == 'っ' && i + 1 < s.Length)
            {
                var next = RomajiOf(s, i + 1, out _);
                if (next.Length > 0 && char.IsAsciiLetter(next[0]) && "aiueo".IndexOf(next[0]) < 0)
                {
                    sb.Append(next.StartsWith("ch", StringComparison.Ordinal) ? 't' : next[0]);
                    continue;
                }
            }
            if (c == 'ー')
            {
                sb.Append('-');
                continue;
            }
            var r = RomajiOf(s, i, out int used);
            sb.Append(r);
            i += used - 1;
        }
        return sb.ToString();
    }

    private static readonly Dictionary<string, string> RomajiMap = BuildRomajiMap();

    private static Dictionary<string, string> BuildRomajiMap()
    {
        var m = new Dictionary<string, string>
        {
            ["あ"] = "a",
            ["い"] = "i",
            ["う"] = "u",
            ["え"] = "e",
            ["お"] = "o",
            ["か"] = "ka",
            ["き"] = "ki",
            ["く"] = "ku",
            ["け"] = "ke",
            ["こ"] = "ko",
            ["さ"] = "sa",
            ["し"] = "shi",
            ["す"] = "su",
            ["せ"] = "se",
            ["そ"] = "so",
            ["た"] = "ta",
            ["ち"] = "chi",
            ["つ"] = "tsu",
            ["て"] = "te",
            ["と"] = "to",
            ["な"] = "na",
            ["に"] = "ni",
            ["ぬ"] = "nu",
            ["ね"] = "ne",
            ["の"] = "no",
            ["は"] = "ha",
            ["ひ"] = "hi",
            ["ふ"] = "fu",
            ["へ"] = "he",
            ["ほ"] = "ho",
            ["ま"] = "ma",
            ["み"] = "mi",
            ["む"] = "mu",
            ["め"] = "me",
            ["も"] = "mo",
            ["や"] = "ya",
            ["ゆ"] = "yu",
            ["よ"] = "yo",
            ["ら"] = "ra",
            ["り"] = "ri",
            ["る"] = "ru",
            ["れ"] = "re",
            ["ろ"] = "ro",
            ["わ"] = "wa",
            ["ゐ"] = "wi",
            ["ゑ"] = "we",
            ["を"] = "wo",
            ["ん"] = "n",
            ["が"] = "ga",
            ["ぎ"] = "gi",
            ["ぐ"] = "gu",
            ["げ"] = "ge",
            ["ご"] = "go",
            ["ざ"] = "za",
            ["じ"] = "ji",
            ["ず"] = "zu",
            ["ぜ"] = "ze",
            ["ぞ"] = "zo",
            ["だ"] = "da",
            ["ぢ"] = "di",
            ["づ"] = "du",
            ["で"] = "de",
            ["ど"] = "do",
            ["ば"] = "ba",
            ["び"] = "bi",
            ["ぶ"] = "bu",
            ["べ"] = "be",
            ["ぼ"] = "bo",
            ["ぱ"] = "pa",
            ["ぴ"] = "pi",
            ["ぷ"] = "pu",
            ["ぺ"] = "pe",
            ["ぽ"] = "po",
            ["ぁ"] = "xa",
            ["ぃ"] = "xi",
            ["ぅ"] = "xu",
            ["ぇ"] = "xe",
            ["ぉ"] = "xo",
            ["ゃ"] = "xya",
            ["ゅ"] = "xyu",
            ["ょ"] = "xyo",
            ["っ"] = "xtsu",
            ["ゎ"] = "xwa",
            ["ゔ"] = "vu",
        };
        string[] yoonBase = ["き", "し", "ち", "に", "ひ", "み", "り", "ぎ", "じ", "ぢ", "び", "ぴ"];
        string[] yoonRoma = ["ky", "sh", "ch", "ny", "hy", "my", "ry", "gy", "j", "dy", "by", "py"];
        for (int i = 0; i < yoonBase.Length; i++)
        {
            m[yoonBase[i] + "ゃ"] = yoonRoma[i] + "a";
            m[yoonBase[i] + "ゅ"] = yoonRoma[i] + "u";
            m[yoonBase[i] + "ょ"] = yoonRoma[i] + "o";
        }
        m["しぇ"] = "she"; m["ちぇ"] = "che"; m["じぇ"] = "je";
        m["ふぁ"] = "fa"; m["ふぃ"] = "fi"; m["ふぇ"] = "fe"; m["ふぉ"] = "fo";
        m["てぃ"] = "thi"; m["でぃ"] = "dhi"; m["とぅ"] = "twu"; m["どぅ"] = "dwu";
        m["うぃ"] = "wi"; m["うぇ"] = "we"; m["うぉ"] = "who";
        m["ゔぁ"] = "va"; m["ゔぃ"] = "vi"; m["ゔぇ"] = "ve"; m["ゔぉ"] = "vo";
        m["つぁ"] = "tsa"; m["つぃ"] = "tsi"; m["つぇ"] = "tse"; m["つぉ"] = "tso";
        return m;
    }

    private static string RomajiOf(string s, int i, out int used)
    {
        if (i + 1 < s.Length && RomajiMap.TryGetValue(s.Substring(i, 2), out var two))
        {
            used = 2;
            return two;
        }
        used = 1;
        if (RomajiMap.TryGetValue(s[i].ToString(), out var one))
        {
            if (one == "n" && i + 1 < s.Length && "あいうえおやゆよな".Contains(s[i + 1])) return "n'";
            return one;
        }
        return s[i].ToString();
    }
}
