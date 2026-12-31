// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Immutable;
using Meltype.Engine.Detection;

namespace Meltype.Conversion;

/// <summary>
/// 打ち間違い (oneagishimasu) を直して読む。直すのは読み (<see cref="TextReadings.Read"/>) だけで、打ったもの (<see cref="CompositionTextState.Keys"/>) は変えない。
/// 表示・変換・確定が同じ読みを使うので、見えていない直しは確定しない。BackSpace は打った文字を消す。
/// </summary>
internal static class TypoFixes
{
    /// <summary>打ち間違いを 1 つ直した打ったもの。直す所が無ければ null。typed は state を読んだだけの読み。</summary>
    public static CompositionTextState? FixOne(CompositionTextState state, TextReading typed, TextEnv env)
    {
        // 英数の表示は、打った文字を見せる。QWERTY 以外の配列は、隣のキーが違う
        if (!env.Settings.CorrectTypos || env.Settings.InputLayout != Input.InputLayout.Qwerty || env.Fragment is not null ||
            state.Mode != DisplayMode.Auto && !state.Mode.IsKana()) return null;
        var text = TypedText.Of(typed, env);
        if (text.EffectiveManual || text.ProtectedSpans().Count > 0) return null;
        var raw = text.Raw;
        if (env.Detector.FindTypo(raw, text.Conditions()) is not { } fix) return null;
        // 確定・変換に進んだ範囲は進んだときの読みなので、打ったものと長さが違うことがある。その後ろは 1 要素 1 文字
        var ahead = raw.Length - state.Keys.Count;
        var (start, end) = (fix.Start - ahead, fix.End - ahead);
        if (start < (state.Settled?.Count ?? 0) || !state.Keys.Skip(start).Take(end - start).All(k => k is TypedKey.Letter)) return null;
        var meant = fix.Right.Select(c => (TypedKey)new TypedKey.Letter(c));
        return state with { Keys = state.Keys.RemoveRange(start, end - start).InsertRange(start, meant) };
    }
}
