// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion;
using Meltype.Input;

namespace Meltype.Composition;

/// <summary>変換中のキー: 文節の移動・候補を選ぶ・区切りを動かす・文節までの確定・選んだ文節だけの F6〜F10 と Esc。</summary>
internal static class ConvertingKeys
{
    /// <summary>変換中の行のキーと、変換中の 1〜9。処理したら true。</summary>
    internal static bool Handle(CompositionState state, CompositionScene.Converting scene, CompositionEnv env, Chord chord)
    {
        var keymap = env.Keymap;
        if (keymap.Converting.TryGetValue(chord, out var action)) return Run(state, scene, env, action);
        // 候補の一覧の番号 (1〜9) で選ぶ。番号の無い候補 (一覧より後ろ) なら、普通に打った数字として扱う。
        var row = chord switch
        {
            { Modifiers: ShortcutModifiers.None, Vk: >= 0x31 and <= 0x39 } => chord.Vk - 0x31,
            { Modifiers: ShortcutModifiers.None, Vk: >= 0x61 and <= 0x69 } => chord.Vk - 0x61,
            _ => -1,
        };
        return row >= 0 && keymap.Digits is DigitsAction.SelectCandidate && SelectByNumber(state, scene, env, row);
    }

    private static bool Run(CompositionState state, CompositionScene.Converting scene, CompositionEnv env, ConvertingAction action)
    {
        var (input, conversion) = (scene.Input, scene.Conversion);
        bool Move(Conversion moved)
        {
            CompositionLifecycle.Update(state, scene, moved);
            return true;
        }
        return action switch
        {
            ConvertingAction.NextCandidate => Move(CandidateChoice.NextCandidate(input, conversion, env, +1)),
            ConvertingAction.PreviousCandidate => Move(CandidateChoice.NextCandidate(input, conversion, env, -1)),
            ConvertingAction.NextPage => Move(CandidateChoice.NextCandidatePage(input, conversion, env, +1)),
            ConvertingAction.PreviousPage => Move(CandidateChoice.NextCandidatePage(input, conversion, env, -1)),
            ConvertingAction.NextClause => Move(SelectClause(conversion, +1)),
            ConvertingAction.PreviousClause => Move(SelectClause(conversion, -1)),
            ConvertingAction.ExtendClause => Move(ClauseResize.Resize(input, conversion, env, +1)),
            ConvertingAction.ShrinkClause => Move(ClauseResize.Resize(input, conversion, env, -1)),
            ConvertingAction.Commit => CommitAndKeep(state, scene, env),
            ConvertingAction.CommitThroughClause commit => CommitThroughAndKeep(state, scene, env, commit.KeepConverting),
            ConvertingAction.ClauseForm form => conversion.Clauses.Count > 1 && (form.Always || conversion.Edits.Resized) && FunctionKey(state, scene, env, form.Mode),
            ConvertingAction.ClauseHalfWidth form => conversion.Clauses.Count > 1 && (form.Always || conversion.Edits.Resized) &&
                FunctionKey(state, scene, env, FormKeys.HalfWidthMode(conversion.SelectedClause.Text)),
            ConvertingAction.BackToTyping => StopAndKeep(state, input),
            ConvertingAction.RevertClauseToKana => RevertClauseToKana(state, scene),
            ConvertingAction.TabInConversion tab => TabKey(state, scene, env, tab.Step),
            _ => throw new InvalidOperationException(),
        };
    }

    private static bool CommitAndKeep(CompositionState state, CompositionScene.Converting scene, CompositionEnv env)
    {
        CompositionCommit.Commit(state, scene, env);
        return true;
    }

    private static bool CommitThroughAndKeep(CompositionState state, CompositionScene.Converting scene, CompositionEnv env, bool keepConverting)
    {
        CompositionCommit.ThroughSelectedClause(state, scene, env, keepConverting);
        return true;
    }

    private static bool StopAndKeep(CompositionState state, CompositionInput input)
    {
        CompositionLifecycle.StopConverting(state, input);
        return true;
    }

    /// <summary>文全体の文節は文節に分けてから、step だけ隣の文節を選ぶ (端では止まる)。</summary>
    private static Conversion SelectClause(Conversion conversion, int step)
    {
        var split = ConversionStart.SplitWholeSentence(conversion);
        return split.WithSelected(Math.Clamp(split.Selected + step, 0, split.Clauses.Count - 1));
    }

    /// <summary>設定「変換中の F6〜F10 は選んだ文節だけに効かせる」。書き換えた文節 (敬語) は、候補で元の文字に戻すか書き換えたまま確定するだけで、形を変えない。</summary>
    private static bool FunctionKey(CompositionState state, CompositionScene.Converting scene, CompositionEnv env, DisplayMode mode)
    {
        if (scene.Conversion.SelectedClause.Clause is not Clause.Rewritten && ApplyFunctionKeyToClause(scene.Conversion, env, mode) is { } applied) CompositionLifecycle.Update(state, scene, applied);
        return true;
    }

    private static bool TabKey(CompositionState state, CompositionScene.Converting scene, CompositionEnv env, int step)
    {
        var (input, conversion) = (scene.Input, scene.Conversion);
        if (CompositionSpelling.FindMisspelling(input, env) is { } typo)
        {
            // もしかして: 書き間違いを直して変換し直す。
            ConversionStart.StartConversion(state, CompositionSpelling.FixMisspelling(input, env, typo), env);
            return true;
        }
        if (conversion.StartedBy != ConversionTrigger.Tab) return false;
        // Tab で始めた変換の中では、Tab が次の候補、Shift+Tab が前の候補 (issue #219)。
        CompositionLifecycle.Update(state, scene, CandidateChoice.NextCandidate(input, conversion, env, step));
        return true;
    }

    private static bool RevertClauseToKana(CompositionState state, CompositionScene.Converting scene)
    {
        var conversion = scene.Conversion;
        if (conversion.Clauses.Count > 1)
        {
            // 書き換えた文節 (敬語) は、かなに戻さない
            if (conversion.SelectedClause.Clause is Clause.Rewritten) return true;
            // 選んでいる文節だけをひらがなにして、変換は続ける (issue #670)
            if (conversion.SelectedClause is { IsEnglish: false } clause && clause.Text != clause.Reading)
            {
                CompositionLifecycle.Update(state, scene, ChooseForm(conversion, clause.Reading));
                return true;
            }
        }
        CompositionLifecycle.StopConverting(state, scene.Input);
        return true;
    }

    /// <summary>
    /// 数字キーで、今見えている候補の一覧のページから選ぶ (2 → そのページの 2 番目)。選んだら次の文節へ進み、
    /// 最後の文節なら確定する (Microsoft IME と同じく、番号で選んだ候補はそのまま使う)。
    /// </summary>
    private static bool SelectByNumber(CompositionState state, CompositionScene.Converting scene, CompositionEnv env, int row)
    {
        var conversion = CandidateChoice.ExpandSelected(scene.Conversion, env);
        var clause = conversion.SelectedClause;
        var candidates = clause.Candidates;
        var index = Math.Max(0, clause.Index) / CandidateChoice.CandidatePageSize * CandidateChoice.CandidatePageSize + row;
        if (index >= candidates.Count)
        {
            CompositionLifecycle.Update(state, scene, conversion);
            return false;
        }
        conversion = CandidateChoice.Choose(scene.Input, conversion, env, candidates[index]);
        if (conversion.Selected + 1 < conversion.Clauses.Count) CompositionLifecycle.Update(state, scene, conversion.WithSelected(conversion.Selected + 1));
        else CompositionCommit.Commit(state, CompositionLifecycle.Update(state, scene, conversion), env);
        return true;
    }

    /// <summary>変換前に矢印キーを押したとき: 文節に区切って、← なら最後の文節、→ なら最初の文節、↑ ↓ なら変換を始めたときの文節を選ぶ。</summary>
    internal static void EnterClauseSelection(CompositionState state, CompositionInput input, CompositionEnv env, int vk, bool shift)
    {
        if (ConversionStart.StartConversion(state, input, env) is not { } scene) return;
        var conversion = ConversionStart.SplitWholeSentence(scene.Conversion);
        conversion = conversion.WithSelected(vk switch
        {
            VirtualKeys.Left => conversion.Clauses.Count - 1,
            VirtualKeys.Right => 0,
            _ => Sentences.InitialClause(env, conversion.Clauses),
        });
        if (shift && vk is VirtualKeys.Left or VirtualKeys.Right) conversion = ClauseResize.Resize(input, conversion, env, vk == VirtualKeys.Left ? -1 : +1);
        else if (vk == VirtualKeys.Up) conversion = CandidateChoice.NextCandidate(scene.Input, conversion, env, -1);
        CompositionLifecycle.Update(state, scene, conversion);
    }

    /// <summary>
    /// 選んでいる文節で、キーで決めた形 text (文節だけの F6〜F10・Esc のかな) を選ぶ。一覧に無い形は、一覧の最後に並べる (<see cref="ClauseEdit.Added"/>)。
    /// 候補から選んだのと同じく、確定したら学習する。
    /// </summary>
    private static Conversion ChooseForm(Conversion conversion, string text)
    {
        var clause = conversion.SelectedClause;
        var added = clause.Candidates.Contains(text) || clause.Edit.Added.Contains(text) ? clause.Edit.Added : clause.Edit.Added.Add(text);
        return conversion.WithEdit(clause.Clause, clause.Edit with { Choice = text, Changed = true, Added = added });
    }

    /// <summary>
    /// 設定「変換中の F6〜F10 は選んだ文節だけに効かせる」: 選んでいる文節だけを、ひらがな / カタカナ / 半角カタカナ / 全角英数 / 半角英数にする。
    /// 打った英字や読みが分からない文節 (<see cref="ClauseCandidates.Form"/> が null) では、文全体に効かせずに何もしない (null)。issue #678
    /// 英字は、押すたびに大文字・小文字を切り替える (入力全体の F9 / F10 と同じ順: <see cref="FormKeys"/>。#3646)。
    /// </summary>
    private static Conversion? ApplyFunctionKeyToClause(Conversion conversion, CompositionEnv env, DisplayMode mode)
    {
        var clause = conversion.SelectedClause;
        if (ClauseCandidates.Form(clause.Clause, mode) is not { } text) return null;
        if (mode.IsKana()) return ChooseForm(conversion, text);
        List<string> cases = [.. new[] { LetterCase.AsTyped, LetterCase.Upper, LetterCase.Capitalized }.Select(c => TextComposer.ApplyCase(text, c)).Distinct()];
        // 今の形が英字の段のどれでもなければ (漢字・かな)、IndexOf が -1 で打ったままから始まる
        var next = env.Settings.AlphanumericKeyStartsAsTyped && !clause.Edit.Changed ? 0 : (cases.IndexOf(clause.Text) + 1) % cases.Count;
        return ChooseForm(conversion, cases[next]);
    }
}
