// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;
using Meltype.Config;
using Meltype.Input;
using Meltype.Libraries.CodeText;

namespace Meltype.Ime;

/// <summary>コードの入力欄 (コードの行は英数のままアプリに通す。半角/全角 でその行だけ日本語にする)。</summary>
internal static class CodeLines
{
    /// <summary>
    /// フォーカスのある所の種類。OS がターミナルと知らせてきたら、アプリ別設定の種類が「一般」でなければターミナル。アプリの種類が「コード」なら、ターミナル・エディターと要素の名前から決める。
    /// README.md などの文章のファイルを開いているなら一般。ゲームなら一般。打つと開く補完の一覧 (VS Code など) に移っただけなら null (今までのまま)。
    /// </summary>
    internal static CodeFocus? CodeFocusOf(ImeField field, Settings settings)
    {
        // ゲームと判定した入力欄は、ターミナルの性質が付いていてもゲームとしてだけ扱う (チャット欄で日本語を打てるように。docs/dev/TEXT_ENTRY.md)
        if (ImeFields.IsGameApp(field)) return CodeFocus.None;
        if (field.Traits.Contains(ImeTrait.Terminal))
            return settings.HasGeneralProfile(field.App)
                ? CodeFocus.None
                : CodeFocus.Terminal;
        if (field.App is not { } app || settings.ProfileFor(app) != AppProfile.Code || field.Title is { } title && LineContext.IsDocumentTitle(title)) return CodeFocus.None;
        // UI Automation のフォーカスは一覧の行に移るが、打った文字はエディターに入る
        if (field.Element?.ClassName.Contains("monaco-list-row", StringComparison.Ordinal) == true) return null;
        return LineContext.ClassifyFocus(app, field.Element);
    }

    // ==== ワークアラウンド: ターミナルがキャレットの前の文字を渡さないことへの対処 (#1687) ====
    // 本体は判断を事実だけでするのが原則で、打ったキーから入力欄の中身を推測するのはこの 1 か所だけの例外。
    // 渡さないのはターミナル側の事情 (Windows Terminal の TSF は文書を持たないので空、iTerm2 は日本語を出したあと読めない)。
    // Meltype IME の要求の中で UI Automation で読み直す方法は、待ち合いになるので採らなかった (Windows Terminal の UI Automation は
    // XAML の automation peer で、アプリの UI スレッドで答える。そのスレッドは DLL の中で本体の応答を待って止まっている)。
    // ターミナルが渡すようになったら、ImeSessionState.Line・LineBefore・TrackLine・TypesText はまとめて消す。Line を読むのは LineBefore だけにし、状態を足さない。

    /// <summary>
    /// コードの行の判断と変換の文脈に使うキャレットの前。コードの入力欄でキャレットの前が届かない (ターミナルで空のときも) ときだけ、
    /// <see cref="ImeSessionState.Line"/> を使う (ワークアラウンド)。
    /// </summary>
    internal static string? LineBefore(ImeSessionState state, ImeField? field) =>
        CodeInput(state) && field is { } f && (f.Before is null || f.Before.Length == 0 && CodeTerminal(state)) ? state.Line.ToString() : field?.Before;

    internal static void TrackLine(ImeSessionState state, ImeEvent e, SessionResult result)
    {
        if (e is ImeEvent.WithCaret { Caret: var caret } && (caret.FocusEntered || caret.FocusLeft || caret.Moved && !TypesText(caret.PassedKey))) state.Line.Clear();
        foreach (var edit in result.Commits) AppendToLine(state, edit.Text);
        if (e is not ImeEvent.KeyPressed { Key: var key } || result.Consumed) return;
        var vk = key.Vk != 0 ? ToggleShortcut.NormalizeKey(key.Vk) : InputModes.VirtualKeyOf(key.Ch);
        if (key.Ctrl || key.Alt || key.Command) state.Line.Clear();
        else if (key.Text is { Length: > 0 } text) AppendToLine(state, text);
        else if (key.Ch is >= 0x20 and < 0x10000 && !char.IsControl((char)key.Ch)) AppendToLine(state, ((char)key.Ch).ToString());
        else if (vk == VirtualKeys.Back) state.Line.Length = Math.Max(0, state.Line.Length - 1);
        else if (!VirtualKeys.IsModifier(vk) && !InputModes.IsLockKey(vk)) state.Line.Clear();
    }

    internal static void AppendToLine(ImeSessionState state, string text)
    {
        if (text.LastIndexOf('\n') is var newline and >= 0)
        {
            state.Line.Clear();
            text = text[(newline + 1)..];
        }
        state.Line.Append(text);
        if (state.Line.Length > MaxLine) state.Line.Remove(0, state.Line.Length - MaxLine);
    }

    internal const int MaxLine = 4000;

    /// <summary>アプリに通すと文字が入るキーか (キャレットが動いても、打った文字の後ろに進んだだけ)。null は文字が変わっただけ。</summary>
    internal static bool TypesText(int? vk) =>
        vk is null or VirtualKeys.Back or VirtualKeys.Space or >= 0x30 and <= 0x5A or >= 0x60 and <= 0x6F or >= 0xBA and <= 0xE2;

    public static bool CodeInput(ImeSessionState state) => state.Code is not null;

    /// <summary>コードの入力欄がターミナルか。</summary>
    public static bool CodeTerminal(ImeSessionState state) => state.Code?.Terminal == true;

    internal static bool StartsInCode(ImeField field, Settings settings) =>
        CodeFocusOf(field, settings) is { } focus && focus != CodeFocus.None &&
        Classify(field.Before, settings, focus == CodeFocus.Terminal) == LineKind.Code;

    /// <summary>
    /// コードの入力欄で、コードの行を日本語にする (japanese) / 英数に戻す。半角/全角 を押したとき。
    /// コードの行 (コメント・文字列の外) を日本語にしたとき、日本語にしていたのを英数に戻したときに true。
    /// コメント・文字列の中、コードの入力欄でないときは何もせずに false (IME の ON/OFF を切り替える)。
    /// </summary>
    internal static bool SetCodeLine(ImeSessionState state, bool japanese, string? before, Settings settings)
    {
        if (state.Code is not { } code || CompositionController.IsDirect(state.Composition) || CompositionController.IsComposing(state.Composition)) return false;
        if (!japanese)
        {
            if (!code.JapaneseLine) return false;
            state.Code = code with { JapaneseLine = false };
            Diagnostics.Log.Info("コードの行: 英数に戻す");
            return true;
        }
        if (code.JapaneseLine || CodeLineKind(state, before, settings) != LineKind.Code) return false;
        state.Code = code with { JapaneseLine = true };
        Diagnostics.Log.Info("コードの行: 日本語で入力 (改行しても続ける。キャレットが別の場所に移るか、もう一度押すまで)");
        return true;
    }

    /// <summary>
    /// 次に打つキーが、コードの行なので英数のままアプリに通るか (入力モードの表示に使う)。
    /// before はキャレットの前。
    /// </summary>
    internal static bool CodeEnglishAt(ImeSessionState state, string? before, Settings settings)
    {
        if (state.Code is not { } code || CompositionController.IsDirect(state.Composition) || CompositionController.IsComposing(state.Composition)) return false;
        return !code.JapaneseLine && CodeLineKind(state, before, settings) == LineKind.Code;
    }

    /// <summary>
    /// キャレットを動かすことがあるキーをアプリに通した (vk はそのキー、control は Ctrl を押していたか)。半角/全角 で日本語にしていたコードの行を英数に戻すか決める。
    /// 矢印・Home・End・PageUp・PageDown と、Esc (vim などの操作に移る) は、すぐに戻す。改行・BackSpace・Delete では戻さない。
    /// Ctrl の操作 (保存・貼り付け・元に戻す) と Tab は、キャレットが動いたかをキーから決められないので、次に届いた入力欄の文字で決める (<see cref="SettleCaret"/>)。
    /// キャレットの前後が届かない入力欄では、すぐに戻す。
    /// 仕様は docs/dev/CODE_INPUT.md、OS ごとの事実は docs/dev/TEXT_ENTRY.md。変更したら同じ PR で更新する。
    /// </summary>
    public static void KeyPassed(ImeSessionState state, int vk, bool control)
    {
        if (state.Code is not { JapaneseLine: true } code) return;
        if (MovesCaret(vk)) ForgetCodeLine(state);
        else if (!control && vk != VirtualKeys.Tab) return;
        else if (state.Field is { Before: not null, After: not null }) state.Code = code with { Unsettled = true };
        else ForgetCodeLine(state);
    }

    /// <summary>
    /// 出来事に付いてきた入力欄の文字と、キャレットの移動の知らせから、半角/全角 で日本語にしていたコードの行を英数に戻すか決める。previous は前の出来事の入力欄。
    /// クリックなどキーを伴わない移動も、キャレットが前と同じ場所なら戻さない (アプリは、動いていなくても選択の変化を知らせることがある)。
    /// ターミナルは、出力でもキャレットが動くので、キーを伴わない移動では戻さない。
    /// </summary>
    public static void SettleCaret(ImeSessionState state, ImeField? previous, ImeEvent e)
    {
        if (state.Code is not { JapaneseLine: true } code) return;
        var caret = (e as ImeEvent.WithCaret)?.Caret;
        // 押したキーの解放は、アプリがキーを処理する前に届くことがあるので、決めるのに使わない
        var settles = code.Unsettled && e.Field is not null && (caret is not null || e is ImeEvent.KeyPressed);
        if (settles) state.Code = code with { Unsettled = false };
        var moved = caret?.PassedKey is { } vk && (MovesCaret(vk) ||
            (caret.Ctrl || vk == VirtualKeys.Tab || vk == 0 && !CodeTerminal(state)) && !SamePlace(previous, e.Field));
        if (moved || settles && !SamePlace(previous, e.Field)) ForgetCodeLine(state);
    }

    /// <summary>矢印・Home・End・PageUp・PageDown と Esc。</summary>
    private static bool MovesCaret(int vk) => vk is VirtualKeys.Escape or (>= 0x21 and <= 0x28);

    /// <summary>
    /// 前後の文字から見て、キャレットが前と同じ場所か。キャレットの前で文字が増減しただけ (貼り付け・Tab の字下げ・確定) も同じ場所とする。
    /// 前後のどちらかが届かなければ、分からないので false。空行から空行への移動のように、前後の文字が同じ場所は見分けられない。
    /// </summary>
    internal static bool SamePlace(ImeField? previous, ImeField? current) =>
        previous is { Before: { } before, After: { } after } && current is { Before: { } nowBefore, After: { } nowAfter } &&
        after == nowAfter && (Extends(before, nowBefore) || Extends(nowBefore, before));

    /// <summary>longer が shorter の後ろに文字を足したものか。フロントは前の文字を <see cref="MaxLine"/> 文字までしか送らないので、足した分だけ先頭が落ちたものも含む。</summary>
    private static bool Extends(string shorter, string longer)
    {
        if (longer.StartsWith(shorter, StringComparison.Ordinal)) return true;
        const int Overlap = 200;
        if (shorter.Length < Overlap || longer.Length < MaxLine) return false;
        var dropped = shorter.IndexOf(longer[..Overlap], StringComparison.Ordinal);
        return dropped > 0 && longer.StartsWith(shorter[dropped..], StringComparison.Ordinal);
    }

    /// <summary>コードの行を日本語にしていたのをやめる (キャレットが別の場所に移った・フォーカスが外れた)。</summary>
    public static void ForgetCodeLine(ImeSessionState state)
    {
        if (state.Code is not { JapaneseLine: true } code) return;
        state.Code = code with { JapaneseLine = false, Unsettled = false };
        Diagnostics.Log.Info("コードの行: キャレットが別の場所に移ったので英数に戻す");
    }

    /// <summary>キーを処理するときの、キャレットの位置の種類。コードの入力欄で入力していないときだけ。ほかは null。</summary>
    internal static LineKind? KindForKey(ImeSessionState state, string? before, Settings settings) =>
        CodeInput(state) && !CompositionController.IsComposing(state.Composition) ? CodeLineKind(state, before, settings) : null;

    /// <summary>キャレットの位置の種類。キャレットの前が分からない入力欄 (周辺文字列を返さないターミナル) はコードの行とする (日本語にするには SetCodeLine)。</summary>
    internal static LineKind CodeLineKind(ImeSessionState state, string? before, Settings settings) => Classify(before, settings, CodeTerminal(state));

    private static LineKind Classify(string? before, Settings settings, bool terminal) =>
        before is null ? LineKind.Code : CodeText.Classify(before, settings, terminal);
}
