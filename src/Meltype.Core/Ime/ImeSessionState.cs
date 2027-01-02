// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Text;
using System.Collections.Immutable;
using Meltype.Composition;
using Meltype.Config;
using Meltype.Conversion;
using Meltype.Dictionary;
using Meltype.Input;

namespace Meltype.Ime;

/// <summary><see cref="ImeSession"/> の処理が使う、入力欄の状態でないもの。<see cref="ImeHost"/> が出来事ごとに渡す。</summary>
/// <param name="Settings">設定 (config.json)。出来事の始めに 1 回読んだもの。</param>
/// <param name="Keymap">Settings から作ったキーの働き。</param>
internal sealed record ImeEnv(IImeEnvironment Environment, SessionParts Parts, Settings Settings, Keymap Keymap)
{
    public UserDictionary? UserDictionary => Parts.Services.UserDictionary;

    /// <summary>今の時刻 (ミリ秒)。</summary>
    public long NowMs => Parts.Time.GetTimestamp() / (Parts.Time.TimestampFrequency / 1000);
}

/// <summary>入力欄 1 つ分の状態 (データだけ)。処理はコア機能 (<see cref="SessionCore"/>) とミドルウェア (<see cref="ImeSession.Pipeline"/>) が受け取って書き換える。</summary>
internal sealed class ImeSessionState
{
    public ImeField? Field;

    // 最後に出した表示 (隠したら null)。表示を作り直さない出来事は、この表示を返す (CompositionEnv.Shown)
    public CompositionView? ShownView;

    public bool UnreadableCode;

    // ワークアラウンド: この入力欄の今の行のうち、本体が知っている文字 (通したキーの文字と確定した文字)。
    // キャレットが打つ以外で動いたら、空 (作ったときと同じ状態) に戻す
    public readonly StringBuilder Line = new();

    // ---- 変換ボックスへの入力 (コードの行・/command・英数状態) ----
    public readonly CompositionState Composition = new();

    /// <summary>直前のキーを打つ前の場面 (<see cref="ImeEvent.LastKeyUndone"/> で戻す)。戻せなければ null。</summary>
    public CompositionScene? BeforeLastKey;

    /// <summary>
    /// コードの入力欄 (コードの入力欄でなければ null)。コードの入力欄ではコメント・文字列以外を直接入力する。コメント・文字列の中かは、
    /// フロントが渡すキャレットの前の文字 (before) だけで決め、打ったキーから行を追いかけない。
    /// </summary>
    public CodeField? Code;

    // ミドルウェアとキー入力層の状態 (ImeSession.NewStates が作る)
    public required SessionStates Features;

    /// <summary>出来事の中で確定が変わるまで使い回す文脈のキャッシュ。</summary>
    public CompositionContextMemo ContextMemo => field ??= new(Composition);

    /// <summary>フロントに返す状態の <see cref="ImeState.Capture"/>。条件が同じ間は作り直さない。</summary>
    public readonly CaptureMemo Capture = new();
}

/// <summary>
/// <see cref="ImeStates.Capture"/> の結果。入力欄の状態と設定から作るので、同じ条件の間は作り直さない
/// (キーごとに <see cref="ImeState"/> を返すので、条件が変わらない限り同じ値になる)。
/// <see cref="Settings"/> は書き換えられるので、参照ではなく <see cref="ImeStates.Capture"/> が読む値で比べる (Keymap.IsFor と同じ)。
/// </summary>
internal sealed class CaptureMemo
{
    private ImeCapture? _capture;

    // _capture を作ったときの条件
    private Key _key;

    public ImeCapture For(bool active, bool direct, bool japanese, Settings settings, ImmutableArray<int> composingControlKeys)
    {
        var controlKeys = composingControlKeys.IsDefault ? [] : composingControlKeys;
        if (_capture is { } cached && _key.Matches(active, direct, japanese, settings, controlKeys)) return cached;
        var built = ImeStates.Capture(active, direct, japanese, settings, controlKeys);
        _key = new(active, direct, japanese, CaptureSettings.Of(settings), controlKeys);
        return _capture = built;
    }

    private readonly record struct Key(bool Active, bool Direct, bool Japanese, CaptureSettings Settings, ImmutableArray<int> ControlKeys)
    {
        public bool Matches(bool active, bool direct, bool japanese, Settings settings, ImmutableArray<int> controlKeys)
        {
            if (Active != active || Direct != direct || Japanese != japanese || !Settings.Matches(settings)) return false;
            if (ControlKeys == controlKeys) return true;
            if (ControlKeys.Length != controlKeys.Length) return false;
            for (var i = 0; i < ControlKeys.Length; i++)
                if (ControlKeys[i] != controlKeys[i]) return false;
            return true;
        }
    }

    /// <summary><see cref="ImeStates.Capture"/> が読む設定の値。</summary>
    private readonly record struct CaptureSettings(SpaceWidth SpaceWidth, InputLayout InputLayout, bool AltKeys, ToggleShortcut[] ToggleShortcuts)
    {
        public static CaptureSettings Of(Settings settings) =>
            new(settings.SpaceWidth, settings.InputLayout, settings.AltKeysSwitchKeyboard, [.. settings.EffectiveToggleShortcuts]);

        // 設定の一覧 (ToggleShortcuts) は同じリストが書き換えられることがあるので、複製したスナップショットと比べる
        public bool Matches(Settings settings) =>
            SpaceWidth == settings.SpaceWidth && InputLayout == settings.InputLayout && AltKeys == settings.AltKeysSwitchKeyboard &&
            SameToggleShortcuts(settings.EffectiveToggleShortcuts);

        private bool SameToggleShortcuts(IReadOnlyList<ToggleShortcut> current)
        {
            if (ToggleShortcuts.Length != current.Count) return false;
            for (var i = 0; i < ToggleShortcuts.Length; i++)
                if (ToggleShortcuts[i] != current[i]) return false;
            return true;
        }
    }
}

/// <summary>
/// ミドルウェアとキー入力層の状態。Raw はキー入力層より前の段 (ImeSession.RawPipeline)、Typed は後ろの段 (ImeSession.Pipeline) のミドルウェアの状態で、
/// ミドルウェアと同じ並び。Layer はキー入力層 (ImeSession.Layer) の状態。
/// Runner と Next は状態とミドルウェアの並びをつないだもので、出来事ごとに作り直さないよう入力欄を作るときに 1 回だけ作る。
/// </summary>
internal sealed class SessionStates
{
    public readonly object[] Raw;

    public KeyLayerState Layer;

    public readonly object[] Typed;

    /// <summary>キー入力層より前の段を、つないだ並びで処理する。</summary>
    public readonly SessionPipeline<RawTurn>.Runner RawRunner;

    /// <summary>キー入力層より後ろの段を、つないだ並びで処理する。</summary>
    public readonly SessionPipeline<Turn>.Runner TypedRunner;

    /// <summary>キー入力層 (<see cref="KeyInput"/>) から後ろの段を呼ぶ関数。</summary>
    public readonly Next<Turn> TypedNext;

    /// <summary>キー入力層より前の段の終わり。キー入力層を呼ぶ。</summary>
    public readonly Next<RawTurn> RawLast;

    public SessionStates(object[] raw, KeyLayerState layer, object[] typed)
    {
        Raw = raw;
        Layer = layer;
        Typed = typed;
        var typedRunner = ImeSession.Pipeline.CreateRunner(typed, SessionCore.Dispatch);
        TypedRunner = typedRunner;
        TypedNext = typedRunner.Run;
        // キー入力層の状態はこの入力欄のものなので、this の Layer を書き換える
        var rawRunner = ImeSession.RawPipeline.CreateRunner(raw, turn => ImeSession.KeyLayer(this, turn, TypedNext));
        RawRunner = rawRunner;
        RawLast = rawRunner.Run;
    }
}

/// <summary>
/// コードの入力欄。Terminal はターミナルか。JapaneseLine は 半角/全角 で、コードの行でも日本語にしている (改行しても続ける。Meltype キーボードと同じ)。
/// エディターとターミナルを行き来したら・コードの入力欄に入り直したら、JapaneseLine は false から始める。
/// </summary>
internal sealed record CodeField(bool Terminal, bool JapaneseLine = false);

/// <summary>1 出来事内で 1 つの <see cref="CompositionEnv"/> が非入れ子で動く前提で文脈取得デリゲートを再利用する。</summary>
internal sealed class CompositionContextMemo(CompositionState composition)
{
    private CompositionEnv? _env;
    private int _version = -1;
    private TextContext _context = Conversion.TextContext.None;

    public Func<TextContext> Getter => field ??= Get;

    public void Begin(CompositionEnv env)
    {
        _env = env;
        _version = -1;
    }

    private TextContext Get()
    {
        var version = composition.ContextVersion;
        if (_version != version)
        {
            _context = CompositionContext.ContextOf(composition, _env!);
            _version = version;
        }
        return _context;
    }
}
