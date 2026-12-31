// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

namespace Meltype.SettingsApp;

/// <summary>最初に出す画面。</summary>
internal enum StartScreen
{
    Home,
    UserDictionary,

    /// <summary>更新したあとの初めての起動で、Meltype.exe (Windows) と入力している Meltype (Mac・IBus・fcitx5) が出させる。</summary>
    ReleaseNotes,

    /// <summary>初めて起動したときに、Meltype.exe (Windows) と入力している Meltype (Mac・IBus・fcitx5) が出させる。</summary>
    Welcome,
}

/// <summary>設定アプリの起動の引数。インストールのウィザード (--setup) は <see cref="SetupWindow.FromArgs"/>。</summary>
internal abstract record StartupCommand
{
    private StartupCommand() { }

    /// <summary>窓を開く。ほかのコマンドは、窓を開かずにコンソールに書いて終わる (<see cref="ConsoleCommands"/>)。</summary>
    public sealed record Open(StartScreen Screen) : StartupCommand;

    /// <summary>「有効にする」を、今の値から change で変える。</summary>
    public sealed record SetEnabled(Func<bool, bool> Change) : StartupCommand;

    public sealed record Help : StartupCommand;

    public sealed record Invalid(string Given) : StartupCommand;

    // --page と --enabled は利用者がスクリプトに書くので、画面の見出しや設定の名前を変えても変えない
    public static StartupCommand Parse(string[] args) => args switch
    {
        [] => new Open(StartScreen.Home),
        ["--page", "user-dictionary"] => new Open(StartScreen.UserDictionary),
        ["--release-notes"] => new Open(StartScreen.ReleaseNotes),
        ["--welcome"] => new Open(StartScreen.Welcome),
        ["--enabled", "true"] => new SetEnabled(_ => true),
        ["--enabled", "false"] => new SetEnabled(_ => false),
        ["--enabled", "toggle"] => new SetEnabled(enabled => !enabled),
        ["--help"] => new Help(),
        _ => new Invalid(string.Join(" ", args)),
    };
}
