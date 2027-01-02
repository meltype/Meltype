// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion;
using Meltype.Learning;
using Meltype.Notation;

namespace Meltype.Composition;

/// <summary>打っている間の変換ボックスの表示 (予測の候補・入力中の文節の候補・案内も)。</summary>
internal static class TypingPresentation
{
    /// <summary>
    /// 打っている間の案内: 手動の英字の提案 (Suggestion) と書き間違いの修正 (Misspelling)。どちらかがある間は予測を出さないため、contextHint の両方の案内は同時に出ない。
    /// 予測の候補は、これを見て表示の前に場面に入れる (<see cref="CompositionPresentation.UpdateView"/>)。
    /// </summary>
    internal readonly record struct TypingHints(string? Suggestion, string? Misspelling)
    {
        public bool BlocksPredictions => Suggestion is not null || Misspelling is not null;
    }

    internal static TypingHints Hints(CompositionInput input, CompositionEnv env) =>
        new(TypedText.Of(input.Text, env).Suggestion(), CompositionSpelling.MisspellingSuggestion(input, env));

    /// <summary>打っている間の表示。input は予測の候補と入力中の文節の候補を入れた入力、hints はその入力の案内 (<see cref="Hints"/>)。</summary>
    internal static ComposedView TypingView(CompositionInput input, TypingHints hints, CompositionEnv env)
    {
        var (suggestion, misspelling) = hints;
        // 打ったものの読みは、下の案内と確定の判定で 1 回だけ読む (読み直すと、同じ入力でも作る値が増える)
        var typed = TypedText.Of(input.Text, env);
        // 書き間違いの修正・英字の提案・予測の候補があれば、Tab はそちらに使う (HandleKey の Tab の順)
        var predictions = input.Predictions?.Items;
        var predictionCount = predictions?.Count ?? 0;
        var index = input.Predictions?.Index ?? -1;
        var predictionIndex = (uint)index < (uint)predictionCount ? index : -1;
        var tabConverts = env.Settings.TabConversion && misspelling is null && suggestion is null && predictionCount == 0;
        var spaceHint = !TypingKeys.SpaceStartsConversion(input.Text, env) ? "Space 確定+空白" : tabConverts && TypingKeys.TabStartsConversion(input.Text, env) ? "Space/Tab 変換" : "Space 変換";
        var baseHint = typed.IsAlphanumeric() ? $"Enter 確定　{spaceHint}　Shift+Space 日本語で変換　半角/全角 日本語に" : spaceHint + "　←→ 文節　Enter 確定　F7 カタカナ　F10 英字";
        var predictionKeys = env.Settings.ArrowKeysSelectPredictions ? "Tab/↓" : "Tab";
        var actionHint = predictionCount > 0 ? $"{predictionKeys} 予測の候補を選ぶ" : suggestion is null ? null : $"Tab → {suggestion} (英字に)";
        var contextHint = ViewParts.JoinHints(env.Settings.KeigoMode ? "リアルタイム敬語変換 ON" : null, actionHint);
        var hint = ViewParts.PrependContextHint(contextHint, baseHint, actionHint is not null ? "　" : " · ");
        var selected = predictions is not null && predictionIndex >= 0 ? CompositionPredictions.PredictionText(predictions[predictionIndex]) : null;
        var display = selected ?? LiveConversion.CurrentComposed(input.Text, env, final: false);
        var committed = selected ?? (typed.Pending.Length == 0 ? display : LiveConversion.CurrentComposed(input.Text, env, final: true));
        // 入力中の文節の候補は、予測の候補の後ろに同じ一覧として並べる。タップした番号は CompositionController.Candidate で読み分ける
        return new ComposedView(display, [], -1, false, hint,
            Suggestion: ViewParts.Suggestion(misspelling),
            Predictions: ListedCandidates(predictions, input.ShownTypingCandidates), SelectedPrediction: predictionIndex, Typed: ViewParts.TypedKeys(input, null, env),
            Committed: committed, ContextHint: contextHint,
            CaretBack: selected is null ? input.Text.TailText.Length : 0);
    }

    private static List<ComposedText>? ListedCandidates(List<Prediction>? predictions, Conversion? shownTypingCandidates)
    {
        var predictionCount = predictions?.Count ?? 0;
        var typingCount = shownTypingCandidates is { SelectedClause: var typingClause } ? typingClause.Candidates.Count : 0;
        if (predictionCount == 0 && typingCount == 0) return null;
        var listed = new List<ComposedText>(predictionCount + typingCount);
        if (predictions is not null)
            for (var i = 0; i < predictions.Count; i++)
                listed.Add(ComposedText.Of(SpanKind.Japanese, predictions[i].Text));
        if (shownTypingCandidates is { SelectedClause: var clause })
            for (var i = 0; i < clause.Candidates.Count; i++)
                listed.Add(ClauseText.Candidate(clause.Clause, clause.Candidates[i]));
        return listed;
    }
}
