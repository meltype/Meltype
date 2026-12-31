// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Globalization;
using System.Text;
using Meltype.Conversion;
using Meltype.Input;
using Meltype.Notation;

namespace Meltype.Composition;

/// <summary>
/// 入力の出来事の入口。キー・確定・再描画を呼び、1 回分の応答を返す。状態の寿命は CompositionLifecycle が管理する。
/// ほかの Composition* のクラスは、このクラスを呼び戻さない。キーの処理は変換・確定・表示を呼べるが、変換・確定・表示はキーの処理を呼ばず、表示は確定を呼ばない
/// (呼び合うと、1 回の出来事の中で処理の順序が追えなくなる)。
/// </summary>
internal static class CompositionController
{
    /// <summary>
    /// キーを押した。
    /// 変換ボックスに入力していないときは、<see cref="CompositionKeys"/> が入力を始めるキーだけを受け取り、ほかはアプリに通す。
    /// </summary>
    public static SessionResult Press(CompositionState state, CompositionEnv env, KeyPress key)
    {
        env = env.WaitingForInput();
        var consumed = CompositionKeys.Handle(state, env, key);
        CompositionPresentation.UpdateView(state, env);
        return CompositionOutput.Result(env, consumed);
    }

    /// <summary>かなの配列で打ったかな。最後の未確定の読みの 1 文字 (無ければ null) を rewrite で書き換える (か + ゛ → が・な + か → なか)。</summary>
    public static SessionResult TypeKana(CompositionState state, CompositionEnv env, Func<char?, string> rewrite)
    {
        env = env.WaitingForInput();
        CompositionKeys.TypeKana(state, env, rewrite);
        CompositionPresentation.UpdateView(state, env);
        return CompositionOutput.Result(env, consumed: true);
    }

    /// <summary>キーをアプリに通す。変換ボックスの状態は変えない。</summary>
    public static SessionResult Pass(CompositionEnv env) => CompositionOutput.Result(env, consumed: false);

    /// <summary>入力の内容を変えない出来事 (フォーカス・キャレットの知らせなど) の結果。表示は今のまま。</summary>
    public static SessionResult Current(CompositionState state, CompositionEnv env)
    {
        return CompositionOutput.Result(env, consumed: true) with { Consumed = false };
    }

    /// <summary>
    /// 背景の変換の結果が届いた。入力スレッドで呼ぶ。変換エンジンが使えなかった間の結果を捨てて、入力中の表示を作り直す。
    /// 表示を作り直したときだけ応答を返す。
    /// </summary>
    public static SessionResult? RefreshConversion(CompositionState state, CompositionEnv env)
    {
        return CompositionRefresh.Refresh(state, env) ? CompositionOutput.Result(env, consumed: true) : null;
    }

    /// <summary>
    /// 候補の一覧の index 番目への操作 (クリック・選択の移動)。一覧は場面で決まる (入力中は予測の候補とその後ろに並べた入力中の文節の候補、変換中は選んでいる文節の候補) ので、場面で読む。
    /// 入力中は、選択を動かすだけ (<see cref="CandidateAction.Highlight"/>) なら何もせず、選んだら確定する。
    /// </summary>
    public static SessionResult Candidate(CompositionState state, CompositionEnv env, int index, CandidateAction action) =>
        state.Scene.Match(new CompositionScene.Cases<SessionResult>
        {
            Idle = _ => CompositionOutput.Result(env, consumed: true),
            Typing = typing => action.Match(new CandidateAction.Cases<SessionResult>
            {
                Highlight = _ => CompositionOutput.Result(env, consumed: true),
                Choose = _ => CommitTypingListItem(state, env, typing.Input, index),
                ChooseAndCommit = _ => CommitTypingListItem(state, env, typing.Input, index),
            }),
            Converting = converting => SelectCandidate(state, env, converting, index, action.Match(new CandidateAction.Cases<bool>
            {
                Highlight = _ => false,
                Choose = _ => false,
                ChooseAndCommit = _ => true,
            })),
        });

    /// <summary>変換中の文節の候補を番号で選ぶ。commitThroughClause なら、選んだ文節までを同じ出来事で確定する。</summary>
    private static SessionResult SelectCandidate(CompositionState state, CompositionEnv env, CompositionScene.Converting converting, int index, bool commitThroughClause)
    {
        if (converting.Conversion.SelectedClause.Candidates is var candidates && index >= 0 && index < candidates.Count)
        {
            var chosen = CompositionLifecycle.Update(state, converting, CandidateChoice.Choose(converting.Input, converting.Conversion, env, candidates[index]));
            if (commitThroughClause) CompositionCommit.ThroughSelectedClause(state, chosen, env.WaitingForInput());
            CompositionPresentation.UpdateView(state, env);
        }
        return CompositionOutput.Result(env, consumed: true);
    }

    /// <summary>入力中の一覧の index 番目を確定する。shown は表示したときの入力 (予測の候補と入力中の文節の候補を持つ)。</summary>
    private static SessionResult CommitTypingListItem(CompositionState state, CompositionEnv env, CompositionInput shown, int index)
    {
        // 予測の候補の後ろは、入力中の文節の候補。表示していない予測の候補は確定しない
        var listed = shown.Predictions?.Items.Count ?? 0;
        if (index >= listed)
            return shown.ShownTypingCandidates is { } clauseCandidates
                ? SelectTypingCandidate(state, env, shown, clauseCandidates, index - listed)
                : CompositionOutput.Result(env, consumed: true);
        if (CompositionPredictions.WithCurrentPredictions(shown, env, state.Direct).Predictions?.Items is { } predictions && index >= 0 && index < predictions.Count)
        {
            var input = CompositionLifecycle.UpdateInput(state, shown, shown with { Text = shown.Text.MergeTail() }).Input;
            CompositionCommit.CommitPrediction(state, input, env, predictions[index]);
            CompositionPresentation.UpdateView(state, env);
        }
        return CompositionOutput.Result(env, consumed: true);
    }

    /// <summary>
    /// 入力中に予測の候補の後ろに並べた、最後の日本語文節の候補の index 番目を選び、先頭からその文節までを確定する。
    /// 表示したときの文節と候補 (<see cref="CompositionInput.ShownTypingCandidates"/>) のまま変換に入る (タップまでに変換エンジンの答えが変わっても、表示と違う文字にしない)。
    /// </summary>
    private static SessionResult SelectTypingCandidate(CompositionState state, CompositionEnv env, CompositionInput input, Conversion typing, int index)
    {
        // Space と同じように読みを固定して変換に入る
        if (index >= typing.SelectedClause.Candidates.Count ||
            CompositionLifecycle.Convert(state, input with { Text = input.Text.Settle() }, typing) is not { } converting) return CompositionOutput.Result(env, consumed: true);
        return SelectCandidate(state, env, converting, index, commitThroughClause: true);
    }

    /// <summary>無効化・フォーカス喪失などで、未確定の内容をそのまま確定する。</summary>
    public static SessionResult CommitPending(CompositionState state, CompositionEnv env)
    {
        CommitAll(state, env, next: null);
        return CompositionOutput.Result(env, consumed: true);
    }

    /// <summary>変換ボックスに入れずにアプリへ通す文字 next の前で、未確定の内容を確定する。キーはアプリに通す。</summary>
    public static SessionResult CommitBefore(CompositionState state, CompositionEnv env, Rune next)
    {
        CommitAll(state, env, next);
        return CompositionOutput.Result(env, consumed: false);
    }

    /// <summary>直前の文字に付く文字 (結合文字)。</summary>
    public static bool IsCombining(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

    private static void CommitAll(CompositionState state, CompositionEnv env, Rune? next)
    {
        env = env.WaitingForInput();
        if (state.Scene is CompositionScene.WithInput { Input: var editing }) CompositionLifecycle.UpdateInput(state, editing, editing with { Text = editing.Text.MergeTail() });
        if (next is { } mark && IsCombining(mark)) CommitBeforeCombining(state, env, mark);
        else CompositionCommit.CommitIfAny(state, env);
        CompositionPresentation.UpdateView(state, env);
    }

    /// <summary>結合文字が直前の文字に付くよう、確定する文字列に自動空白を加えない。</summary>
    private static void CommitBeforeCombining(CompositionState state, CompositionEnv env, Rune mark)
    {
        // e + 結合アクセントを「え + アクセント」にしない。明示した表示モード・候補は尊重する。
        // U+0300..036F の Latin アクセントが ASCII 英字だけの原文に続く場合に限り、変換や学習を経由せず確定する
        // (濁点・異体字セレクターでは、日本語の表示や選んだ候補をそのまま確定する)。
        if (mark.Value is >= 0x0300 and <= 0x036F &&
            state.Scene is CompositionScene.Typing { Input: { Reconversion: null, Text: { Mode: DisplayMode.Auto or DisplayMode.HalfWidthAlphanumeric } text } } &&
            TypedText.Of(text, env).Raw.All(char.IsAsciiLetter))
        {
            CompositionCommit.CommitText(state, env, ComposedText.English(TypedText.Of(text, env).Raw), preserveText: true, rule: "英字にアクセント記号が続くので打ったまま");
        }
        else CompositionCommit.CommitIfAny(state, env, preserveText: true);
    }

    internal static void MarkPrivate(CompositionState state) => CompositionLifecycle.MarkPrivate(state);

    internal static bool IsComposing(CompositionState state) => CompositionLifecycle.IsComposing(state);

    internal static bool IsConverting(CompositionState state) => CompositionLifecycle.IsConverting(state);

    internal static bool IsDirect(CompositionState state) => CompositionLifecycle.IsDirect(state);

    internal static void SetDirect(CompositionState state, bool direct) => CompositionLifecycle.SetDirect(state, direct);

    internal static void ForgetLastCommit(CompositionState state) => CompositionLifecycle.ForgetLastCommit(state);

    internal static void ResetContext(CompositionState state) => CompositionLifecycle.ResetContext(state);

    internal static void CancelPending(CompositionState state) => CompositionLifecycle.CancelPending(state);

    /// <summary>入力中に Ctrl と一緒に押すと、変換ボックスで使うキー。入力していなければ空。ほかの Ctrl のキーは、確定してアプリへ送る。</summary>
    internal static IReadOnlyList<int> ComposingControlKeys(CompositionState state, CompositionEnv env) =>
        state.Scene is CompositionScene.WithInput scene ? [.. env.Keymap.ControlKeys(scene is CompositionScene.Converting).Distinct().Order()] : [];
}
