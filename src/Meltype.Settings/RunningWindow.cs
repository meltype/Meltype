// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Controls;
using Meltype.Config;

namespace Meltype.SettingsApp;

/// <summary>
/// Windows: このフォルダーの設定アプリがもう開いていれば、新しい窓を作らずに、その窓を使う
/// (トレイ・スタートメニュー・利用者が割り当てたキーのどれから開いても、窓を増やさない)。
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class RunningWindow
{
    private static readonly uint UserDictionaryMessage = RegisterWindowMessage("Meltype.Settings.ShowUserDictionary");

    /// <summary>開いている窓に start を出して前に出す。窓が無いか、start が別の窓で出すもの (使い方・リリースノート) なら false。</summary>
    public static bool Show(StartScreen start)
    {
        if (start is not (StartScreen.Home or StartScreen.UserDictionary)) return false;
        if (Find(TimeSpan.FromSeconds(10)) is not { } window) return false;
        // 管理者として動いている設定アプリには送れない
        if (start == StartScreen.UserDictionary && !PostMessage(window, UserDictionaryMessage, 0, 0)) return false;
        if (IsIconic(window)) ShowWindow(window, SW_RESTORE);
        SetForegroundWindow(window);
        return true;
    }

    /// <summary>ほかの設定アプリが <see cref="Show"/> でユーザー辞書を頼んだら、showUserDictionary を呼ぶ。</summary>
    public static void Listen(Window window, Action showUserDictionary) =>
        Win32Properties.AddWndProcHookCallback(window, (IntPtr _, uint message, IntPtr _, IntPtr _, ref bool handled) =>
        {
            if (message != UserDictionaryMessage) return 0;
            handled = true;
            showUserDictionary();
            return 0;
        });

    // 先に起動した設定アプリの窓。起動の途中でまだ窓が無ければ、作るまで最長 wait 待つ。
    // 先に起動したものだけを見るのは、同時に起動した 2 つが互いに譲って、どちらも窓を出さずに終わるのを防ぐため
    private static IntPtr? Find(TimeSpan wait)
    {
        using var self = Process.GetCurrentProcess();
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            var processes = Process.GetProcessesByName("MeltypeSettings");
            try
            {
                var earlier = processes.Where(p => p.SessionId == self.SessionId && WindowsAppProcesses.InThisFolder(p.Id, "MeltypeSettings.exe") && StartedBefore(p, self)).ToList();
                if (earlier.Count == 0) return null;
                if (earlier.FirstOrDefault(p => p.MainWindowHandle != IntPtr.Zero) is { } shown) return shown.MainWindowHandle;
            }
            finally
            {
                foreach (var process in processes) process.Dispose();
            }
            if (deadline.Elapsed >= wait) return null;
            Thread.Sleep(100);
        }
    }

    private static bool StartedBefore(Process process, Process self)
    {
        try
        {
            return (process.StartTime, process.Id).CompareTo((self.StartTime, self.Id)) < 0;
        }
        catch (InvalidOperationException)
        {
            // 調べている間に終わった
            return false;
        }
    }

    private const int SW_RESTORE = 9;

    [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessage(string name);

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(IntPtr hwnd, int command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(IntPtr hwnd);
}
