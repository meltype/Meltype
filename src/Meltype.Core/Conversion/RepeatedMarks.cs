// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Text.RegularExpressions;
using Meltype.Config;
using Meltype.Notation;
using static Meltype.Libraries.Chars.TextChars;

namespace Meltype.Conversion;

/// <summary>
/// 続けて打った記号 (設定「記号の合成」の表の行と、3 つ以上続けた . ,) を、変換するときに 1 つの文節にする。変換エンジンには頼まない。
/// 打ったキーの読みは打った数の記号 (, . は 、 。。数字の後ろでは , .) のままなので、ライブ変換が OFF なら、変換するまで別の文字にならない (#3606)。
/// </summary>
internal static partial class RepeatedMarks
{
    /// <summary>読み kana を、続けて打った記号とほかの部分に分ける。</summary>
    internal static IEnumerable<string> Split(string kana, LigatureStyle style) =>
        Runs().Split(kana).Where(part => part.Length > 0).SelectMany(part => Runs().IsMatch(part) ? [part] : Ligatures.Split(part, style));

    internal static bool Is(string part) => Runs().IsMatch(part) || Ligatures.Is(part);

    /// <summary>続けて打った記号 run の文節。最初の候補は設定の字で、設定が関わらない記号なら打ったまま。ほかの設定の字も候補に出す。</summary>
    internal static Clause Clause(string run, CompositionTextState text, ConversionEnv env)
    {
        // 文節の読みは打った文字にする。読みが 。 、 だけの文節は、表示するときに句読点に戻される (EngineClauses.WithSymbolWidths)
        var typed = run.Replace('。', '.').Replace('、', ',');
        var (comma, period) = Punctuation.Marks(env.Settings.Punctuation);
        // 候補は確定するときに句読点の設定を当てないので、ここで設定の句読点にする
        string? marks = typed[0] switch
        {
            '/' => new string('・', typed.Length),
            '.' => new string(period, typed.Length),
            ',' => new string(comma, typed.Length),
            _ => null,
        };
        var clause = new Clause.Japanese(typed, ClauseCandidates.Distinct([.. env.Sources.UserDictionary?.Lookup(typed) ?? [], .. new[] { Ligatures.Form(typed, text.Options.Ligatures) }.OfType<string>(), typed,
            .. Ligatures.Forms(typed), .. env.Sources.Candidates?.Lookup(typed) ?? [], .. new[] { marks }.OfType<string>(), ToFullWidth(typed)]));
        // 変換エンジンは打ったままの /// を候補に返し、・・・ より前に並ぶ
        if (typed[0] == '/') clause = clause with { EngineCandidates = [] };
        return EngineClauses.PreferLearned(text, env, clause, typed);
    }

    [GeneratedRegex("(。{3,}|、{3,}|\\.{3,}|,{3,})")]
    private static partial Regex Runs();
}
