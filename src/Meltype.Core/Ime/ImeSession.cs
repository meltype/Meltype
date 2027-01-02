// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;
using Meltype.Ime.Features;
using Meltype.Input;

namespace Meltype.Ime;

/// <summary>
/// 1 つの入力欄。出来事ごとに、入力欄の事実をコア機能 (<see cref="SessionCore"/>) に反映してから、ミドルウェア (<see cref="Pipeline"/>) を登録順に呼ぶ。
/// 入力欄の事実 (アプリ・性質) は、出来事に付いてきた最後のものを使う。
/// </summary>
internal static class ImeSession
{
    /// <summary>
    /// キー入力層 (<see cref="KeyInput"/>) より前の段のミドルウェア。生の打鍵を読む。登録順に呼ぶ。
    /// 貼り付けは、キー入力層と後ろの段より前 (それらが処理を終えた出来事の確定も、貼り付けで入れる)。
    /// </summary>
    internal static readonly SessionPipeline<RawTurn> RawPipeline = new([new GameChat(), new PasteCommits(), new KeyNormalization()]);

    /// <summary>キー入力層より後ろの段のミドルウェア。層の出力だけを読む。登録順に呼び、最後に <see cref="SessionCore.Dispatch"/> を呼ぶ。</summary>
    internal static readonly SessionPipeline<Turn> Pipeline = new(
        [new AltKeys(), new ModeKeys(), new CharacterPassThrough(), new ComposeKeyFacts(), new CodeLineKeys(), new SigilWords()]);

    private static SessionStates NewStates() => new(RawPipeline.NewStates(), KeyLayerState.Empty, Pipeline.NewStates());

    private static TurnOutput Run(SessionStates states, RawTurn turn) => states.RawLast(turn);

    /// <summary>キー入力層で 1 出来事処理し、後ろの段を next で呼ぶ。層の状態は入力欄 (<paramref name="states"/>) に置く。</summary>
    internal static TurnOutput KeyLayer(SessionStates states, RawTurn turn, Next<Turn> next)
    {
        var (layer, output) = KeyInput.Handle(states.Layer, turn, next);
        states.Layer = layer;
        return output;
    }

    /// <summary>入力欄 1 つ分の状態を作る。</summary>
    public static ImeSessionState Create(ImeEnv env)
    {
        env.UserDictionary?.Refresh();
        return new ImeSessionState { Features = NewStates() };
    }

    public static void Close(ImeSessionState state, ImeEnv env, ImeField? field = null)
    {
        field ??= state.Field;
        if (!CompositionController.IsComposing(state.Composition) || ImeFields.IsPassword(field)) return;
        state.Field = field;
        if (ImeFields.ForbidsLearning(field)) CompositionController.MarkPrivate(state.Composition);
        new SessionCore(state, env, before: null).CommitPending();
    }

    public static ImeOutput Handle(ImeSessionState state, ImeEnv env, ImeEvent e, long rev)
    {
        var field = e.Field ?? state.Field;
        // 変換中はキャレットの後ろの文字が変わらないので、変換中の文字が無いときに読んだ後ろの文字を使い続ける。
        // Firefox (IBus) は、変換中の後ろの文字を、反映の遅れた入力欄の文字から最新の変換中の文字の長さだけ除いて作るので、
        // 変換中の文字が縮むと前の変換中の文字の末尾が残る (UIのすbet → UIのすべて で t が残り、英単語の前後のスペースが入った。#3165)
        if (e.Field is { Composing: true } && state.Field is { } previous) field = e.Field with { After = previous.After };
        if (ImeFields.ForbidsLearning(field)) CompositionController.MarkPrivate(state.Composition);
        if (ImeFields.IsPassword(field)) return HandlePassword(state, env, e, rev);
        state.Field = field;
        var active = ImeFields.IsActive(env.Environment, env.Settings, state.Field);
        SessionCore.ApplyFacts(state, e, env.Settings);
        // 変換の結果はキーを押している間にも届く。ほかの出来事のあとは、直前のキーだけを取り消せない
        if (e is not (ImeEvent.ConversionFinished or ImeEvent.LastKeyUndone)) state.BeforeLastKey = null;
        var core = new SessionCore(state, env, CodeLines.LineBefore(state, e.Field));
        var output = Run(state.Features, new RawTurn(e, core) { Active = active });
        CodeLines.TrackLine(state, e, output.Result);
        return new(core.StateAfter(e, active, output, rev), output.Result);
    }

    /// <summary>パスワード欄に入った・パスワード欄の出来事。受け持たずに、前の入力と入力欄の中身を捨てる。</summary>
    private static ImeOutput HandlePassword(ImeSessionState state, ImeEnv env, ImeEvent e, long rev)
    {
        if (!ImeFields.IsPassword(state.Field))
        {
            new SessionCore(state, env, before: null).CancelPending();
            state.Features = NewStates();
            state.UnreadableCode = false;
            state.Line.Clear();
            // 秘密欄の周辺文字列や選択範囲をセッションに残さない。
            state.Field = new ImeField { Traits = [ImeTrait.Password] };
        }
        if (e.ImeOpen is { } open) CompositionController.SetDirect(state.Composition, !open);
        return new(ImeStates.InitialState(false, !CompositionController.IsDirect(state.Composition), env.Settings, field: null, entered: false, rev), SessionCore.Pass);
    }
}
