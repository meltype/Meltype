// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion;
using Meltype.Dictionary;
using Meltype.Notation;

namespace Meltype.Composition;

/// <summary>変換中の表示: 文節・候補の一覧・候補の注記と意味。</summary>
internal static class ConvertingPresentation
{
    /// <summary>選んでいる候補の意味: 日本語の意味 (ウィクショナリー)、無ければ英訳 (JMdict)。</summary>
    private static string? CandidateMeaning(CompositionEnv env, ChosenClause clause) =>
        env.Services.Meanings?.Lookup(clause.Text, clause.IsEnglish ? null : clause.Reading) ?? env.Services.Translations?.Meaning(clause.Text);

    /// <summary>
    /// 候補の右に小さく出す注記: Zenzai の答え、英訳 (complex)、半角 / 全角 (同じ記号・英数字の半角と全角が両方候補にあるとき。# と ＃ は見分けにくい)。
    /// Zenzai の答えより前に別の候補が並ぶときは、その候補に前に出した理由 (学習・文脈・補正) を付ける (誤変換を、学習を消して直すのか報告するのかが分かるように: #3639)。
    /// 注記が 1 つも無ければ null。
    /// </summary>
    private static List<CandidateNote>? CandidateNotes(ChosenClause clause)
    {
        var candidates = clause.Candidates;
        var zenzai = clause.ZenzaiText is { } answer ? candidates.ToList().IndexOf(answer) : -1;
        var notes = candidates.Select((c, i) =>
        {
            if (i == zenzai) return CandidateNote.Zenzai;
            if (i < zenzai && clause.Reasons.TryGetValue(c, out var reason)) return reason;
            if (clause.Translations.Contains(c)) return CandidateNote.Translation;
            return ClauseCandidates.WidthNote(candidates, c);
        }).ToList();
        return notes.Any(n => n != CandidateNote.None) ? notes : null;
    }

    internal static ComposedView ConvertingView(CompositionScene.Converting scene, CompositionEnv env)
    {
        var (input, conversion) = (scene.Input, scene.Conversion);
        var selected = conversion.SelectedClause;
        // 出している文節に Zenzai の答えがあれば、説明の頭に「Zenzai」と出す (学習・選び直しで変わった文節は数えない。issue #1152)
        var zenzai = conversion.ChosenClauses.Any(c => c.ZenzaiText is { } z && c.Text == z);
        var contextHint = ViewParts.JoinHints(env.Settings.KeigoMode ? "リアルタイム敬語変換 ON" : null, zenzai ? "Zenzai" : null);
        var clauses = conversion.ChosenClauses.Select(c => ChosenClause.Composed([c])).ToList();
        return new ComposedView(
            ComposedText.Concat(clauses),
            [.. selected.Candidates.Select(c => ClauseText.Candidate(selected.Clause, c))],
            selected.Index,
            true,
            ViewParts.PrependContextHint(contextHint, "←→ 文節　Space/↓ 候補　1〜9 選択　Shift+←→ 区切り　Enter 確定　Esc 戻る"),
            clauses,
            conversion.Selected,
            CandidateNotes(selected),
            CandidateMeaning(env, selected),
            ViewParts.Suggestion(CompositionSpelling.MisspellingSuggestion(input, env)),
            Typed: ViewParts.TypedKeys(input, conversion, env),
            Committed: ComposedText.Concat(clauses), ContextHint: contextHint, Colors: selected.Colors);
    }
}
