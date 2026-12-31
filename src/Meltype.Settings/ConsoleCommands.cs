// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Runtime.InteropServices;
using Meltype.Config;

namespace Meltype.SettingsApp;

/// <summary>窓を開かずに終わるコマンド。どれも終了コードを返す。</summary>
internal static partial class ConsoleCommands
{
    private const string Usage = """
        使い方:
          MeltypeSettings                                    設定アプリを開く
          MeltypeSettings --page user-dictionary             ユーザー辞書のページを開く
          MeltypeSettings --enabled <true | false | toggle>  再開 / 一時停止 / 切り替え
          MeltypeSettings --help                             この使い方を表示する
        """;

    public static int Help()
    {
        AttachToParent();
        Console.Out.WriteLine(Usage);
        return 0;
    }

    public static int Invalid(string given) => Fail($"引数が違います: {given}\n\n{Usage}");

    /// <summary>「有効にする」(<see cref="Settings.Enabled"/>) を変える。動いている Meltype は config.json を読み直して反映するので、終了コード 0 は config.json を変えたことだけを表す。</summary>
    public static int SetEnabled(Func<bool, bool> change)
    {
        try
        {
            SettingsFile.EditOnce(AppPaths.ConfigFile, settings => settings.Enabled = change(settings.Enabled));
            return 0;
        }
        // 利用者が書いた中身から出る例外は型で分けられない (DataFile)
        catch (Exception ex)
        {
            return Fail($"{AppPaths.ConfigFile} を変更できませんでした: {ex.Message}");
        }
    }

    private static int Fail(string message)
    {
        AttachToParent();
        Console.Error.WriteLine(message);
        return 1;
    }

    // WinExe はコンソールを持たないので、親ターミナル (cmd / PowerShell) に付け直してから書く
    private static void AttachToParent()
    {
        if (OperatingSystem.IsWindows()) AttachConsole(0xFFFFFFFF);
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(uint processId);
}
