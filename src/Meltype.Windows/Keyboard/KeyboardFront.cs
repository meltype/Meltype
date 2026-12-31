// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;
using Meltype.Config;
using Meltype.Diagnostics;
using Meltype.Ime;
using Meltype.Input;

namespace Meltype.Keyboard;

/// <summary>
/// Meltype キーボード: キーボードフックのフロント。TSF の DLL と同じく、事実を <see cref="ImeHost"/> に送り、返ってきた確定・表示・受け取るキーに従う。
///   フックのスレッド: 受け取るキー (state.capture。変換中はすべて) を握りつぶして順番どおりに並べ、UI スレッドで ImeHost に送る。
///   並んでいる間・処理している間・変換中は、後のキーとクリックも並べる (確定した文字を追い越さない)。本体が使わなかった入力は送り直す。
///   アプリに通したキー・クリック・フォーカスの移動は caret で知らせる。入力欄の文字は UI Automation で読めたときだけ送る。
///   確定は SendInput (アプリ別設定によっては貼り付け)、変換中の文字は変換ボックス (CompositionWindow) に出す。
/// Windows の IME (Microsoft IME など) は、二重に変換しないように閉じておく。
/// </summary>
internal sealed class KeyboardFront : IImeEnvironment, IDisposable
{
    private const string Instance = "keyboard";

    /// <summary>Windows の IME の ON/OFF を切り替えるときに、応答を待つ時間。</summary>
    private const int ImeTimeoutMs = 300;

    /// <summary>
    /// Windows の IME の状態を読む間隔。ゲームのチャット欄が開いたことを、チャットで打ち始める最初の文字より先に知るために短くする
    /// (チャットを開いてから最初の文字を打つまでは、早くても 0.3 秒ほどかかる)。
    /// </summary>
    private const int PollMs = 100;

    private readonly Control _invoker;
    private readonly CompositionService _composition;
    private readonly ForegroundTracker _foreground = new();
    private readonly KeyInjector _injector = new();
    private readonly ImeHost _host;
    private readonly Func<string?> _otherTipVersion;
    private readonly System.Threading.Timer _pollTimer;
    private readonly InputLane<Input, FieldFacts> _lane;
    // 押している物理キー (自動の繰り返しを見分ける・ImeKeyRelease.Interrupted) と、押下・マウスのボタンの押下の通し番号。フックのスレッドだけが使う
    private readonly Dictionary<int, Down> _held = [];
    private long _presses;
    // 本体が使った押下 (離したこともアプリに通さない)。_lane.Gate で守る
    private readonly HashSet<int> _consumed = [];
    // 本体に送った押下 (離したことも送る)。_lane.Gate で守る
    private readonly HashSet<int> _sent = [];
    private volatile bool _composing;
    private volatile ImeState _state;
    // 押下を本体に送った左右の Alt (ImeCapture.AltKeys) と、押している間にほかのキー・マウスのボタンを押したか。フックのスレッドだけが使う
    private int _alt;
    private bool _altInterrupted;
    // 本体の状態を古くする出来事 (フォーカスの移動・IME の入力コンテキスト・設定) の回数と、いまの状態を本体に聞き始めたときの回数。
    // 入力欄を調べ終わるのを待っている間にもフォーカスは移るので、受け取った後も古いままかを回数で見分ける
    private int _changes = 1;
    private int _stateChanges;
    // フォーカスが移ってから、本体の状態をまだ受け取っていない (その間は、入力欄にフォーカスがあればキーを本体に聞く)
    private bool Stale => Volatile.Read(ref _changes) != Volatile.Read(ref _stateChanges);
    private int _polling;
    // 前面のウィンドウに IME の入力コンテキストが結び付いているか (PollSystemIme が読む。ImeTrait.ImeContext)
    private volatile bool _imeContext;
    // IME の入力コンテキストが外れているのを最後に見たウィンドウ。PollSystemIme のスレッドだけが使う
    private IntPtr _detachedSeenIn;
    private IntPtr _lastLayout;
    private long _lastForcedClose;
    private int _forcedCloses;
    private readonly VrChatTyping _vrChatTyping = new();

    /// <summary>
    /// 並べる入力。Key だけなら離したキー (Release は、押下を本体に送っていたら送る解放)、Event は押したキー、AltRelease は本体に答えを聞いて送り直す左右の Alt の解放、
    /// Caret はアプリに通した入力の知らせ。Notice は、アプリに通した左右の Alt の押下の知らせ (Caret と同じく、後のキーを並ばせない)。
    /// </summary>
    private readonly record struct Input(KeyEvent? Key = null, MouseButtonEvent? Mouse = null, ImeKey? Event = null, ImeKeyRelease? Release = null,
        ImeKeyRelease? AltRelease = null, ImeCaret? Caret = null, bool Notice = false)
    {
        public bool Waits => Caret is null && !Notice;
    }

    /// <summary>本体に送る入力欄の事実と、調べ始めたときの <see cref="_changes"/>。Field が null なら事実を送らない。</summary>
    private readonly record struct FieldFacts(ImeField? Field, int Changes);

    /// <summary>押している物理キー。Presses は押したときの _presses、HeldOthers は押したときにほかのキーを押していたか。</summary>
    private readonly record struct Down(long Presses, bool HeldOthers);

    /// <param name="createHost">入力の本体を作る (設定は本体に渡す。フロントは読まない)。</param>
    /// <param name="otherTipVersion">登録済みの、別のビルドの Meltype IME の版 (<see cref="IImeEnvironment.OtherTipVersion"/>)。</param>
    public KeyboardFront(Control invoker, CompositionService composition, Func<IImeEnvironment, ImeHost> createHost, Func<string?> otherTipVersion)
    {
        _invoker = invoker;
        _composition = composition;
        _otherTipVersion = otherTipVersion;
        _host = createHost(this);
        _lane = new(TryPost, input => input.Waits, GatherAsync, Process, OnInputFailed);
        _state = new ImeState { Capture = new ImeCapture() };
        composition.Focus.TreatsWindowAsTextInput = () => WindowInputApps.Contains(_foreground.Current.ProcessName);
        composition.Focus.ForegroundProcessName = () => _foreground.Current.ProcessName;
        // 入力欄でない所・パスワード欄に移った: 本体が受け持たなくなったら、変換中の文字は入れる先が無いので捨てる
        composition.Focus.CaptureLost += _ => Post(() =>
        {
            // 変換を始めたときに読んだ入力欄でなく、移った先の入力欄で判断する
            _fieldAtComposition = null;
            if (_composing && !Send(new ImeEvent.StateRequested(), LatestFacts(), apply: false).State.HandlesInput) Abandon();
        });
        // 変換の答えで作り直すのは、このフロントの変換中の表示だけ (Meltype IME で打っているときの答えでは何もしない)
        composition.ConversionReady += () => Post(() =>
        {
            if (_composing) Send(new ImeEvent.ConversionFinished(), LatestFacts());
        });
        _pollTimer = new System.Threading.Timer(_ => PollSystemIme(), null, PollMs, PollMs);
    }

    /// <summary>入力モード (トレイのアイコン)。</summary>
    public bool Japanese => _state.LanguageMode == ImeLanguageMode.Japanese;

    /// <summary>入力モードが変わった (UI スレッドで呼ぶ)。</summary>
    public event Action? ModeChanged;

    // ---- IImeEnvironment ----

    public InputMode? InputMethod => InputMode.Keyboard;

    public string? ClipboardText => CompositionService.ClipboardText;

    public string? OtherTipVersion => _otherTipVersion();


    // ---- フックのスレッド ----

    /// <summary>キーを受け取る (true ならアプリに渡さない)。</summary>
    public bool OnKey(KeyEvent e)
    {
        var repeat = false;
        ImeKeyRelease? release = null;
        if (e.IsDown)
        {
            repeat = _held.ContainsKey(e.PhysicalId);
            if (!repeat) _held[e.PhysicalId] = new Down(++_presses, _held.Count > 0);
            if (_alt != 0 && e.Vk != _alt) _altInterrupted = true;
        }
        else if (_held.Remove(e.PhysicalId, out var down))
            release = new ImeKeyRelease(e.ShortcutKey, down.HeldOthers || down.Presses != _presses, Physical(e));
        var input = new Input(e, Event: e.IsDown ? KeyOf(e, repeat) : null, Release: release);
        // 左右の Alt: 単独押しかは本体が決める。押下は知らせてからアプリに通し、解放は止めて本体の答えで送り直す (ImeCapture.AltKeys)。
        // 管理者として動くアプリには送り直した解放が届かない (UIPI) ので、知らせずにそのまま通す
        var alt = e.Vk is VirtualKeys.LMenu or VirtualKeys.RMenu;
        var state = _state;
        var announce = alt && e.IsDown && !repeat && state.HandlesInput && !Stale && state.Capture.AltKeys && ForegroundTracker.CanSendInputTo(_foreground.Current);
        if (announce)
        {
            _alt = e.Vk;
            _altInterrupted = false;
        }
        var altRelease = alt && e.IsUp && _alt == e.Vk;
        if (altRelease) _alt = 0;
        lock (_lane.Gate)
        {
            if (altRelease) return Enqueue(input with { AltRelease = new ImeKeyRelease(e.Vk, _altInterrupted) });
            if (_lane.Holding || _composing || e.IsUp && _sent.Contains(e.PhysicalId)) return Enqueue(input);
            if (e.IsUp) return UpOutside(e);
            if (announce)
            {
                Enqueue(input with { Key = null, Notice = true });
                return false;
            }
            if (input.Event is { } key && Captures(e, key)) return Enqueue(input);
            // アプリに通したキーはキャレットを動かすかもしれない (後のキーより先に本体に知らせる)
            if (!VirtualKeys.IsModifier(e.Vk)) Enqueue(new Input(Caret: new ImeCaret { Moved = true, PassedKey = e.Vk, Ctrl = input.Event?.Ctrl == true }));
        }
        return false;
    }

    /// <summary>マウスのボタン (true ならアプリに渡さない)。変換中なら、確定してからクリックを送り直す。</summary>
    public bool OnMouseButton(MouseButtonEvent e)
    {
        var down = e.Message is Native.WM_LBUTTONDOWN or Native.WM_RBUTTONDOWN or Native.WM_MBUTTONDOWN or Native.WM_XBUTTONDOWN;
        if (down) _presses++;
        if (down && _alt != 0) _altInterrupted = true;
        lock (_lane.Gate)
        {
            if (_lane.Holding || _composing) return Enqueue(new Input(Mouse: e));
            if (!down) return false;
            _composition.Focus.NoteClick();
            _composition.Focus.Invalidate();
            Enqueue(new Input(Caret: new ImeCaret { Moved = true, PassedKey = 0 }));
        }
        return false;
    }

    /// <summary>
    /// 前面のウィンドウが変わった。変換中の文字は入れる先が無くなったので捨て、並んでいた入力はそのままアプリに通す
    /// (切り替わった先のアプリに、前のアプリの変換中の文字を入れない)。
    /// </summary>
    public void OnForegroundChanged(IntPtr window)
    {
        Interlocked.Increment(ref _changes);
        _foreground.Refresh(window);
        Abandon();
    }

    /// <summary>入力欄に入った (FocusInspector のスレッドから呼ばれる)。</summary>
    public void OnTextInputEntered() => Enqueue(new Input(Caret: new ImeCaret { Moved = true, PassedKey = 0, FocusEntered = true }));

    /// <summary>同じウィンドウの中で、フォーカスが別の要素に移った。</summary>
    public void OnFocusChanged()
    {
        Interlocked.Increment(ref _changes);
        Enqueue(new Input(Caret: new ImeCaret { Moved = true, PassedKey = 0, FocusLeft = true }));
    }

    // 受け取るキーか。本体の状態 (capture) どおりにする。ただし、フォーカスが移ってから本体の状態をまだ受け取っていないときと、
    // 本体が受け持っていないのに入力欄にフォーカスがある (UI Automation の通知が遅れた・来なかった) ときは、
    // Ctrl・Alt・Win と一緒でないキーを本体に聞く (本体が使わなければ送り直す)
    private bool Captures(KeyEvent e, ImeKey key)
    {
        if (VirtualKeys.IsModifier(e.Vk)) return false;
        var state = _state;
        var mods = (key.Shift ? (int)ShortcutModifiers.Shift : 0) | (key.Ctrl ? (int)ShortcutModifiers.Control : 0) |
            (key.Alt ? (int)ShortcutModifiers.Alt : 0) | (key.Command ? (int)ShortcutModifiers.Win : 0);
        if (state.HandlesInput && !Stale)
        {
            if (state.Capture.Shortcuts.Any(shortcut => ToggleShortcut.NormalizeKey(shortcut.Vk) == key.Vk && shortcut.Modifiers == mods)) return true;
            // テンキー (0x60〜0x6F) は文字を生んでも受け取らない (ImeCapture の契約)。配列のキーは、出す文字によらず位置で受け取る
            return (mods & ~(int)ShortcutModifiers.Shift) == 0 && e.Vk is not (>= 0x60 and <= 0x6F) &&
                (key.Physical is PhysicalKey.Windows { Extended: false } physical && state.Capture.LayoutKeys.Contains(physical.Scan) ||
                    key.Ch is > ' ' and <= '~' && state.Capture.PrintableAscii);
        }
        if ((mods & ~(int)ShortcutModifiers.Shift) != 0) return false;
        var app = _foreground.Current;
        // 本体は、チャット欄の開いていないゲームでは受け持たない。聞くとキーを止めてから送り直すことになり、操作のキーが遅れる
        if (ImeFields.IsGame(new ImeField { Traits = AppTraits(app) })) return false;
        // 調べ直しは、フォーカスが移ったと分かっているときも頼む (その後にクリックで別の欄へ移り、通知がまだ届いていないことがある)
        return _composition.Focus.BeginRecheck(RechecksStaleFocus(app.ProcessName)) || Stale;
    }

    // 並んでいないときに離したキー。本体が使った押下なら、離したこともアプリに通さない
    private bool UpOutside(KeyEvent e) => _consumed.Remove(e.PhysicalId);

    /// <summary>Alt の単独押しの解放 release の代わりに送るキー (0xE8 の押下・解放のあとに、release をそのまま。右 Alt の拡張キーの印も残す)。</summary>
    internal static KeyEvent[] MaskedAltRelease(KeyEvent release) =>
        [new KeyEvent(0xE8, 0, false, false, false, 0), new KeyEvent(0xE8, 0, false, true, false, 0), release];

    private bool Enqueue(Input input)
    {
        _lane.Enqueue(input);
        return true;
    }

    private ImeKey KeyOf(KeyEvent e, bool repeat)
    {
        bool shift, ctrl, alt, command;
        lock (_lane.Gate)
        {
            shift = IsDown(VirtualKeys.LShift) || IsDown(VirtualKeys.RShift);
            ctrl = IsDown(VirtualKeys.LControl) || IsDown(VirtualKeys.RControl);
            alt = IsDown(VirtualKeys.LMenu) || IsDown(VirtualKeys.RMenu);
            command = IsDown(VirtualKeys.LWin) || IsDown(VirtualKeys.RWin);
        }
        var ch = !ctrl && !alt && !command && KeyText.CharFromKey(e.Vk, e.Scan, shift) is { } c && !char.IsControl(c) ? c : 0;
        return new ImeKey { Vk = e.ShortcutKey, Ch = ch, Physical = Physical(e), Shift = shift, Ctrl = ctrl, Alt = alt, Command = command, CapsLock = KeyText.CapsLockOn, Repeat = repeat, PressedMs = e.TimeMs };
    }

    // ほかのソフトが送り込んだキー (SendInput) はスキャンコードが 0 のことがある。VK_PACKET (0xE7) のスキャンコードは、送り込んだ文字の UTF-16
    private static PhysicalKey.Windows? Physical(KeyEvent e) => e.Scan != 0 && e.Vk != 0xE7 ? new PhysicalKey.Windows(e.Scan, e.Extended) : null;

    // ---- UI スレッド ----

    // 描くのを後のキーに任せた表示と、変換ボックスに最後に出した表示
    private CompositionView? _deferredView;
    private CompositionView? _shownView;

    /// <summary>
    /// 入力の処理に要る入力欄の事実。変換中の文字は Meltype の変換ボックスにあり、アプリの入力欄の文字は変わらないので、変換を始めたときに調べたものを使う。
    /// </summary>
    private async Task<FieldFacts> GatherAsync(Input input, Input? next)
    {
        // アプリに通した Alt の知らせには要らない
        if (input.Notice) return default;
        // クリックの確定は変換中のときだけ意味があり、クリックで移る前の入力欄を調べ直しても使わない。
        // 離したキーでは、フォーカスが移っていなければ調べ直さない (離すたびに UI Automation で読むと打鍵が遅れる)。
        // 事実を付けずに送ると、入力欄でない所でも受け持つ答えが返る
        if (_composing || input.Mouse is not null || input is { Key.IsUp: true, AltRelease: null } && _composition.Focus.Resolved) return LatestFacts();
        // 続いたキャレットの動きは、最後の 1 回だけ調べる (途中はキーの情報だけ送る)。入力欄に入った知らせは、入力モードの表示に入力欄の事実が要る
        if (input.Caret is { FocusEntered: false } && next?.Caret is not null) return default;
        var changes = Volatile.Read(ref _changes);
        _fieldAtComposition = Facts(await _composition.Focus.SurveyAsync());
        return new(_fieldAtComposition, changes);
    }

    private void OnInputFailed(Exception ex, List<Input> pending)
    {
        // 状態を捨てないと、次の打鍵でも同じ例外が起きて英字しか入力できなくなる
        Log.Error($"Meltype キーボードで例外が起きたので入力をリセットしました: {ex}");
        _host.CloseAll();
        _composing = false;
        _deferredView = null;
        _shownView = null;
        _composition.Hide();
        Replay(pending);
    }

    private void FlushDeferredView()
    {
        if (_deferredView is not { } view) return;
        _deferredView = null;
        ShowIfChanged(view);
    }

    private void ShowIfChanged(CompositionView view)
    {
        if (SameView(_shownView, view)) return;
        _shownView = view;
        _composition.Show(view);
    }

    private static bool SameView(CompositionView? a, CompositionView b) =>
        a is not null && a.Text == b.Text && a.SelectedClause == b.SelectedClause && a.SelectedIndex == b.SelectedIndex &&
        a.Converting == b.Converting && a.Hint == b.Hint && a.Meaning == b.Meaning && a.Suggestion == b.Suggestion &&
        a.SelectedPrediction == b.SelectedPrediction && a.Typed == b.Typed && a.ContextHint == b.ContextHint &&
        a.Numbered == b.Numbered && a.CaretBack == b.CaretBack &&
        SameList(a.Clauses, b.Clauses) && SameList(a.Candidates, b.Candidates) && SameList(a.Predictions, b.Predictions) &&
        SameList(a.Notes, b.Notes) && SameList(a.Colors, b.Colors);

    private static bool SameList<T>(IReadOnlyList<T>? a, IReadOnlyList<T>? b) =>
        ReferenceEquals(a, b) || a is not null && b is not null && a.Count == b.Count && a.SequenceEqual(b);

    private void Process(Input input, Input? next, FieldFacts facts)
    {
        // 後続のキーがすでに並んでいる間は、途中の変換ボックス再描画を省いて最後だけ描く (高速打鍵時のラグを防ぐ)
        var moreKeysFollow = next is { Key: not null, AltRelease: null };
        Process(input, facts, moreKeysFollow);
        if (!moreKeysFollow) FlushDeferredView();
    }

    private void Process(Input input, FieldFacts facts, bool deferView)
    {
        if (input.Caret is { } caret)
        {
            var moved = new ImeEvent.CaretMoved(caret);
            // 事実の無い応答は、入力欄でない所でも受け持つことになるので使わない (すぐ後の知らせの応答を使う)
            if (facts.Field is null) _host.Handle(moved with { Instance = Instance });
            else Send(moved, facts);
            return;
        }
        if (input.Notice && input.Event is { } pressed)
        {
            Send(new ImeEvent.KeyPressed(pressed), new(null, Volatile.Read(ref _stateChanges)));
            return;
        }
        if (input.Key is { } release && input.AltRelease is { } alt)
        {
            // 変換中に押した Alt は、ほかのキーと同じく押下を送っている。解放はここで送る
            lock (_lane.Gate) _sent.Remove(release.PhysicalId);
            // 単独押しで切り替えたら、メニューバーに移らないよう、何もしないキー (0xE8、割り当てなし) のあとに送り直す
            if (Send(new ImeEvent.KeyReleased(alt), facts).Result.Consumed && _injector.Inject(MaskedAltRelease(release))) return;
            _composition.Replay(release);
            return;
        }
        if (input.Mouse is { } mouse)
        {
            if (mouse.Message is Native.WM_LBUTTONDOWN or Native.WM_RBUTTONDOWN or Native.WM_MBUTTONDOWN or Native.WM_XBUTTONDOWN)
            {
                _composition.Focus.NoteClick();
                _composition.Focus.Invalidate();
                Send(new ImeEvent.CommitRequested(new ImeCaret { Moved = true, PassedKey = 0 }), facts);
            }
            CompositionService.Replay(mouse);
            return;
        }
        if (input.Key is not { } e) return;
        if (input.Event is not { } key)
        {
            // 離したキーは押下に合わせる (本体が使った押下なら、離したこともアプリに通さない)。本体の答えは待たない
            bool consumed, sent;
            lock (_lane.Gate)
            {
                consumed = _consumed.Remove(e.PhysicalId);
                sent = _sent.Remove(e.PhysicalId);
            }
            if (!consumed) _composition.Replay(e);
            if (sent && input.Release is { } released) Send(new ImeEvent.KeyReleased(released), facts, deferView: deferView);
            return;
        }
        lock (_lane.Gate) _sent.Add(e.PhysicalId);
        var output = Send(new ImeEvent.KeyPressed(key), facts, deferView: deferView);
        if (_composing) _vrChatTyping.Typed(_foreground.Current.ProcessName);
        // Shift・Ctrl は、本体が使った押下もアプリに通す。止めた押下は GetAsyncKeyState に表れないので、通さないと
        // 押したまま打った後のキー (変換中の Shift + ←) が修飾キーなしになる (#2118)。
        // Alt・Win は押して離すだけでメニューやスタートを開くので通さない (Shift・Ctrl の単独押しは下で防ぐ)
        if (!output.Result.Consumed || GenericModifier(e.Vk) is VirtualKeys.Shift or VirtualKeys.Control || e.Vk is VirtualKeys.Shift or VirtualKeys.Control)
        {
            _composition.Replay(e);
            return;
        }
        // 修飾キーは、本体が使った押下でも離したことはアプリに通す。押下がアプリに届いたあとの自動の繰り返し
        // (変換ボックスを出す前から押していた Shift など) を本体が使うと、離したことを止めたときアプリと OS では押したままになり、
        // 打つ文字もクリックもすべて Shift 付きになる。押していないキーを離しても何も起きない
        if (!VirtualKeys.IsModifier(e.Vk)) lock (_lane.Gate) _consumed.Add(e.PhysicalId);
        // 修飾キーと一緒に押したキーを使うと、アプリには修飾キーだけを押して離したように見える。Alt・Win ではメニューに移り
        // (US 配列の Alt + ` など)、Shift・Ctrl では単独押しに割り当てた機能が動く (JetBrains の IDE の Shift 2 回で Search Everywhere、
        // 変換中の Shift + ← を 2 回など) ので、何もしないキー (0xE8、割り当てなし) を送る
        if (key.Alt || key.Command || key.Shift || key.Ctrl) KeyInjector.SendKey(0xE8);
    }

    /// <summary>出来事を送り、返ってきた確定・表示・入力モードを反映する。</summary>
    private ImeOutput Send(ImeEvent e, FieldFacts facts, bool apply = true, bool deferView = false)
    {
        var output = _host.Handle(e with { Instance = Instance, Field = facts.Field });
        var wasMode = _state.LanguageMode;
        _state = output.State;
        Volatile.Write(ref _stateChanges, facts.Changes);
        if (apply)
        {
            foreach (var edit in output.Result.Commits) Commit(edit);
            if (output.Result.View is { } view)
            {
                if (deferView && output.Result.Commits.Count == 0) _deferredView = view;
                else
                {
                    _deferredView = null;
                    if (output.Result.Commits.Count > 0) _shownView = null;
                    ShowIfChanged(view);
                }
            }
            else
            {
                _deferredView = null;
                _shownView = null;
                _composition.Hide();
            }
            _composing = output.Result.View is not null;
        }
        if (output.State.ModeIndicatorMs > 0) _composition.ShowMode(output.State.LanguageMode == ImeLanguageMode.Japanese, output.State.ModeIndicatorMs);
        if (output.State.LanguageMode != wasMode) ModeChanged?.Invoke();
        return output;
    }

    /// <summary>
    /// 確定した文字を入れる。押している Ctrl・Shift は、入れる間だけ離す。変換中の修飾キーの押下はアプリに通すので、Ctrl+Enter・Ctrl+C・Shift+← の前の確定では押したままになり、
    /// 貼り付けが Ctrl+Shift+V に、キャレットを戻す ← が範囲選択になり、ブラウザーは Ctrl 付きの文字を入れない。
    /// 確定はキーの処理の中で入れ、その間に離した物理キーはフックが並べて後から送るので、押し直したまま残らない。
    /// </summary>
    private void Commit(TextEdit edit)
    {
        var held = LiftedModifiers.Where(key => (Native.GetAsyncKeyState(key.Vk) & 0x8000) != 0).ToList();
        _injector.Inject(ModifierRelease(held));
        try
        {
            _composition.Insert(edit.Text, edit.Paste);
            _composition.MoveCaretBackward(edit.CaretBack);
        }
        finally
        {
            _injector.Inject(held);
        }
    }

    // Ctrl 単独の解放として OS に見せると「Ctrl でポインター位置を表示」が働く。
    // Alt の単独押しと同じく、未割り当てのキーを挟んでから修飾キーを離す。
    internal static IReadOnlyList<KeyEvent> ModifierRelease(IReadOnlyList<KeyEvent> held) => held.Count == 0 ? [] :
    [
        new KeyEvent(0xE8, 0, false, false, false, 0),
        new KeyEvent(0xE8, 0, false, true, false, 0),
        .. held.Select(key => key with { IsUp = true }),
    ];

    /// <summary>確定した文字を入れる間だけ離す修飾キー (押下)。Alt・Windows キーは、離すとメニュー・スタートメニューに移るので離さない。</summary>
    private static readonly KeyEvent[] LiftedModifiers =
    [
        new(VirtualKeys.LControl, 0, false, false, false, 0),
        new(VirtualKeys.RControl, 0, true, false, false, 0),
        new(VirtualKeys.LShift, 0, false, false, false, 0),
        new(VirtualKeys.RShift, 0, false, false, false, 0),
    ];

    /// <summary>
    /// 今までに調べ終えている事実 (列に並べない出来事用)。調べ終えていなければ文字を送れない所とし、状態は古いままにする (次のキーで調べて聞き直す)。
    /// </summary>
    private FieldFacts LatestFacts()
    {
        if (_composing && _fieldAtComposition is { } atComposition) return new(atComposition with { Composing = true }, Volatile.Read(ref _changes));
        var changes = Volatile.Read(ref _changes);
        var app = _foreground.Current;
        return _composition.Focus is { Resolved: true, Current: var focus } ? new(Facts(new(focus, new(), app.Window)), changes)
            : new(Unconfirmed(app), Volatile.Read(ref _stateChanges));
    }

    private ImeField? _fieldAtComposition;

    /// <summary>前面のアプリから分かる入力欄の性質 (フックのスレッドからも呼ぶ)。</summary>
    private List<ImeTrait> AppTraits(Meltype.Input.AppInfo app)
    {
        var traits = new List<ImeTrait>();
        if (app.LooksLikeGame) traits.Add(ImeTrait.Game);
        if (_imeContext) traits.Add(ImeTrait.ImeContext);
        return traits;
    }

    /// <summary>まだ調べていない欄。安全に送れないが、ゲームの入力モードは維持するので、アプリから分かる性質は送る。</summary>
    private ImeField Unconfirmed(Meltype.Input.AppInfo app) => new() { Traits = [.. AppTraits(app), ImeTrait.Unreachable], App = ProcessOf(app), Composing = _composing };

    private static string? ProcessOf(Meltype.Input.AppInfo app) => app.ProcessName.Length > 0 ? app.ProcessName : null;

    /// <summary>
    /// 調べた結果から作る入力欄の事実。管理者として動くアプリ (UIPI) には SendInput が届かず、Meltype 自身の画面 (横取りしない所) には送らないので、文字を送れない所とする。
    /// </summary>
    private ImeField Facts(FocusSurvey survey)
    {
        var (focus, text, foreground) = survey;
        var app = _foreground.Current;
        // 調べ終わってから別のウィンドウに移ったら、元の欄の判定も読んだ文字も使わない
        if (app.Window != foreground) return Unconfirmed(app);
        var traits = AppTraits(app);
        if (focus.IsPassword) traits.Add(ImeTrait.Password);
        if (!focus.IsTextInput) traits.Add(ImeTrait.NonText);
        if (app.Window == IntPtr.Zero || app.IsOwnProcess || !ForegroundTracker.CanSendInputTo(app) || app.DropsTypedText) traits.Add(ImeTrait.Unreachable);
        if (WindowsIme.ImeTarget.FromForeground() is not { ThreadId: not 0 } target || !IsJapaneseLayout(Native.GetKeyboardLayout(target.ThreadId))) traits.Add(ImeTrait.OtherLanguage);
        return new ImeField
        {
            Before = text.Before,
            After = text.After,
            Selection = text.Selection is { Length: > 0 } selection ? selection : null,
            Composing = _composing,
            App = ProcessOf(app),
            Title = KeyText.WindowTitle(app.Window),
            WindowClass = WindowClass(app.Window),
            Element = new ImeElement(focus.Name, focus.ClassName),
            Traits = traits,
        };
    }

    /// <summary>入れる先が無くなった: 変換中の文字を捨て、並んでいた入力をそのままアプリに通す。</summary>
    private void Abandon() => Post(() =>
    {
        if (_composing) Send(new ImeEvent.CommitRequested(new ImeCaret { Moved = true, PassedKey = 0, FocusLeft = true }), LatestFacts(), apply: false);
        _composing = false;
        _deferredView = null;
        _shownView = null;
        _composition.Hide();
        ReplayQueued();
    });

    private void ReplayQueued() => Replay(_lane.Flush());

    private void Replay(List<Input> inputs)
    {
        lock (_lane.Gate)
        {
            _consumed.Clear();
            // そのままアプリに通す解放は、本体に送らない
            foreach (var input in inputs)
                if (input.Key is { IsUp: true } up) _sent.Remove(up.PhysicalId);
        }
        foreach (var input in inputs)
        {
            if (input.Key is { } key) _composition.Replay(key);
            else if (input.Mouse is { } mouse) CompositionService.Replay(mouse);
        }
    }

    private void Post(Action action) => TryPost(() =>
    {
        try { action(); }
        catch (Exception ex) { Log.Error($"Meltype キーボードで例外: {ex}"); }
    });

    private bool TryPost(Action action)
    {
        if (!_invoker.IsHandleCreated || _invoker.IsDisposed) return false;
        _invoker.BeginInvoke(action);
        return true;
    }

    // ---- 入力欄にフォーカスがあるか (フックのスレッド) ----

    /// <summary>フォーカスがウィンドウそのものでも入力欄とみなすアプリ (#373)。</summary>
    private static readonly HashSet<string> WindowInputApps = new(StringComparer.OrdinalIgnoreCase) { "LINE.exe" };

    /// <summary>入力欄にフォーカスが移っても UI Automation の通知が来ないことがあるブラウザー (#364)。打ったときに調べ直す。</summary>
    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
        { "firefox.exe", "chrome.exe", "msedge.exe", "vivaldi.exe", "brave.exe", "opera.exe", "floorp.exe", "zen.exe", "waterfox.exe", "librewolf.exe" };

    /// <summary>
    /// 入力欄と判定できていないとき、打った時点でフォーカスを調べ直すアプリか。
    /// ブラウザーはタブ切替後に通知が来ないことがある (#364)。LINE は起動直後、入力欄の通知が来ず「入力欄ではない」のまま残ることがある。
    /// </summary>
    internal static bool RechecksStaleFocus(string? processName) =>
        processName is not null && (Browsers.Contains(processName) || WindowInputApps.Contains(processName));

    // GetAsyncKeyState はフックが止めた押下・解放を反映しない。左右の修飾キーを別々に調べ、
    // 処理待ちの解放は、そのキーをまだ押しているように見える OS の状態より優先する。
    // 呼び出す間は _lane.Gate を保持する。
    private bool IsDown(int vk)
    {
        return ModifierAfterPendingKeys(vk, (Native.GetAsyncKeyState(vk) & 0x8000) != 0, _lane.Pending.Select(input => input.Key));
    }

    internal static bool ModifierAfterPendingKeys(int vk, bool down, IEnumerable<KeyEvent?> pending)
    {
        foreach (var key in pending)
            if (key is { } modifier && ModifierSide(modifier) == vk) down = modifier.IsDown;
        return down;
    }

    // 一部の注入打鍵は汎用の仮想キーを含む。Shift はスキャンコード、Ctrl と Alt は拡張フラグで左右を区別する。
    private static int ModifierSide(KeyEvent key) => key.Vk switch
    {
        VirtualKeys.Shift => key.Scan == 0x36 ? VirtualKeys.RShift : VirtualKeys.LShift,
        VirtualKeys.Control => key.Extended ? VirtualKeys.RControl : VirtualKeys.LControl,
        VirtualKeys.Menu => key.Extended ? VirtualKeys.RMenu : VirtualKeys.LMenu,
        _ => key.Vk,
    };

    /// <summary>左右を区別する修飾キーの、区別しない仮想キー (修飾キーでなければ 0)。</summary>
    private static int GenericModifier(int vk) => vk switch
    {
        VirtualKeys.LShift or VirtualKeys.RShift => VirtualKeys.Shift,
        VirtualKeys.LControl or VirtualKeys.RControl => VirtualKeys.Control,
        VirtualKeys.LMenu or VirtualKeys.RMenu => VirtualKeys.Menu,
        _ => 0,
    };

    /// <summary>入力先のスレッドで選んでいる入力言語が日本語か (物理配列ではない。HKL の下位ワードが言語 ID で、上位ワード (配列・IME の識別子) と開閉状態には依存しない)。</summary>
    internal static bool IsJapaneseLayout(IntPtr layout) => (layout.ToInt64() & 0xFFFF) == 0x0411;

    private static string? WindowClass(IntPtr window)
    {
        if (window == IntPtr.Zero) return null;
        var className = new char[256];
        var length = Native.GetClassName(window, className, className.Length);
        return length > 0 ? new string(className, 0, length) : null;
    }

    // ---- Windows の IME ----

    /// <summary>
    /// Meltype キーボードを使っている間は、Windows の IME (Microsoft IME・Google 日本語入力など) を OFF に保つ。
    /// Win+Space などで IME を切り替えると、新しい IME が ON の状態で始まることがあり、そのままだと
    /// Meltype が通したキーを IME が変換してしまう。アプリ別設定で OFF にしたアプリ・ゲームでは、Windows の IME をそのまま使ってもらう。
    /// ゲームのチャット欄の判定のため、入力コンテキストが結び付いたかも読む。
    /// 仕様と OS ごとの事実は docs/dev/TEXT_ENTRY.md。変更したら同じ PR で更新する。
    /// </summary>
    private void PollSystemIme()
    {
        if (Interlocked.Exchange(ref _polling, 1) == 1) return;
        try
        {
            if (ForegroundTracker.IsOwnWindow(Native.GetForegroundWindow()) || WindowsIme.ImeTarget.FromForeground() is not { } target) return;
            var state = WindowsIme.Imm32ImeController.GetState(target);
            // 外れているのを見たウィンドウだけ、結び付いたことを知らせる。入力欄の外でも外さないアプリ・ゲーム (Minecraft 26.3 の SDL3 や Unreal など) は、
            // 常に結び付いているので、知らせると、ゲームではずっとチャット欄が開いているとみなして移動のキーまで取ってしまう
            // 読めなかった (相手が忙しくて時間内に答えない) ときは、外れたのか分からないので、何も判断しない
            if (state.Mode != WindowsIme.ImeMode.Unknown)
            {
                var attached = state.Mode == WindowsIme.ImeMode.Open || state.ConversionMode != 0;
                if (!attached) _detachedSeenIn = target.TopLevel;
                SetImeContext(attached && _detachedSeenIn == target.TopLevel);
            }
            var layout = Native.GetKeyboardLayout(target.ThreadId);
            if (layout != _lastLayout)
            {
                if (_lastLayout != IntPtr.Zero) Log.Info($"キーボード/IME が切り替わりました (HKL {_lastLayout:X} → {layout:X}, IME: {state})。");
                _lastLayout = layout;
            }
            if (state.Mode != WindowsIme.ImeMode.Open || !_state.HandlesInput) return;
            // ユーザーが IME を ON にし続ける (閉じてもすぐ開く) なら、10 秒に 3 回までにして奪い合わない
            var now = Environment.TickCount64;
            if (now - _lastForcedClose > 10000) _forcedCloses = 0;
            if (_forcedCloses >= 3) return;
            // IME の状態を問い合わせている間に入力先が変わることがある。前の入力先の判断で IME を閉じない。
            if (Stale || !_state.HandlesInput || WindowsIme.ImeTarget.FromForeground() != target) return;
            _forcedCloses++;
            _lastForcedClose = now;
            var closed = WindowsIme.Imm32ImeController.TrySetOpen(target, false, null, ImeTimeoutMs);
            Log.Warn($"Meltype キーボードの使用中に Windows の IME が ON になっていました ({state}) → {(closed ? "OFF にしました" : "OFF にできませんでした")}。" +
                     (_forcedCloses == 3 ? " (続けて ON になるため、しばらく自動で OFF にしません。IME を使うときは「Meltype」の最初のページで Meltype を一時停止してください)" : ""));
        }
        catch (Exception ex)
        {
            Log.Warn($"IME 状態の取得に失敗: {ex.Message}");
        }
        finally
        {
            Volatile.Write(ref _polling, 0);
        }
    }

    /// <summary>
    /// IME の入力コンテキストが前面のウィンドウに結び付いているかが変わった。Unity などのゲームは、入力欄にフォーカスがあるときだけ結び付け、閉じると外す
    /// (ImeTrait.ImeContext)。外れている間は、既定の IME ウィンドウに聞くと変換モードが 0・IME は閉じている。VRChat では、チャット欄の開閉の 35〜146 ms 後に変わる。
    /// ゲームかどうかは本体が決めるので、ここではどのアプリでも、変わったら本体の状態を受け取り直す。
    /// フレームワークによって、入力欄がないときに外すかが違う (コードを読んで確かめたもの):
    /// 外す: Unity (VRChat で実測)・Godot (ウィンドウを作るときに外し、入力欄にフォーカスがあるときだけ結び付ける)・
    /// winit (Rust の Bevy など。set_ime_allowed(false))・SDL3 (SDL_StopTextInput)。
    /// 外さない: GLFW (Minecraft 26.2 まで・LWJGL3・raylib など。IME のコンテキストを触らない)。
    /// SDL3 でもゲームが SDL_StopTextInput を呼ばなければ外さない (Minecraft 26.3 は開閉に関係なく常に結び付いていた)。Unreal は未確認。
    /// </summary>
    private void SetImeContext(bool attached)
    {
        if (_imeContext == attached) return;
        _imeContext = attached;
        Interlocked.Increment(ref _changes);
        Post(() =>
        {
            // チャット欄を閉じた (送信した) か、ほかのウィンドウに移った
            if (!attached) _vrChatTyping.Closed();
            // 変換を始めたときに読んだ入力欄でなく、今の入力欄で判断する
            _fieldAtComposition = null;
            if (_composing && !Send(new ImeEvent.StateRequested(), LatestFacts(), apply: false).State.HandlesInput) Abandon();
            else if (!_composing) Send(new ImeEvent.StateRequested(), LatestFacts(), apply: false);
        });
    }

    /// <summary>設定が変わった (UI スレッド)。本体の状態を受け取り直す (受け持つか・受け取るキーが変わる)。</summary>
    public void Refresh()
    {
        Interlocked.Increment(ref _changes);
        Send(new ImeEvent.StateRequested(), LatestFacts(), apply: false);
    }

    /// <summary>Meltype キーボードを使わなくなった・終了するとき (UI スレッド)。未確定の内容を確定し、並んでいた入力をそのままアプリに通す。</summary>
    public void Stop()
    {
        if (_composing) Send(new ImeEvent.CommitRequested(), LatestFacts());
        _composing = false;
        _deferredView = null;
        _shownView = null;
        _vrChatTyping.Closed();
        _composition.Hide();
        ReplayQueued();
        Send(new ImeEvent.StateRequested(), LatestFacts(), apply: false);
    }

    public void Dispose()
    {
        _pollTimer.Dispose();
        Stop();
        _vrChatTyping.Dispose();
    }
}
