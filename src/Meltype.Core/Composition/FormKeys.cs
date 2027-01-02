// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion;
using Meltype.Libraries.Chars;

namespace Meltype.Composition;

/// <summary>入力全体の表示の形を選ぶキー (F6〜F10・無変換・ひらがなキー・半角/全角) と、Esc の一段戻し (TypingKeys の Esc から呼ぶ) の表示の形。</summary>
internal static class FormKeys
{
    /// <summary>入力全体の表示の形を選ぶ。キーを使わなかったら false。</summary>
    internal static bool Handle(CompositionState state, CompositionScene.WithInput scene, CompositionEnv env, FormAction action)
    {
        var input = scene.Input;
        bool Select(CompositionInput selected)
        {
            CompositionLifecycle.StopConverting(state, selected with { ModeByKey = true });
            return true;
        }
        return action switch
        {
            FormAction.Form form => Select(WithMode(scene, env, form.Mode)),
            FormAction.Alphanumeric alphanumeric => Select(AlphanumericMode(scene, env, alphanumeric.Width, alphanumeric.FirstAsTyped)),
            FormAction.HalfWidth halfWidth => HalfWidthMode(scene is CompositionScene.Converting { Conversion.SelectedClause: var selected } ? selected.Text : LiveConversion.CurrentDisplay(input.Text, env, final: false)) is var mode &&
                Select(mode == DisplayMode.HalfWidthKatakana ? WithMode(scene, env, mode) : AlphanumericMode(scene, env, mode, halfWidth.FirstAsTyped)),
            FormAction.ToggleJapaneseForm => ToggleJapaneseForm(state, scene, env, input),
            FormAction.CycleKana cycle => !CompositionLifecycle.IsProtectedInput(scene) ? Select(WithMode(scene, env, NextKanaCycleMode(scene, env)))
                : cycle.WhenProtected is { } protectedAction && Handle(state, scene, env, protectedAction),
            // 押すたびに ひらがな ⇔ カタカナ (漢字・英字の状態からは、まずひらがな)
            FormAction.ToggleHiraganaKatakana => Select(WithMode(scene, env, input.Text.Mode == DisplayMode.Hiragana && scene is CompositionScene.Typing ? DisplayMode.Katakana : DisplayMode.Hiragana)),
            _ => throw new InvalidOperationException(),
        };
    }

    private static bool ToggleJapaneseForm(CompositionState state, CompositionScene.WithInput scene, CompositionEnv env, CompositionInput input)
    {
        // 確定せずに日本語／英字へ切り替える
        CompositionLifecycle.StopConverting(state, WithMode(scene, env, TypedText.Of(input.Text, env).IsAlphanumeric() ? DisplayMode.Hiragana : DisplayMode.HalfWidthAlphanumeric));
        return true;
    }

    /// <summary>表示 shown がかなだけなら半角カタカナ、それ以外は半角英数。</summary>
    internal static DisplayMode HalfWidthMode(string shown) =>
        // 半角カタカナにある記号 (。「」、・) もかなとして見る。見ないと、句読点を含むかな (そうですね。) が半角英数 (soudesune.) になる
        shown.Length > 0 && shown.All(c => KanaChars.IsHiraganaOrLongMark(c) || KanaChars.IsKatakana(c) || c is '。' or '「' or '」' or '、' or '・' or >= '｡' and <= 'ﾟ')
            ? DisplayMode.HalfWidthKatakana : DisplayMode.HalfWidthAlphanumeric;

    /// <summary>
    /// 設定「Esc で一段ずつ戻す」: 見えている内容を 漢字 → ひらがな → 打ったローマ字 の順に一段戻す。見た目が変わらない段は飛ばす。
    /// 戻せる段が無ければ false (そのまま全部消す)。戻した語は日本語 / 英語の判定として覚えない (issue #676)。
    /// </summary>
    internal static bool StepBack(CompositionState state, CompositionScene.WithInput scene, CompositionEnv env)
    {
        var input = scene.Input;
        var before = LiveConversion.CurrentDisplay(input.Text, env, final: false);
        // 今のモードより先の段だけ (ひらがなの次はローマ字。カタカナなどはひらがなへ)
        DisplayMode[] steps = input.Text.Mode switch
        {
            DisplayMode.Hiragana => [DisplayMode.HalfWidthAlphanumeric],
            DisplayMode.HalfWidthAlphanumeric => [],
            // 英字のまま見えている入力 (hello) は、かな (へっぉ) に変えても「一段戻す」にならない。戻せる段は無い (そのまま全部消す)
            DisplayMode.Auto when TypedText.Of(input.Text, env).IsAlphanumeric() => [],
            _ => [DisplayMode.Hiragana, DisplayMode.HalfWidthAlphanumeric],
        };
        var left = LeaveConversion(scene, env);
        foreach (var mode in steps)
        {
            var next = left with { Text = left.Text with { Mode = mode, Case = LetterCase.AsTyped }, Learning = left.Learning with { EscReverted = true }, ModeByKey = true };
            if (LiveConversion.CurrentDisplay(next.Text, env, final: false) == before) continue;
            CompositionLifecycle.StopConverting(state, next);
            return true;
        }
        return false;
    }

    /// <summary>無変換でのかなの循環の次の表示。ひらがな・全角カタカナ・半角カタカナで見えているときは輪の次へ進む。自動判定中は、表示中の文字列にひらがな (長音を含む) が含まれていれば全角カタカナにし、含まれていなければひらがなにする。</summary>
    private static DisplayMode NextKanaCycleMode(CompositionScene.WithInput scene, CompositionEnv env)
    {
        // 変換中は、まずひらがなに戻す
        if (scene is CompositionScene.Converting) return DisplayMode.Hiragana;
        var input = scene.Input;
        switch (input.Text.Mode)
        {
            case DisplayMode.Hiragana: return DisplayMode.Katakana;
            case DisplayMode.Katakana: return DisplayMode.HalfWidthKatakana;
            case DisplayMode.HalfWidthKatakana: return DisplayMode.Hiragana;
            case DisplayMode.Auto:
                // 自動判定中は、表示中の文字列にひらがな (長音を含む) が含まれているかで判定する。含まれていれば全角カタカナにし、含まれていなければひらがなにする。
                var shown = LiveConversion.CurrentDisplay(input.Text, env, final: false);
                return shown.Length > 0 && shown.Any(KanaChars.IsHiraganaOrLongMark) ? DisplayMode.Katakana : DisplayMode.Hiragana;
            default: return DisplayMode.Hiragana;
        }
    }

    /// <summary>表示の形を mode にした入力 (変換中なら変換を抜けた入力)。</summary>
    private static CompositionInput WithMode(CompositionScene.WithInput scene, CompositionEnv env, DisplayMode mode)
    {
        var input = LeaveConversion(scene, env);
        return input with { Text = input.Text with { Mode = mode, Case = LetterCase.AsTyped } };
    }

    /// <summary>表示の形を選ぶ入力。抜けた変換と、自動の表示で見えていた文節は、確定の記録とかなの学習のために残す。</summary>
    internal static CompositionInput LeaveConversion(CompositionScene.WithInput scene, CompositionEnv env) => scene switch
    {
        CompositionScene.Converting { Input: var input, Conversion: var conversion } => input with { Learning = input.Learning with { LeftConversion = (conversion, input.Text.TypedRaw) } },
        { Input: { Text.Mode: DisplayMode.Auto } input } => input with { Learning = input.Learning with { ShownBeforeForm = (CompositionCommit.ShownClauses(input, env), input.Text.TypedRaw) } },
        _ => scene.Input,
    };

    /// <summary>
    /// F9 / F10: 英字にする。もう英字で見せているときに押すと、大文字・小文字を 打ったまま → すべて大文字 → 先頭だけ大文字 → … と切り替える
    /// (ai → AI → Ai → ai。Microsoft IME と同じ)。見た目の変わらない段 (打ったままが既にすべて大文字など) は飛ばす。
    /// </summary>
    private static CompositionInput AlphanumericMode(CompositionScene.WithInput scene, CompositionEnv env, DisplayMode mode, bool firstAsTyped)
    {
        var before = scene is CompositionScene.Converting ? null : LiveConversion.CurrentDisplay(scene.Input.Text, env, final: false);
        var sameMode = scene is CompositionScene.Typing && scene.Input.Text.Mode == mode;
        var input = LeaveConversion(scene, env);
        if (!sameMode)
        {
            input = input with { Text = input.Text with { Mode = mode, Case = LetterCase.AsTyped } };
            // 設定「F9 / F10 の 1 回目は打ったまま」 (issue #515)
            if (firstAsTyped) return input;
            // 英単語と判定して英字で見せていた (Auto) ときは、F10 を押した時点で見た目が変わるように次の段へ進める。
            if (LiveConversion.CurrentDisplay(input.Text, env, final: false) != before) return input;
        }
        for (var i = 0; i < 3; i++)
        {
            input = input with { Text = input.Text with { Case = (LetterCase)(((int)input.Text.Case + 1) % 3) } };
            if (LiveConversion.CurrentDisplay(input.Text, env, final: false) != before) return input;
        }
        return input;
    }
}
