// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Config;
using Meltype.Detection;
using Meltype.Notation;

namespace Meltype.Conversion;

/// <summary>打ったものを読んだ単位の中の、設定「記号の合成」で字が変わる記号。</summary>
internal static class LigatureUnits
{
    /// <summary>字が変わる記号 Row と、その始めの単位の番号 Unit (記号は 1 つが 1 単位)。</summary>
    public static IEnumerable<(int Unit, string Row)> Find(IReadOnlyList<CompositionUnit> units, LigatureStyle style)
    {
        if (style == LigatureStyle.Off) yield break;
        for (var i = 0; i < units.Count; i++)
        {
            var start = i;
            while (i < units.Count && IsSymbol(units[i])) i++;
            if (i == start) continue;
            var found = InRun(units, style, start, i);
            // さーばー--> のように分けられない並びは、頭の - を長音とみて、残りを分ける
            if (found.Count == 0 && units[start].Kana == "ー") found = InRun(units, style, start + 1, i);
            foreach (var ligature in found) yield return ligature;
        }
    }

    private static List<(int Unit, string Row)> InRun(IReadOnlyList<CompositionUnit> units, LigatureStyle style, int start, int end) =>
        [.. Ligatures.Find(string.Concat(units.Skip(start).Take(end - start).Select(unit => unit.Raw)), style, end < units.Count ? units[end].Raw[0] : null)
            .Select(found => (Unit: start + found.Start, found.Row))
            // 欧文の – は、かなの後ろでは長音のまま (すごーーい)
            .Where(found => Ligatures.Form(found.Row, style) is not null &&
                !(style == LigatureStyle.Western && units[found.Unit].Kana == "ー" && found.Row.All(c => c == '-')))];

    private static bool IsSymbol(CompositionUnit unit) => unit.Raw is [var c] && char.IsAscii(c) && (char.IsPunctuation(c) || char.IsSymbol(c));
}
