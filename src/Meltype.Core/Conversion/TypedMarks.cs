// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Detection;

namespace Meltype.Conversion;

/// <summary>打った , . の役割。英語の区間と保護区間の中の , . は、役割によらず打ったままになる。</summary>
internal enum MarkRole
{
    /// <summary>小数点・桁区切り (1.5、1,000)。</summary>
    Number,

    /// <summary>3 つ以上続けて打った (... ,,,,)。打ったまま入り、句読点 (。。。 、、、、) は変換の候補に出す (RepeatedPeriodsConversion)。</summary>
    Ellipsis,

    /// <summary>英数字の名前の中の . (tetr.io)。</summary>
    Name,

    /// <summary>句読点。</summary>
    Punctuation,
}

/// <summary>
/// 打った , . の役割を、打ったもの全体から決める。単位 (<see cref="TypedText.Units"/>) は , . を打った文字のまま持ち、
/// 読みにするときに、ここで役割から文字を決める。
/// </summary>
internal static class TypedMarks
{
    /// <summary>読みを決めた単位の並び。halfWidth の単位 (語の頭の - /) は、打った半角のままにする。</summary>
    public static IReadOnlyList<CompositionUnit> Read(TypedText state, IReadOnlySet<int>? halfWidth = null)
    {
        if (halfWidth is null && state.CachedMarkedUnits is { } cached) return cached;
        var units = state.Units;
        var hasMark = false;
        for (var i = 0; i < units.Count; i++)
        {
            if (IsMark(units[i]))
            {
                hasMark = true;
                break;
            }
        }
        if (!hasMark && halfWidth is null)
        {
            state.CacheMarkedUnits(units);
            return units;
        }
        CompositionUnit[]? result = null;
        for (var i = 0; i < units.Count; i++)
        {
            var unit = units[i];
            CompositionUnit updated;
            if (IsMark(unit))
            {
                var kana = Text(RoleOf(state, state.Env, i), unit.Raw);
                if (kana == unit.Kana) continue;
                updated = unit with { Kana = kana };
            }
            else if (halfWidth is not null && halfWidth.Contains(i))
            {
                if (unit.Kana == unit.Raw) continue;
                updated = unit with { Kana = unit.Raw };
            }
            else
            {
                continue;
            }
            if (result is null)
            {
                result = new CompositionUnit[units.Count];
                for (var j = 0; j < i; j++) result[j] = units[j];
                for (var j = i + 1; j < units.Count; j++) result[j] = units[j];
            }
            result[i] = updated;
        }
        var resolved = result ?? units;
        if (halfWidth is null) state.CacheMarkedUnits(resolved);
        return resolved;
    }

    private static bool IsMark(CompositionUnit unit) => unit.Raw is "," or "." && unit.Kana == unit.Raw;

    private static string Text(MarkRole role, string raw) => role switch
    {
        // 続けた , は打ったまま (#2698: ,,,, が .... になっていた)
        MarkRole.Number or MarkRole.Name or MarkRole.Ellipsis => raw,
        // 読みでは設定によらず 、 。 (設定の句読点は文字列にするときに当てる)
        MarkRole.Punctuation => raw == "," ? "、" : "。",
        _ => throw new InvalidOperationException($"不明な MarkRole: {role}"),
    };

    private static MarkRole RoleOf(TypedText state, TextEnv env, int i)
    {
        var units = state.Units;
        var (start, end) = (i, i + 1);
        while (start > 0 && IsMark(units[start - 1])) start--;
        while (end < units.Count && IsMark(units[end])) end++;
        if (end - start >= 3) return MarkRole.Ellipsis;
        var next = NextChar(state, i);
        if (i > 0 && units[i - 1].Raw is [var previous] && char.IsAsciiDigit(previous))
        {
            // 数字の後の , は、次も数字なら桁区切り (1,000)、ほかの文字が続くか末尾なら読点 (x64、arm64・100、)。英文の続きの末尾は半角のまま (In 2020,)
            var number = units[i].Raw == "." || (next is { } after ? char.IsAsciiDigit(after) : env.Context().EndsWithEnglishAndSpace);
            return number ? MarkRole.Number : MarkRole.Punctuation;
        }
        return units[i].Raw == "." && next is { } c && char.IsAsciiLetterOrDigit(c) && JoinsName(units, i, env) ? MarkRole.Name : MarkRole.Punctuation;
    }

    /// <summary>i 番目の単位のすぐ後ろに打った文字。</summary>
    private static char? NextChar(TypedText state, int i)
    {
        if (i + 1 == state.Units.Count) return state.Pending.Length > 0 ? state.Pending[0] : null;
        var unit = state.Units[i + 1];
        return unit.Raw.Length > 0 ? unit.Raw[0] : null;
    }

    /// <summary>i 番目の記号 (. -) のすぐ前が、ドメイン名・略語の区切りとして記号を半角のまま続ける語か (tetr.io、J-core)。</summary>
    public static bool JoinsName(IReadOnlyList<CompositionUnit> units, int i, TextEnv env)
    {
        var start = i;
        while (start > 0 && IsAsciiAlphanumeric(units[start - 1].Raw)) start--;
        if (start == i) return false;
        var length = 0;
        for (var k = start; k < i; k++) length += units[k].Raw.Length;
        Span<char> wordBuf = length <= 128 ? stackalloc char[length] : new char[length];
        Span<char> lowerBuf = length <= 128 ? stackalloc char[length] : new char[length];
        var pos = 0;
        var hasUpper = false;
        var acronym = true;
        for (var k = start; k < i; k++)
        {
            var raw = units[k].Raw;
            for (var m = 0; m < raw.Length; m++)
            {
                var c = raw[m];
                wordBuf[pos] = c;
                if (char.IsAsciiLetterUpper(c))
                {
                    hasUpper = true;
                    lowerBuf[pos] = (char)(c + 32);
                }
                else
                {
                    lowerBuf[pos] = c;
                    if (!char.IsAsciiDigit(c)) acronym = false;
                }
                pos++;
            }
        }
        if (hasUpper && acronym) return true;
        var readable = env.Detector.Romaji.IsValidFragment(lowerBuf);
        if (length >= 3 && !readable && env.Detector.Words.IsKnownEnglishWord(env.LearnedLanguages, new string(wordBuf))) return true;
        if (units[i].Raw == "-" && !hasUpper && readable) return false;
        return wordBuf.ContainsAnyExceptInRange('\0', '\x7f')
            ? env.Detector.ProperNouns.Contains(new string(wordBuf).ToLowerInvariant())
            : env.Detector.ProperNouns.Contains(lowerBuf);
    }

    private static bool IsAsciiAlphanumeric(string text)
    {
        if (text.Length == 0) return false;
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsAsciiLetterOrDigit(text[i])) return false;
        }
        return true;
    }
}
