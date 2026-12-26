// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Text.RegularExpressions;
using Meltype.Notation;
using static Meltype.Libraries.Chars.TextChars;

namespace Meltype.Conversion;

/// <summary>
/// 3 つ以上続けて打った / . , を、変換するときに … ... ,,, にする。変換エンジンには頼まない。
/// 打ったキーの読みは打った数の / 。 、 (数字・英語の後ろでは . ,) のままなので、ライブ変換が OFF なら、変換するまで別の文字にならない (#3606)。
/// </summary>
internal static partial class RepeatedMarks
{
    /// <summary>読み kana を、続けて打った記号とほかの部分に分ける。</summary>
    internal static IEnumerable<string> Split(string kana) => Runs().Split(kana).Where(part => part.Length > 0);

    internal static bool Is(string part) => Runs().IsMatch(part);

    /// <summary>続けて打った記号 run の文節。最初の候補は … (/ 3 個ごとに 1 つ増やす: #495)・打った . ,。</summary>
    internal static Clause.Japanese Clause(string run, ConversionEnv env)
    {
        var (comma, period) = Punctuation.Marks(env.Settings.Punctuation);
        IEnumerable<string> UserWords(string reading) => env.Sources.UserDictionary?.Lookup(reading) ?? [];
        // . , の文節の読みは打った文字にする。読みが 。 、 だけの文節は、表示するときに句読点に戻される (EngineClauses.WithSymbolWidths)
        return run[0] switch
        {
            '/' => new(run, ClauseCandidates.Distinct([.. UserWords(run), new string('…', (run.Length + 2) / 3), new string('・', run.Length), run, ToFullWidth(run)]))
            {
                // Mozc は最後の / だけを変換した候補 (//➗️) を返す
                EngineCandidates = [],
            },
            '。' or '.' => Marks('.', period),
            '、' or ',' => Marks(',', comma),
            _ => throw new ArgumentException($"続けて打った記号でない: {run}", nameof(run)),
        };

        Clause.Japanese Marks(char typed, char mark)
        {
            var reading = new string(typed, run.Length);
            // 候補は確定するときに句読点の設定を当てないので、ここで設定の句読点にする
            return new(reading, ClauseCandidates.Distinct([.. UserWords(reading), reading, .. env.Sources.Candidates?.Lookup(reading) ?? [], new string(mark, run.Length), ToFullWidth(reading)]));
        }
    }

    // : の後ろの / は URL (file:///)
    [GeneratedRegex("((?<!:)/{3,}|。{3,}|、{3,}|\\.{3,}|,{3,})")]
    private static partial Regex Runs();
}
