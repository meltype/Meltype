// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion;
using Meltype.Notation;

namespace Meltype.Composition;

/// <summary>
/// 入力状態の寿命。場面 (<see cref="CompositionScene"/>) を移すのはここだけ。
/// 場面と寿命の違う値 (直前の確定) は、フォーカス・キャレットの移動などに分けて消す。
/// </summary>
internal static class CompositionLifecycle
{
    /// <summary>入力を覚えないように求める入力欄に入った: 今の入力を、欄を離れて確定しても学習しない入力にする。</summary>
    internal static void MarkPrivate(CompositionState state)
    {
        CompositionScene WithPrivateInput(CompositionScene.WithInput scene) => scene.With(scene.Input with { Learning = scene.Input.Learning with { Private = true } });
        state.Scene = state.Scene.Match(new CompositionScene.Cases<CompositionScene>
        {
            Idle = Keep,
            Typing = WithPrivateInput,
            Converting = WithPrivateInput,
        });
    }

    /// <summary>場面を移さない。</summary>
    private static CompositionScene Keep(CompositionScene scene) => scene;

    // #2737: 欄の属性が確定前に変わっても、学習しない欄で打った入力を学習や誤判定の報告に残さない。
    internal static bool IsPrivate(CompositionInput input, CompositionEnv env) => input.Learning.Private || env.PrivateField;

    internal static bool Learning(CompositionInput input, CompositionEnv env) => env.Settings.LearningEnabled && !IsPrivate(input, env);

    /// <summary>変換ボックスに入力中か。</summary>
    internal static bool IsComposing(CompositionState state) => state.Scene.Match(new CompositionScene.Cases<bool>
    {
        Idle = _ => false,
        Typing = _ => true,
        Converting = _ => true,
    });

    /// <summary>変換して候補を選んでいるか。</summary>
    internal static bool IsConverting(CompositionState state) => state.Scene is CompositionScene.Converting;

    /// <summary>英数 (直接入力) か。入力中なら、入力が終わったときに英数に戻るか。</summary>
    internal static bool IsDirect(CompositionState state) => state.Direct;

    /// <summary>英数 (直接入力) にする・やめる。入力中なら、入力が終わったときの英数 / 日本語を変える。</summary>
    internal static void SetDirect(CompositionState state, bool direct) => state.Direct = direct;

    /// <summary>変換ボックスの入力を始める。</summary>
    internal static CompositionInput Begin(CompositionState state, CompositionEnv env, bool privateInput = false, ReconversionSelection? reconversion = null)
    {
        var symbols = SymbolStyle.Of(env.Settings.Symbols);
        var input = new CompositionInput
        {
            Text = new CompositionTextState
            {
                // 設定「英字を主に入力」: 判定せず、打った英字のまま見せる (issue #839)
                Mode = env.Settings.EnglishFirstInput ? DisplayMode.HalfWidthAlphanumeric : DisplayMode.Auto,
                Options = new InputOptions(env.Settings.EnglishMentions, StartingSlashOf(env, symbols), symbols, env.Settings.Ligatures, OpenQuotes.Before(env.Context().PrecedingText, symbols)),
            },
            Learning = LearningRecord.Of(env.PrivateField || privateInput),
            Reconversion = reconversion,
            SelectionAtStart = env.Selection is { Length: > 0 } selected ? selected : null,
        };
        state.Scene = new CompositionScene.Typing(input);
        return input;
    }

    private static StartingSlash StartingSlashOf(CompositionEnv env, SymbolStyle symbols) =>
        env.SlashAtStart ? StartingSlash.MiddleDot
        : symbols.SlashIsMiddleDot && env.Context().PrecedingText is [.., var last] && char.IsLetter(last) ? StartingSlash.WordSeparator
        : StartingSlash.AsTyped;

    /// <summary>変換して候補を選ぶ場面にする。conversion が null (変換する文節が無い) なら、打っている場面。</summary>
    internal static CompositionScene.Converting? Convert(CompositionState state, CompositionInput input, Conversion? conversion)
    {
        if (conversion is null)
        {
            StopConverting(state, input);
            return null;
        }
        var converting = new CompositionScene.Converting(input, conversion);
        state.Scene = converting;
        return converting;
    }

    /// <summary>変換中の場面の変換を conversion にした場面にする。</summary>
    internal static CompositionScene.Converting Update(CompositionState state, CompositionScene.Converting scene, Conversion conversion)
    {
        var converting = new CompositionScene.Converting(scene.Input, conversion);
        state.Scene = converting;
        return converting;
    }

    /// <summary>今の場面 (打っている・変換中) の入力 previous を next にする。変換中なら変換はそのまま。今の場面の入力が previous でなければ例外にする。</summary>
    internal static CompositionScene.WithInput UpdateInput(CompositionState state, CompositionInput previous, CompositionInput next)
    {
        if (state.Scene is not CompositionScene.WithInput scene || !ReferenceEquals(scene.Input, previous))
            throw new InvalidOperationException("今の場面の入力でない入力は変えられない");
        var updated = scene.With(next);
        state.Scene = updated;
        return updated;
    }

    /// <summary>変換をやめて、打っている場面に戻る。</summary>
    internal static void StopConverting(CompositionState state, CompositionInput input) => state.Scene = new CompositionScene.Typing(input);

    /// <summary>打った文字がすべて消えたら、入力を終える。</summary>
    internal static void FinishIfEmpty(CompositionState state, CompositionInput input)
    {
        if (input.Text.IsEmpty) Finish(state);
    }

    /// <summary>入力を終える (確定した・取り消した)。</summary>
    internal static void Finish(CompositionState state) => state.Scene = CompositionScene.Idle.Instance;

    /// <summary>パスワード欄に移ったとき、未確定入力と前の欄の文脈を確定せずに捨てる。</summary>
    internal static void CancelPending(CompositionState state)
    {
        Finish(state);
        ForgetLastCommit(state);
    }

    /// <summary>フォーカスが変わったときなど。前の入力欄の文脈を持ち越さない。</summary>
    internal static void ResetContext(CompositionState state) => state.Last = null;

    /// <summary>今の未確定入力が、自動では変換してはいけない保護区間か (F9/F10 などの明示指定は除く)。</summary>
    internal static bool IsProtectedInput(CompositionScene.WithInput scene) =>
        scene is CompositionScene.Typing { Input.Text: { Mode: DisplayMode.Auto } text } && text.HasProtectedTail();

    /// <summary>無変換でかなの種類を切り替えるか。保護区間はカタカナに変えない (#1966)。</summary>
    internal static bool NonConvertCyclesKana(CompositionScene.WithInput scene, Config.Settings settings) =>
        settings.NonConvertCyclesKana && !IsProtectedInput(scene);

    /// <summary>
    /// キャレットが動いたかもしれないとき (Meltype を通らなかったキー・クリック)。
    /// </summary>
    /// <remarks>
    /// キャレットが動いた・アプリが文字を入れた: キャレットの前は自分が確定した語ではないので、読めたらアプリの文字を使う。
    /// 読めなければ前の文字は分からないものとして扱う (消した後・行の先頭に、英単語の前後の空白を足さない)
    /// </remarks>
    internal static void ForgetLastCommit(CompositionState state) => state.Last = null;
}
