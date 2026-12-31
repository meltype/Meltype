// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Frozen;
using Meltype.Config;

namespace Meltype.Ime;

/// <summary>入力欄の性質 (パスワード欄・ターミナル・学習しない欄・ゲーム) と、入力を受け持つか。</summary>
internal static class ImeFields
{
    /// <summary>
    /// パスワード欄か。
    /// ワークアラウンド: ターミナルの sudo・ssh は、パスワードを尋ねていることを OS に知らせない (エコーを止めるだけ) ので、
    /// キャレットの前の行がパスワードのプロンプトならパスワード欄とする (#1201)。
    /// </summary>
    internal static bool IsPassword(ImeField? field) =>
        field is not null && (field.Traits.Contains(ImeTrait.Password) ||
            field.Before is { } before && IsTerminal(field) && LineContext.IsPasswordPrompt(before));

    /// <summary>
    /// ターミナルか。ImeTrait.Terminal は IBus・fcitx5・meltype-tty しか送らないので、Windows・macOS のためにアプリ・要素の名前でも見る。
    /// アプリ別設定の種類は見ない (種類を「一般」にしたターミナルでも、パスワードは日本語にしない)。
    /// </summary>
    internal static bool IsTerminal(ImeField field) =>
        field.Traits.Contains(ImeTrait.Terminal) || field.App is { } app && LineContext.ClassifyFocus(app, field.Element) == CodeFocus.Terminal;

    /// <summary>アドレスを打つ欄か。. / は句読点・中黒にせず、打った半角のまま入れる。</summary>
    internal static bool IsAddress(ImeField? field) => field?.Traits.Any(trait => trait is ImeTrait.Email or ImeTrait.Url) == true;

    /// <summary>入力を学習しない欄か。メールアドレスの欄では、打っている途中のアドレスや打ち間違いを、ほかの欄の候補に出さないために学習しない。</summary>
    internal static bool ForbidsLearning(ImeField? field) =>
        IsPassword(field) || field?.Traits.Any(trait => trait is ImeTrait.Private or ImeTrait.Email) == true;

    /// <summary>
    /// この入力欄で入力を受け持つか。設定「動作モード」がこのフロントの入力方式で、一時停止中・アプリ別設定で OFF・ゲーム (Meltype キーボード)・パスワード欄・
    /// 日本語以外の入力言語 (設定)・数字の入力欄・メールアドレスの入力欄 (Windows)・フロントが文字を送れない所・入力欄でない所 (アプリ別設定で「入力欄とみなす」アプリとターミナルを除く) でない。
    /// </summary>
    public static bool IsActive(IImeEnvironment environment, Settings settings, ImeField? field)
    {
        var traits = field?.Traits ?? [];
        var app = field?.App;
        return (environment.InputMethod is not { } method || settings.Mode == method) && settings.Enabled &&
            // ユーザー辞書に読みで登録したアドレスを、メールアドレスの欄でも候補から入れられるように受け持つ。
            // Windows (InputMethod がある) では、ブラウザーの type=email を英数で打つ今までの動きを変えない。
            !(traits.Contains(ImeTrait.Email) && environment.InputMethod is not null) &&
            !IsPassword(field) && !traits.Contains(ImeTrait.Numeric) && !traits.Contains(ImeTrait.Unreachable) &&
            !(settings.JapaneseKeyboardOnly && traits.Contains(ImeTrait.OtherLanguage)) &&
            !(traits.Contains(ImeTrait.NonText) && !IsGameChat(field) && !settings.TreatsAsTextInput(app) && !(app is not null && LineContext.TerminalProcesses.Contains(app))) &&
            settings.IsAppEnabled(app) && !(environment.InputMethod == InputMode.Keyboard && IsGame(field));
    }

    /// <summary>
    /// ゲーム (フロントがゲームと推測した所。ImeTrait.Game) で、チャット欄が開いていないか。Meltype キーボードはゲームでは止める (チャット欄が開いている間 (IsGameChat) だけ受け持つ)。
    /// Meltype IME・macOS・Linux のフロントは OS の IME そのものなので、止めるとチャットで日本語を打てなくなる (#1805)。
    /// 受け持ったまま英数で始め、英数ではキーを横取りしない (自動判定もしない) ので、操作のキーはそのままゲームに届く。
    /// </summary>
    public static bool IsGame(ImeField? field) => IsGameApp(field) && !IsGameChat(field);

    /// <summary>
    /// ゲームで、チャット欄が開いている (ImeTrait.ImeContext)。macOS・Linux のフロントは ImeContext を送らないので、false。
    /// 仕様と OS ごとの事実は docs/dev/TEXT_ENTRY.md。変更したら同じ PR で更新する。
    /// </summary>
    public static bool IsGameChat(ImeField? field) =>
        IsGameApp(field) && field?.Traits.Contains(ImeTrait.ImeContext) == true;

    internal static bool IsGameApp(ImeField? field) => field?.Traits.Contains(ImeTrait.Game) == true;

    /// <summary>
    /// 入力欄に入ったことを、入力モードの表示で知らせるか。OS のシェルの画面 (GNOME のアプリ一覧の検索欄など) は、
    /// 開くアニメーションの途中のキャレットの位置しか知らせてこないので、入ったときは出さない。
    /// </summary>
    public static bool AnnouncesFocus(ImeEvent e) => e is ImeEvent.WithCaret { Caret.FocusEntered: true } && !ShellApps.Contains(e.Field?.App ?? "");

    internal static readonly FrozenSet<string> ShellApps = [with(StringComparer.Ordinal), "gnome-shell"];
}
