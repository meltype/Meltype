// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Text;
using System.Collections.Immutable;
using Meltype.Composition;
using Meltype.Config;
using Meltype.Conversion;
using Meltype.Input;

namespace Meltype.Ime;

/// <summary>
/// 入力欄 1 つ分のコア機能 (変換ボックス・入力モード・コードの行)。出来事ごとに作り、ミドルウェアの Turn に載せる。
/// Before は、出来事の始めに入力欄の事実を反映した後のキャレットの前 (コードの入力欄で届かなければ、推測した行。<see cref="CodeLines.LineBefore"/>)。
/// 状態は State に置き、このクラスは出来事の間だけ使う。
/// ここに置くのは、2 つ以上のミドルウェア (Ime/Features) が読み書きする状態と操作だけ。1 つのミドルウェアしか使わない状態はそのミドルウェアの状態にし、
/// 共有したいのがロジックだけなら純粋関数にする。このクラスはミドルウェアを呼ばない (ミドルウェアが要るものは引数で受け取る)。
/// </summary>
internal sealed class SessionCore(ImeSessionState state, ImeEnv env, string? before)
{
    public ImeSessionState State { get; } = state;

    public ImeEnv Env { get; } = env;

    public string? Before { get; } = before;

    public Settings Settings => Env.Settings;

    /// <summary>
    /// キーを処理するときのキャレットの前。入力欄 (State.Field。出来事に入力欄が付いていなければ前の出来事のもの) から求める。
    /// Before は出来事に付いてきた入力欄から求めるので、出来事に入力欄が付いていないときに違う。
    /// </summary>
    public string? FieldBefore => CodeLines.LineBefore(State, State.Field);

    public static SessionResult Pass => new(false, [], null);

    /// <summary>キーをアプリに通さず、表示を消す (view が null)。変換中の表示を残すなら <see cref="ConsumeKey"/>。</summary>
    public static SessionResult Consumed => new(true, [], null);

    // ==== 変換ボックスの状態 ====

    /// <summary>英数 (直接入力) か。true の間はキーをすべてアプリに渡す (Mac の「英数」キー、「かな」キーで戻す)。</summary>
    public bool Direct => CompositionController.IsDirect(State.Composition);

    /// <summary>変換ボックスに何か入っているか。</summary>
    public bool IsComposing => CompositionController.IsComposing(State.Composition);

    /// <summary>変換して候補を選んでいるか。</summary>
    public bool IsConverting => CompositionController.IsConverting(State.Composition);

    public void SetDirect(bool direct) => CompositionController.SetDirect(State.Composition, direct);

    /// <summary>入力中に Ctrl と一緒に押すと、変換ボックスで使うキー。</summary>
    public ImmutableArray<int> ComposingControlKeys() => CompositionController.ComposingControlKeys(State.Composition, Env.Keymap);

    // ==== 入力モード ====

    /// <summary>表示するモードが日本語か。コードの行で英数のまま通す位置なら英数。</summary>
    public bool ShowsJapanese() => !Direct && !CodeLines.CodeEnglishAt(State, Before, Settings);

    /// <summary>
    /// 表示するモードを japanese にする。変換中なら確定してから。日本語にするときは、コードの行もその行だけ日本語にする。
    /// 英数にするとき、toggle (日本語 ⇔ 英数の切り替え) は、日本語にしていたコードの行を英数に戻すだけで IME を開いたままにする。
    /// そうでなければ (英数キー・無変換) 直接入力にする。
    /// </summary>
    public TurnOutput Switch(bool japanese, bool toggle)
    {
        var result = IsComposing ? CommitPending() : Consumed;
        if (japanese)
        {
            SetDirect(false);
            if (CodeLines.CodeEnglishAt(State, Before, Settings)) CodeLines.SetCodeLine(State, true, Before, Settings);
        }
        else
        {
            var codeLineReset = CodeLines.SetCodeLine(State, false, Before, Settings);
            if (!toggle || !codeLineReset) SetDirect(true);
        }
        return new(result, ModeRequested: true);
    }

    // ==== 出来事の始めと終わり ====

    /// <summary>出来事に付いてきた事実 (OS の IME の開閉・キャレットの移動・入力欄の種類) を反映する。</summary>
    public static void ApplyFacts(ImeSessionState state, ImeEvent e, Settings settings)
    {
        // OS の IME の開閉が変わった (アプリ・Windows が変えた・ほかのフロントの操作): 本体のモードを合わせる
        if (e.ImeOpen is { } open && CompositionController.IsDirect(state.Composition) == open)
            CompositionController.SetDirect(state.Composition, !open);
        if (e is ImeEvent.WithCaret { Caret: var caret })
        {
            if (caret.Moved) CompositionController.ForgetLastCommit(state.Composition);
            if (caret.PassedKey is { } vk) CodeLines.CaretMoved(state, vk, caret.Ctrl);
            // 入力欄を出入りした (入った知らせだけで、出た知らせが来ないこともある)
            if (caret.FocusLeft || caret.FocusEntered) CodeLines.ForgetCodeLine(state);
        }
        if (e.Field is not { } field) return;
        // エディターとターミナルを行き来した (VS Code など、同じ入力欄の本体のまま)・コードの入力欄でなくなった: 日本語にしていたら英数に戻す
        if (CodeLines.CodeFocusOf(field, settings) is { } focus)
            state.Code = focus == CodeFocus.None ? null : state.Code is { } code && code.Terminal == (focus == CodeFocus.Terminal) ? code : new CodeField(focus == CodeFocus.Terminal);
        // コードの入力欄でキャレットの前を読めないと、コードの行として英数にする。読めない入力欄を調べられるように、変わったときだけ書く
        var unreadable = CodeLines.CodeInput(state) && field.Before is null;
        if (unreadable != state.UnreadableCode)
        {
            state.UnreadableCode = unreadable;
            Diagnostics.Log.Decision(unreadable
                ? $"コードの入力欄で、キャレットの前の文字が届かないので、コードの行として英数にします (アプリ: {field.App ?? "不明"})"
                : "コードの入力欄で、キャレットの前の文字が届くようになりました");
        }
    }

    /// <summary>最後のミドルウェア。出来事の種類ごとに変換ボックスを呼ぶ。view が null だと、フロントは変換中の表示を消すので、表示を変えない出来事は今の表示を返す。</summary>
    public static TurnOutput Dispatch(Turn turn)
    {
        var core = turn.Core;
        var active = turn.Active;
        return turn.Event switch
        {
            SessionEvent.Key key => active ? core.ComposeKey(key.Pressed) : core.Leave(),
            SessionEvent.Kana kana => active ? core.ComposeKana(kana.Rewrite) : core.Leave(),
            SessionEvent.Released => core.Unchanged(),
            SessionEvent.Other other => Dispatch(core, active, other.Event),
            _ => throw new InvalidOperationException(),
        };
    }

    private static TurnOutput Dispatch(SessionCore core, bool active, ImeEvent.NonKey e) => e switch
    {
        ImeEvent.ModeToggleRequested => active ? core.Switch(!core.ShowsJapanese(), toggle: true) : core.Unchanged(),
        ImeEvent.JapaneseModeSelected => active ? core.Switch(true, toggle: false) : core.Unchanged(),
        ImeEvent.AlphanumericModeSelected => active ? core.Switch(false, toggle: false) : core.Unchanged(),
        ImeEvent.CommitRequested => core.CommitPending(),
        ImeEvent.CommittedByApp => core.CommittedOutside(),
        ImeEvent.CandidateClicked clicked => clicked.CommitThroughClause && !active ? core.Unchanged()
            : core.Candidate(clicked.Index, clicked.CommitThroughClause ? new CandidateAction.ChooseAndCommit() : new CandidateAction.Choose()),
        ImeEvent.CandidateHighlighted highlighted => core.Candidate(highlighted.Index, new CandidateAction.Highlight()),
        ImeEvent.LastKeyUndone => active && core.UndoLastKey() is { } undone ? undone : core.Unchanged(),
        ImeEvent.ConversionFinished => active && core.RefreshConversion() is { } refreshed ? refreshed : core.Unchanged(),
        ImeEvent.CaretMoved or ImeEvent.StateRequested or ImeEvent.InstanceDestroyed => core.Unchanged(),
        _ => throw new InvalidOperationException(),
    };

    /// <summary>出来事を処理した後にフロントに返す状態。</summary>
    public ImeState StateAfter(ImeEvent e, bool active, TurnOutput output, long rev)
    {
        var settings = Settings;
        var result = output.Result;
        // キーでアプリの文字が変わったあとの位置は、フロントが次の出来事 (caret) で知らせる
        var japanese = ShowsJapanese();
        // 変換・無変換・英数・かな などモードを選ぶキーは、もうそのモードでも、押せたことと今のモードが分かるように表示する (#1943)
        var indicate = output.ModeRequested && settings.EffectiveModeIndicator != ModeIndicatorTiming.Never ||
            ImeFields.AnnouncesFocus(e) && settings.EffectiveModeIndicator == ModeIndicatorTiming.OnSwitchAndFocus;
        return new ImeState
        {
            HandlesInput = active,
            ImeOpen = !Direct,
            LanguageMode = active && japanese ? ImeLanguageMode.Japanese : ImeLanguageMode.Alphanumeric,
            ModeIndicatorMs = active && indicate && result.View is null ? ImeStates.ModeIndicatorMs : 0,
            Capture = State.Capture.For(active, Direct, japanese, settings, ComposingControlKeys()),
            Revision = rev,
        };
    }

    // ==== 変換ボックスの操作 ====

    /// <summary>
    /// キー入力層が出したキーを 1 つ処理する。入力モードを切り替えるキーの意味は ModeKeys が決めるので、ここでは見ない。
    /// </summary>
    /// <param name="slashAtStart">打ち始めの / を中黒 (・) にするか (SigilWords)。</param>
    public SessionResult ComposeKey(PressedKey key, bool slashAtStart = false)
    {
        var settings = Settings;
        if (Direct || !settings.Enabled) return Unchanged();
        var now = Env.NowMs;
        RefreshUserDictionary(now);
        var before = State.Composition.Scene;
        var press = new KeyPress(key.Vk, key.Char, key.Shift, key.Ctrl, key.Alt, key.Command, now);
        var result = Call(CompositionEnvFor(slashAtStart), (State.Composition, press), static (c, arg) => CompositionController.Press(arg.Composition, c, arg.press));
        // アプリに渡したキー (変換していないときの BackSpace・矢印・Enter など) はキャレットを動かすかもしれない。
        // 直前の確定を次の語の文脈に使わない
        if (!result.Consumed && !IsComposing) ForgetLastCommit();
        // キーが前の入力を確定したときは、そのキーから新しい入力が始まっている
        if (result.Consumed && IsComposing) State.BeforeLastKey = result.Commits.Count > 0 ? CompositionScene.Idle.Instance : before;
        return result;
    }

    /// <summary>かなの配列で打ったかな (<see cref="SessionEvent.Kana"/>) で、変換ボックスの最後の未確定の読みを書き換える。</summary>
    public SessionResult ComposeKana(Func<char?, string> rewrite)
    {
        RefreshUserDictionary(Env.NowMs);
        return Call(CompositionEnvFor(), c => CompositionController.TypeKana(State.Composition, c, rewrite));
    }

    /// <summary>
    /// 変換・無変換・ひらがな/カタカナ キー。設定「入力中のキーの役割を分ける」が ON (無変換は「無変換でカタカナを切り替える」が ON でもよい) で入力中なら、変換ボックスで処理する (issue #199)。
    /// そうでなければ null (入力モードの切り替えに使う)。
    /// </summary>
    public SessionResult? HandleRoleKey(int vk)
    {
        if (vk is not (VirtualKeys.Convert or VirtualKeys.NonConvert or VirtualKeys.Kana)) return null;
        // 無変換でのカタカナ切り替えは、役割を分ける設定が OFF でも働く (CompositionController 側で NonConvertCyclesKana を見る)
        var settings = Settings;
        if (State.Composition.Scene is not CompositionScene.WithInput input || Direct) return null;
        if (!(settings.SeparateKeyRoles || vk == VirtualKeys.NonConvert && CompositionLifecycle.NonConvertCyclesKana(input, settings))) return null;
        return ComposeKey(PressedKey.CommandKey(vk));
    }

    /// <summary>フォーカスが外れたときなど。未確定の内容をそのまま確定する。</summary>
    public SessionResult CommitPending()
    {
        var result = Call(CompositionEnvFor(), c => CompositionController.CommitPending(State.Composition, c));
        CompositionController.ResetContext(State.Composition);
        return result;
    }

    /// <summary>OS が変換中の文字を表示のまま確定した: 本体も確定したことにする。</summary>
    public SessionResult CommittedOutside()
    {
        Call(CompositionEnvFor(), c => CompositionController.CommitPending(State.Composition, c));
        CompositionController.ResetContext(State.Composition);
        return Consumed;
    }

    /// <summary>受け持たなくなった (一時停止・動作モードの変更): 変換中の内容は確定して、キーはアプリに通す。</summary>
    public SessionResult Leave() => IsComposing ? CommitPending() with { Consumed = false } : Pass;

    /// <summary>パスワード欄に移ったとき、未確定入力と前の欄の文脈を確定せずに捨てる。</summary>
    public void CancelPending()
    {
        CompositionController.CancelPending(State.Composition);
        State.ShownView = null;
        State.Code = null;
    }

    /// <summary>
    /// このセッションの外でキャレットが動いた (OS の IME がアプリに通したキー・クリック・別の入力欄に移った) とき。
    /// 自分の確定の記録を、次の語の文脈に使わないようにする。
    /// </summary>
    public void ForgetLastCommit() => CompositionController.ForgetLastCommit(State.Composition);

    /// <summary>
    /// 文字を伴わない・扱えないキーを、変換ボックスの状態を変えずにアプリへそのまま渡す (Consumed = false)。
    /// 不正な C ABI の引数で不正な文字列を作らないための経路。
    /// </summary>
    public SessionResult PassThrough() => Unchanged();

    /// <summary>
    /// 未確定の内容を、変換ボックスに入れない文字 next の前で確定したうえで、元の OS イベントを 1 回だけアプリへ通す (Consumed = false)。
    /// 補助面の文字 (非 BMP) を char へ切り詰めずに渡すための経路。確定と pass-through を二重に行わない。
    /// </summary>
    public SessionResult CommitAndPassThrough(Rune next)
    {
        var result = Call(CompositionEnvFor(), c => CompositionController.CommitBefore(State.Composition, c, next));
        CompositionController.ResetContext(State.Composition);
        return result;
    }

    /// <summary>入力の内容を変えない出来事 (フォーカス・キャレットの知らせなど) の結果。表示は今のまま (変換中ならその表示)。</summary>
    public SessionResult Unchanged()
    {
        var view = State.ShownView is { } shown ? SessionResult.ForFront(shown, Settings.ShowsGuide, Settings.NumberKeysSelectCandidates) : null;
        return new SessionResult(false, [], view);
    }

    /// <summary>キーをアプリに通さず、何もしない。入力中の表示は今のまま返す (view が null だと、クライアントは変換中の表示を消す)。</summary>
    public SessionResult ConsumeKey() => Unchanged() with { Consumed = true };

    /// <summary>直前のキーを打つ前に戻す。戻せなければ null。</summary>
    public SessionResult? UndoLastKey()
    {
        if (State.BeforeLastKey is not { } before) return null;
        State.BeforeLastKey = null;
        return Call(CompositionEnvFor(), c => CompositionController.Restore(State.Composition, c, before));
    }

    /// <summary>背景の変換の結果が届いたとき (変換エンジンの ResultReady を入力スレッドに移して呼ぶ)。表示が変わらないなら null (入力していない・候補を開いている)。</summary>
    public SessionResult? RefreshConversion() => Call(CompositionEnvFor(), c => CompositionController.RefreshConversion(State.Composition, c));

    /// <summary>候補の一覧の index 番目をクリックした・選択を動かしたとき。</summary>
    public SessionResult Candidate(int index, CandidateAction action) => Call(CompositionEnvFor(), c => CompositionController.Candidate(State.Composition, c, index, action));

    /// <summary>入力欄を作り直さないフロント (Meltype キーボード) でも、外で変えたユーザー辞書を使う。</summary>
    private void RefreshUserDictionary(long now)
    {
        if (!IsComposing) Env.UserDictionary?.RefreshThrottled(now);
    }

    /// <summary>変換ボックスを呼び、出した表示を覚える (表示を作り直さない出来事は、この表示を返す)。</summary>
    private T Call<T>(CompositionEnv composition, Func<CompositionEnv, T> run)
    {
        var result = run(composition);
        if (composition.Output.View is { } shown) State.ShownView = shown.View;
        return result;
    }

    private TResult Call<TArg, TResult>(CompositionEnv composition, TArg arg, Func<CompositionEnv, TArg, TResult> run)
    {
        var result = run(composition, arg);
        if (composition.Output.View is { } shown) State.ShownView = shown.View;
        return result;
    }

    /// <summary>変換ボックスの処理に渡す、今の設定と入力欄の状態。</summary>
    private CompositionEnv CompositionEnvFor(bool slashAtStart = false)
    {
        var (state, env, settings) = (State, Env, Settings);
        var lateResults = env.Parts.LateResults();
        var before = CodeLines.LineBefore(state, state.Field);
        var memo = state.ContextMemo;
        CompositionEnv composition = new(env.Parts.Detector, env.Parts.Conversion, settings.LearningEnabled ? env.Parts.Services : env.Parts.Services.WithoutLearning(), settings)
        {
            Keymap = env.Keymap,
            PrivateField = ImeFields.ForbidsLearning(state.Field),
            Selection = state.Field?.Selection,
            Utility = env.Parts.Utility,
            Before = before,
            After = state.Field?.After,
            LateResults = lateResults,
            ShowTypingCandidates = state.Field?.ShowTypingCandidates == true,
            WaitsForAnswers = !lateResults,
            Shown = state.ShownView,
            SlashAtStart = slashAtStart,
            Context = memo.Getter,
        };
        memo.Begin(composition);
        return composition;
    }
}
