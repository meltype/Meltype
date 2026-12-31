// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Concurrent;

namespace Meltype.Composition;

/// <summary>フォーカスのある要素の情報。Answered が false なら、UI Automation で調べられなかった。</summary>
public sealed record FocusInfo(bool IsTextInput, bool IsPassword, Rectangle? Bounds, string Description, string Name = "", string ClassName = "", bool Answered = true);

/// <summary>入力欄の、選んでいる文字の前・後ろと、選んでいる文字。読めないものは null。</summary>
internal sealed record FieldText(string? Before = null, string? After = null, string? Selection = null);

/// <summary>調べ終えたフォーカスと、そのときの入力欄の文字。Foreground は調べたときの前面のウィンドウ。</summary>
internal sealed record FocusSurvey(FocusInfo Focus, FieldText Text, IntPtr Foreground);

/// <summary>
/// フォーカスのある要素を UI Automation で調べる。
///   ・文字を入力する欄かどうか: 変換ボックスは、文字入力欄以外 (Gmail の j/k、エクスプローラーの頭文字検索、ゲーム) で
///     キーを横取りしてはいけないし、パスワード欄の文字を画面に表示してもいけない。
///   ・キャレットの直前の確定済みの文字: 英語とも日本語とも読める語 (sushi) を前の文字に合わせるため。
/// UIA は他プロセスへの問い合わせで時間がかかることがあるため専用スレッドで行い、呼び出し側は <see cref="SurveyAsync"/> の完了で続きを動かす。
/// 問い合わせを打ち切るのは UI Automation のタイムアウト (<see cref="UiAutomation"/>) だけで、打ち切ったら入力欄ではない扱い (= 横取りしない) にする。
/// </summary>
public sealed class FocusInspector : IDisposable
{
    private readonly BlockingCollection<Action> _work = new();
    private readonly Thread _thread;
    private long _focusSequence;
    // 結果と調べた世代を同じスナップショットにし、別の世代で調べた欄の判定を使わない。
    // 調べたときの前面のウィンドウとフォーカスのある窓 (欄) も持ち、フォーカスの通知より先に移ったことを見つける (Outdated)。
    private sealed record FocusState(long Sequence, FocusInfo Info, IntPtr AffinityWindow = default, IntPtr Foreground = default, IntPtr FocusWindow = default)
    {
        /// <summary>この欄で最後に読んだ文字。</summary>
        public FieldText Text { get; init; } = new();

        /// <summary>文字を読むとタイムアウトした。同じフォーカスの間は読み直さない (変換を始めるたびに 2 秒待たないように)。</summary>
        public bool TextUnanswered { get; init; }
    }
    private volatile FocusState _state = new(-1, new FocusInfo(false, false, null, "未確認"));
    private FocusInfo _info => _state.Info;
    private string? _loggedDescription;
    private (string Description, Rectangle? Bounds)? _lastTextInput;

    /// <summary>
    /// 別の入力欄 (パスワード以外) にフォーカスが移った (このクラスのスレッドから呼ばれる)。入力モード (あ / A) の表示に使う。
    /// </summary>
    public event Action? TextInputEntered;

    /// <summary>フォーカスが入力欄でない所・パスワード欄に移ったと分かったとき (このクラスのスレッドから呼ばれる)。引数は理由。</summary>
    public event Action<string>? CaptureLost;

    public FocusInspector()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "Meltype focus inspector" };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    /// <summary>フォーカスが変わったとき (フックのスレッドから呼ばれる。ブロックしない)。</summary>
    public void Invalidate()
    {
        var sequence = Interlocked.Increment(ref _focusSequence);
        Enqueue(() => InspectIfLatest(sequence));
    }

    /// <summary>
    /// 今のフォーカスと入力欄の文字を調べる。フォーカスが移った直後なら、移った先を調べ終わってから完了する。
    /// UI Automation が UI スレッドに問い合わせることがある (Meltype 自身の画面) ので、UI スレッドで結果を待って止まらないこと。
    /// </summary>
    internal Task<FocusSurvey> SurveyAsync()
    {
        var survey = new TaskCompletionSource<FocusSurvey>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queued = Enqueue(() =>
        {
            try { survey.SetResult(Survey()); }
            catch (Exception ex) { survey.SetException(ex); }
        });
        if (!queued) survey.SetCanceled();
        return survey.Task;
    }

    private FocusSurvey Survey()
    {
        FocusInfo? previous = null;
        while (true)
        {
            if (!Outdated() && _state is { AffinityWindow: not 0 } affinity) RefreshAffinity(affinity);
            var info = Outdated() ? InspectNow(Interlocked.Read(ref _focusSequence)) : _info;
            var text = ReadText(info);
            // 調べている間に移って InspectNow の結果が採用されなかったら、_state は別の欄のことがある
            if (_state.Info == info) _state = _state with { Text = text };
            // 調べている間に移ったら調べ直す。続けて 2 回同じ欄だったら、通知が続いていても終える (同じ欄の中で通知を出し続けるアプリで、キーを止め続けない)
            if (!Outdated() || info == previous) return new(info, text, _inspectedForeground);
            previous = info;
        }
    }

    /// <summary>
    /// 調べた後にフォーカスが移ったか。通知はフックのスレッドに遅れて届き、Meltype 自身の画面 (ユーザー辞書の入力など) では届かないので、
    /// 前面のウィンドウとフォーカスのある窓も比べる。1 つの窓の中で別の欄に移ったこと (ブラウザー) は、通知でしか分からない。
    /// </summary>
    private bool Outdated()
    {
        if (!Resolved) return true;
        var foreground = Native.GetForegroundWindow();
        return foreground != _inspectedForeground || FocusedWindow(foreground) != _inspectedFocus;
    }

    /// <summary>Affinity は、同じ窓のまま文字の編集を抜けるので、フォーカスが移っていなくても編集中かを読み直す。</summary>
    private void RefreshAffinity(FocusState state)
    {
        var active = HasActiveImeContext(state.Foreground, state.AffinityWindow);
        if (state.Info.IsTextInput != active) ApplyFocus(state.Sequence, state.Info with { IsTextInput = active }, state.AffinityWindow, state.Foreground, state.FocusWindow);
    }

    public FocusInfo Current => _info;

    /// <summary>今のフォーカスを調べ終えた結果と、その欄で最後に読んだ文字。フォーカスが移って調べている最中なら null。</summary>
    internal FocusSurvey? LatestSurvey => _state is var state && state.Sequence == Interlocked.Read(ref _focusSequence) ? new(state.Info, state.Text, state.Foreground) : null;

    /// <summary>最新のフォーカスを調べ終わっているか (移った直後で、まだ調べている最中なら false)。</summary>
    public bool Resolved => _state.Sequence == Interlocked.Read(ref _focusSequence);

    private long _lastRecheck;
    private long _lastRecheckForeground;

    /// <summary>
    /// 同じ前面ウィンドウでの再確認は cooldownMs 以内なら抑止する。別ウィンドウへ移ったらすぐ再確認してよい
    /// (ブラウザーで再確認した直後に LINE へ移ると、共有クールダウンで最初の打鍵が素通りしていた)。
    /// </summary>
    internal static bool RecheckCooldownActive(IntPtr foreground, IntPtr lastRecheckForeground, long now, long lastRecheck, int cooldownMs = 1000) =>
        foreground != IntPtr.Zero && foreground == lastRecheckForeground && now - lastRecheck < cooldownMs;

    // クリックしてからキーを押していないか (1 なら押していない) と、入力欄を見たことのある前面のウィンドウ (値は最後に見た時刻)
    private int _clicked;
    private readonly ConcurrentDictionary<IntPtr, long> _windowsWithTextInput = new();

    /// <summary>マウスのボタンを押したとき (フックのスレッドから呼ばれる。ブロックしない)。</summary>
    public void NoteClick() => Interlocked.Exchange(ref _clicked, 1);

    /// <summary>
    /// 入力欄ではない所で打ち始めたとき、前に調べた結果が古いかもしれなければ、次の <see cref="SurveyAsync"/> で調べ直させて true を返す
    /// (フックのスレッドから呼ばれる。ブロックしない)。フックで待つと、同じスレッドのマウスフックも止まり、マウスの移動がその間届かなかった (#3611)。
    /// 古いかもしれないのは次の 2 つ。
    /// クリックした後の最初のキー: フォーカスの通知がキーより 30ms ほど遅れて届き、入力欄をクリックしてすぐ打った最初の文字が変換ボックスを通らなかった。
    /// そのウィンドウで前に入力欄を見たことがあるときだけにする (入力欄の無いウィンドウのキーを送り直さない)。
    /// missesNotifications のアプリ: 入力欄にフォーカスが移っても通知が来ないことがある (#364)。同じ前面ウィンドウでは 1 秒に 1 回まで。
    /// </summary>
    public bool BeginRecheck(bool missesNotifications)
    {
        var now = Environment.TickCount64;
        var foreground = Native.GetForegroundWindow();
        var clicked = Interlocked.Exchange(ref _clicked, 0) == 1 && _windowsWithTextInput.ContainsKey(foreground);
        var missed = missesNotifications && Resolved && foreground == _state.Foreground && _info is { IsTextInput: false, IsPassword: false } &&
            !RecheckCooldownActive(foreground, new IntPtr(Interlocked.Read(ref _lastRecheckForeground)), now, Interlocked.Read(ref _lastRecheck));
        if (!clicked && !missed) return false;
        Interlocked.Exchange(ref _lastRecheck, now);
        Interlocked.Exchange(ref _lastRecheckForeground, foreground.ToInt64());
        Invalidate();
        return true;
    }

    /// <summary>入力欄を見た前面のウィンドウを覚える (このクラスのスレッドから呼ばれる)。多くなったら古いものから忘れる。</summary>
    private void RememberTextInputWindow(IntPtr window)
    {
        if (window == IntPtr.Zero) return;
        _windowsWithTextInput[window] = Environment.TickCount64;
        if (_windowsWithTextInput.Count <= 64) return;
        foreach (var old in _windowsWithTextInput.OrderBy(pair => pair.Value).Take(_windowsWithTextInput.Count - 32)) _windowsWithTextInput.TryRemove(old.Key, out _);
    }

    /// <summary>
    /// 前面のアプリが、フォーカスがウィンドウそのもの (Window・Pane) にあるときも入力欄として扱うアプリか (issue #373: LINE)。
    /// LINE (Qt) は、ウィンドウを切り替えた直後、入力欄をクリックするまで変換ボックスが出なかった。そのときの UI Automation のフォーカスはウィンドウにあると見ている。
    /// </summary>
    public Func<bool>? TreatsWindowAsTextInput { get; set; }

    /// <summary>アプリ固有の入力欄判定に使う、前面アプリのプロセス名。このクラスのスレッドから呼ぶ。</summary>
    public Func<string>? ForegroundProcessName { get; set; }

    /// <summary>フォーカスのある入力欄の、選んでいる文字の前 (最大 4000 文字)・後ろ (最大 20 文字) と、選んでいる文字。読めなければ null。</summary>
    private FieldText ReadText(FocusInfo info)
    {
        if (info.IsPassword || !info.Answered || _state.TextUnanswered) return new();
        var failure = "";
        try
        {
            if (Automation()?.Focused() is not { } element) failure = "フォーカスのある要素が無い";
            // 調べた後にパスワード欄へ移っていることがある
            else if (element.IsPassword) failure = "パスワード欄";
            else if (element.Surrounding(4000) is not { } surrounding) failure = "TextPattern で読めない";
            else return new(surrounding.Before, surrounding.After is { Length: > 20 } after ? after[..20] : surrounding.After, element.SelectedText(out _));
        }
        catch (Exception ex)
        {
            failure = ex.Message;
            if (ex is TimeoutException) _state = _state with { TextUnanswered = true };
        }
        finally { NoteReadFailure(failure); }
        return new();
    }

    // 入力欄の文字を読めない理由 (読めない入力欄を調べられるように、変わったときだけログに書く)
    private string _readFailure = "";

    private void NoteReadFailure(string failure)
    {
        if (Interlocked.Exchange(ref _readFailure, failure) == failure) return;
        Diagnostics.Log.Decision(failure.Length > 0 ? $"入力欄の文字を読めません: {failure}" : "入力欄の文字を読めるようになりました");
    }

    /// <summary>
    /// キャレット (入力位置) の画面上の四角形を UI Automation で調べる (Chrome・Discord など、Windows のキャレットを使わないアプリ用)。
    /// このクラスのスレッドで調べ、最大 waitMs 待つ。取れなければ null。
    /// </summary>
    public Rectangle? CaretBounds(int waitMs = 60)
    {
        Rectangle? result = null;
        var done = new ManualResetEventSlim();
        Enqueue(() =>
        {
            try
            {
                // UI Automation で取れなければ、ウィンドウのキャレット (MSAA の OBJID_CARET) を見る。Chrome は、Google ドキュメントのように
                // 入力位置を UI Automation で返さない編集画面でも、こちらでは返すことがある (拡大鏡などが使っている。issue #128)。
                if (Automation()?.Focused() is { IsPassword: false } element) result = element.CaretBounds() ?? AccessibleCaretBounds();
            }
            finally
            {
                done.Set();
            }
        });
        return done.Wait(waitMs) ? result : null;
    }

    /// <summary>フォーカスのあるウィンドウのキャレットの四角形 (MSAA の OBJID_CARET)。取れなければ null。</summary>
    private static Rectangle? AccessibleCaretBounds()
    {
        var thread = Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out _);
        var info = new Native.GUITHREADINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.GUITHREADINFO>() };
        if (!Native.GetGUIThreadInfo(thread, ref info) || info.hwndFocus == IntPtr.Zero) return null;
        var iid = typeof(Accessibility.IAccessible).GUID;
        if (Native.AccessibleObjectFromWindow(info.hwndFocus, Native.OBJID_CARET, ref iid, out var accessible) != 0 || accessible is not Accessibility.IAccessible caret) return null;
        try
        {
            caret.accLocation(out var left, out var top, out var width, out var height, 0);
            // キャレットが無いときは 0,0,0,0 が返る
            return height is > 0 and < 200 && (left != 0 || top != 0) ? new Rectangle(left, top, Math.Max(1, width), height) : null;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.ReleaseComObject(caret);
        }
    }

    /// <summary>このクラスのスレッドで実行する。終了した後なら false。</summary>
    internal bool Enqueue(Action action)
    {
        try { _work.Add(action); }
        catch (InvalidOperationException) { return false; }
        return true;
    }

    private void Run()
    {
        foreach (var action in _work.GetConsumingEnumerable())
        {
            try { action(); }
            catch (Exception ex) { Diagnostics.Log.Warn($"フォーカスの確認で例外: {ex.Message}"); }
        }
    }

    private void InspectIfLatest(long sequence)
    {
        // 連続したフォーカス変更は、最新の 1 回だけ調べる。
        if (sequence == Interlocked.Read(ref _focusSequence)) InspectNow(sequence);
    }

    private FocusInfo InspectNow(long sequence)
    {
        var info = Inspect(out var affinityWindow);
        ApplyFocus(sequence, info, affinityWindow, _inspectedForeground, _inspectedFocus);
        return info;
    }

    private void ApplyFocus(long sequence, FocusInfo info, IntPtr affinityWindow, IntPtr foreground, IntPtr focusWindow)
    {
        // 調べている間にまたフォーカスが変わっていたら、この結果は採用しない (次の要求で調べ直す)。
        if (sequence != Interlocked.Read(ref _focusSequence)) return;
        // 同じ欄のままフォーカスの通知が来ただけなら、読んだ文字は残す
        var text = _state.Info == info && _state.Foreground == foreground && _state.FocusWindow == focusWindow ? _state.Text : new();
        _state = new FocusState(sequence, info, affinityWindow, foreground, focusWindow) { Text = text };

        // 変換中に入力先がパスワード欄・入力欄でない所に変わったら、変換中の内容を捨てさせる (移った先に入らないように)。
        // UI Automation で調べられなかっただけ (確認できない・フォーカスなし) のときは捨てない。
        if (sequence == Interlocked.Read(ref _focusSequence) && (info.IsPassword || !info.IsTextInput && info.Answered && info.Description != "フォーカスなし"))
        {
            CaptureLost?.Invoke(info.IsPassword ? "パスワード欄にフォーカスが移った" : "入力欄でない所にフォーカスが移った");
        }

        if (info.IsTextInput && !info.IsPassword)
        {
            RememberTextInputWindow(_inspectedForeground);
            var key = (info.Description, info.Bounds);
            if (_lastTextInput != key)
            {
                _lastTextInput = key;
                TextInputEntered?.Invoke();
            }
        }
        else _lastTextInput = null;

        // 変換ボックスが出ない理由を後から追えるように、判断が変わったらログに残す。
        var summary = $"{(info.IsPassword ? "パスワード欄" : info.IsTextInput ? "入力欄" : "入力欄ではない")}: {info.Description}";
        if (summary != _loggedDescription)
        {
            _loggedDescription = summary;
            Diagnostics.Log.Info($"フォーカス → {summary}{(info.IsTextInput && !info.IsPassword ? "" : " (変換ボックスは出しません)")}");
        }
    }

    private UiAutomation? _automation;
    private bool _automationUnavailable;

    /// <summary>UI Automation はこのクラスのスレッド (MTA) で作り、そのスレッドからだけ使う。</summary>
    private UiAutomation? Automation()
    {
        if (_automation is not null || _automationUnavailable) return _automation;
        try
        {
            _automation = new UiAutomation();
        }
        catch (Exception ex)
        {
            _automationUnavailable = true;
            Diagnostics.Log.Warn($"UI Automation を使えません。変換ボックスは出せません: {ex.Message}");
        }
        return _automation;
    }

    /// <summary>最後に調べたときの前面のウィンドウと、その中でフォーカスのあったウィンドウ (欄)。</summary>
    private IntPtr _inspectedForeground;
    private IntPtr _inspectedFocus;

    /// <summary>そのウィンドウのスレッドでフォーカスのあるウィンドウ。取れなければ IntPtr.Zero。</summary>
    private static IntPtr FocusedWindow(IntPtr foreground)
    {
        var info = new Native.GUITHREADINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.GUITHREADINFO>() };
        return Native.GetGUIThreadInfo(Native.GetWindowThreadProcessId(foreground, out _), ref info) ? info.hwndFocus : IntPtr.Zero;
    }

    /// <summary>その前に調べたときの前面のウィンドウと、調べた時刻。</summary>
    private IntPtr _inspectedForegroundBefore;
    private long _inspectedAt, _inspectedAtBefore;

    /// <summary>
    /// 種類も名前もクラス名も無い要素 (Chrome 系の自動入力の候補を閉じた直後に一瞬フォーカスが来る) で、
    /// 同じウィンドウで直前 (2 秒以内) に調べた所が入力欄の候補の行だったなら、打った文字は候補の元の入力欄に入るので入力欄として扱う。
    /// 直前が候補の行のときだけにするので、この判定が次の要素へ引き継がれていくことは無い
    /// (記録では、候補の行の 0.7 秒後にこの要素が来て、その 1.4 秒後にフォーカスが入力欄に戻っていた)。
    /// </summary>
    internal static bool KeepsPreviousTextInput(int controlType, string? name, string? className, FocusInfo previous, bool sameForeground, long sincePreviousMs) =>
        controlType == 0 && string.IsNullOrEmpty(name) && string.IsNullOrEmpty(className) &&
        IsSuggestionRow(previous.ClassName) && previous.IsTextInput && !previous.IsPassword && sameForeground && sincePreviousMs is >= 0 and <= 2000;

    /// <summary>入力欄の候補の一覧の行 (フォーカスは候補に移るが、打った文字は入力欄に入る)。</summary>
    internal static bool IsSuggestionRow(string? className) =>
        className is not null && (className.Contains("autocomplete", StringComparison.OrdinalIgnoreCase) ||
            className.Contains("OmniLinkItem", StringComparison.Ordinal) || className == "PopupRowContentView");

    private FocusInfo Inspect(out IntPtr affinityWindow)
    {
        affinityWindow = IntPtr.Zero;
        try
        {
            _inspectedForegroundBefore = _inspectedForeground;
            _inspectedForeground = Native.GetForegroundWindow();
            _inspectedFocus = FocusedWindow(_inspectedForeground);
            _inspectedAtBefore = _inspectedAt;
            _inspectedAt = Environment.TickCount64;
            // Meltype 自身の画面 (設定のドロップダウンなど) には UI Automation で問い合わせない。
            // 自分の UI スレッドに問い合わせが割り込むと、開いているドロップダウンが閉じてしまう。
            if (Input.ForegroundTracker.IsOwnWindow(Native.GetForegroundWindow())) return new FocusInfo(false, false, null, "Meltype の画面");
            var element = Automation()?.Focused();
            if (element is null) return new FocusInfo(false, false, null, "フォーカスなし");
            // クリックで調べ始めたときは、フォーカスがまだ前の欄にあることがあるので、UI Automation で取った欄の窓で見る
            if (Input.ForegroundTracker.TypingAllowedWindows.ContainsKey(_inspectedForeground) &&
                Input.ForegroundTracker.DirectInputControls.ContainsKey(new IntPtr(element.NativeWindowHandle))) return new FocusInfo(false, false, null, "Meltype の画面 (横取りしない欄)");
            var type = element.ControlType;
            var description = $"{ControlTypeName(type)} \"{TrimElementName(element.Name)}\" ({element.ClassName})";
            if (element.IsPassword) return new FocusInfo(true, true, element.Bounds, description);

            var editable = false;
            if (type is UiAutomation.ControlTypeEdit or UiAutomation.ControlTypeDocument)
            {
                editable = !(element.HasValuePattern && element.IsReadOnly);
            }
            else if (type is UiAutomation.ControlTypeComboBox)
            {
                // 選ぶだけのドロップダウン (設定画面の はい/いいえ など) は文字を打つ欄ではない。打ち込める ComboBox だけ。
                editable = element.HasValuePattern && !element.IsReadOnly;
            }
            else if (IsSuggestionRow(element.ClassName))
            {
                // 入力欄の候補の一覧 (Discord の @メンション・#チャンネルの候補、Vivaldi の検索欄・アドレスバーの候補、
                // Chrome・Edge・Vivaldi のフォームの自動入力の候補 PopupRowContentView)。
                // フォーカスは候補の行に移るが、打った文字は入力欄に入るので、入力欄として扱う
                // (Vivaldi の金額の欄で 25000 と打つと、候補が出ていて最初の 2 が変換ボックスを通らずに消えていた)。
                editable = true;
            }
            else if (KeepsPreviousTextInput(type, element.Name, element.ClassName, _info, _inspectedForegroundBefore == _inspectedForeground, _inspectedAt - _inspectedAtBefore))
            {
                // 自動入力の候補を閉じた直後に一瞬フォーカスが来る、種類も名前も無い要素。
                editable = true;
                description += " (直前の入力欄のまま)";
            }
            else if (element.HasTextPattern && element.IsKeyboardFocusable)
            {
                // Windows Terminal などは Edit ではなく TextPattern を持つ独自コントロール。
                editable = true;
            }
            else if (type == ControlTypeGroup && element.IsKeyboardFocusable && LooksLikeInputClass(element.ClassName))
            {
                // Web アプリの独自の入力欄 (Chatwork の検索欄: Group "チャット名、メッセージ内容を検索" (… inputLong))。
                // UI Automation では Group で、ValuePattern も TextPattern も IAccessible2 の EDITABLE も持たないが、クラス名が入力欄 (issue #70)
                editable = true;
                description += " (クラス名が入力欄)";
            }
            else if (element.IsKeyboardFocusable && element.IsIa2Editable())
            {
                // Chromium / Electron の contenteditable は、空欄の間は UI Automation では
                // Group で ValuePattern / TextPattern を持たなくても、IAccessible2 では
                // EDITABLE として公開されることがある。
                editable = true;
                description += " (IAccessible2: 編集可能)";
            }

            // UI Automation では入力欄と分からなくても、Windows のキャレット (点滅する縦線) を出しているなら文字を打つ所
            // (サクラエディタなど、独自の編集画面を持つ Win32 のアプリ)。
            // ただし一覧・ツリーの行 (Outlook のメール一覧の LeafRow など) は、キャレットがあっても入力欄ではない。
            // 入力欄とみなすと、フォルダを開いたときに Outlook が固まって落ちていた (#1226)。
            if (!editable && !IsListRow(type, element.ClassName) && HasCaret())
            {
                editable = true;
                description += " (キャレットあり)";
            }
            // 画面をすべて自分で描くエディター (Zed・LibreOffice) は、UI Automation でもキャレットでも入力欄と分からない (issue #75, #228)。
            // フォーカスがウィンドウそのものにあるときは編集画面とみなす。Zed は「コード」の種類なので、変換ボックスを開くのは
            // コメント・文字列の中か、半角/全角 で日本語にした行だけ (ほかの所のキーは今までどおりそのまま通す)。
            if (!editable && element.ClassName is { } windowClass && EditorWindowClasses.Contains(windowClass))
            {
                editable = true;
                description += " (エディターの画面)";
            }
            // LINE: フォーカスがウィンドウそのもの (Window・Pane) なら、入力欄に打っているとみなす (#373)
            if (!editable && type is ControlTypeWindow or ControlTypePane && TreatsWindowAsTextInput?.Invoke() == true)
            {
                editable = true;
                description += " (ウィンドウを入力欄とみなすアプリ)";
            }
            // Affinity はキャンバスを照合し、文字編集中の IME 応答で確認する (issue #289)。
            if (!editable && IsAffinityCanvasCandidate(ForegroundProcessName?.Invoke(), type, element.ClassName))
            {
                // 0 は Affinity の追加確認なしを表す。
                var window = element.NativeWindowHandle;
                if (window != 0 && Automation()?.IsRenderControl(_inspectedForeground, element, window) == true)
                {
                    affinityWindow = new IntPtr(window);
                    editable = HasActiveImeContext(_inspectedForeground, affinityWindow);
                    description += " (Affinity のキャンバス)";
                }
            }
            return new FocusInfo(editable, false, element.Bounds, description, element.Name, element.ClassName ?? "");
        }
        catch (Exception ex)
        {
            affinityWindow = IntPtr.Zero;
            return new FocusInfo(false, false, null, $"確認できない: {ex.GetType().Name}", Answered: false);
        }
    }

    private const int ControlTypeGroup = 50026;

    /// <summary>
    /// Web の要素のクラス名 (空白区切り) に、入力欄を表す名前があるか: input・inputLong・searchInput・search-input・chat_input。
    /// 入力欄を囲む枠・ボタン (input-group、inputWrapper、inputButton) は除く。
    /// </summary>
    internal static bool LooksLikeInputClass(string? className)
    {
        if (string.IsNullOrEmpty(className)) return false;
        foreach (var token in className.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var lower = token.ToLowerInvariant();
            var at = lower.IndexOf("input", StringComparison.Ordinal);
            if (at < 0) continue;
            if (NotInputParts.Any(lower.Contains)) continue;
            // input の前は語の頭 (先頭・区切り・大文字の語の切れ目: searchInput)、後ろは終わりか大文字・区切り (inputLong、input-field)
            var start = at == 0 || lower[at - 1] is '-' or '_' || char.IsAsciiLetterUpper(token[at]);
            var end = at + 5;
            var finish = end == token.Length || token[end] is '-' or '_' || char.IsAsciiLetterUpper(token[end]);
            if (start && finish) return true;
        }
        return false;
    }

    /// <summary>
    /// 一覧・ツリーの行と、Outlook のメール一覧の行。キャレットがあっても文字を打つ所ではない。
    /// DataItem は Excel のセルでもある (選んでそのまま打てる) ので、Outlook の行 (LeafRow) だけにする。
    /// </summary>
    private static bool IsListRow(int controlType, string? className) =>
        controlType is 50007 /* ListItem */ or 50024 /* TreeItem */ || (controlType == 50029 /* DataItem */ && className == "LeafRow");

    private static readonly string[] NotInputParts = ["group", "wrap", "container", "label", "button", "btn", "icon"];
    private const int ControlTypeWindow = 50032, ControlTypePane = 50033;

    internal static bool IsAffinityCanvasCandidate(string? processName, int controlType, string? className) =>
        string.Equals(processName, "Affinity.exe", StringComparison.OrdinalIgnoreCase) &&
        (controlType is UiAutomation.ControlTypePane or UiAutomation.ControlTypeText) && className == "Static";

    private static bool HasActiveImeContext(IntPtr foreground, IntPtr contextWindow)
    {
        bool StillFocused() => contextWindow != IntPtr.Zero && WindowsIme.ImeTarget.FromForeground() is { } target &&
            target.TopLevel == foreground && target.Focus == contextWindow;
        return StillFocused() && WindowsIme.Imm32ImeController.HasInputContext(contextWindow, 20) && StillFocused();
    }

    /// <summary>入力欄が UI Automation に出てこない、画面をすべて自分で描くエディターのウィンドウのクラス名。</summary>
    // Zed::Window: Zed (issue #75)
    // SALFRAME: LibreOffice (Writer・Calc・Impress など)。支援技術が動いていないと UI Automation で文書の中身を出さず、
    // フォーカスは文書の窓そのもの (ControlType Window) になる (issue #228)。Calc のセルも、打てばそのまま編集が始まる
    private static readonly HashSet<string> EditorWindowClasses = new(StringComparer.Ordinal) { "Zed::Window", "SALFRAME" };

    /// <summary>前面のウィンドウのスレッドが、フォーカスのあるウィンドウにキャレットを出しているか。</summary>
    private static bool HasCaret()
    {
        var thread = Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out _);
        var info = new Native.GUITHREADINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.GUITHREADINFO>() };
        return Native.GetGUIThreadInfo(thread, ref info) && info.hwndCaret != IntPtr.Zero && info.hwndCaret == info.hwndFocus;
    }

    private static string ControlTypeName(int type) => type switch
    {
        UiAutomation.ControlTypeEdit => "Edit",
        UiAutomation.ControlTypeDocument => "Document",
        UiAutomation.ControlTypeComboBox => "ComboBox",
        _ => $"ControlType {type}",
    };

    /// <summary>自己診断用: UI Automation でデスクトップの要素を取れるか。</summary>
    public static string Probe() => new UiAutomation().Root() is { } root ? ControlTypeName(root.ControlType) : "(取れない)";

    internal static string TrimElementName(string text)
    {
        const int limit = 30;
        if (text.Length <= limit) return text;
        // 上限がサロゲートペアの間にあるときは、上位サロゲートをログに残さない (#2668)。
        var end = char.IsSurrogatePair(text, limit - 1) ? limit - 1 : limit;
        return text[..end] + "…";
    }

    public void Dispose()
    {
        _work.CompleteAdding();
        _thread.Join(1000);
    }
}
