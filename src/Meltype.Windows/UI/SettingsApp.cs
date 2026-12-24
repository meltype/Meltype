// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Meltype.UI;

/// <summary>
/// 設定アプリ (src/Meltype.Settings を NativeAOT でビルドした MeltypeSettings.exe)。Build-Package.ps1 が Meltype.exe と同じフォルダーに置く
/// (ポータブル版の印 Meltype.portable を同じフォルダーから見て、同じデータフォルダーを使う)。
/// </summary>
internal static class SettingsApp
{
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);

    /// <summary>設定アプリを起動する。もう開いていれば、起動した設定アプリが、開いている窓を前に出して終わる (Meltype.Settings の RunningWindow)。</summary>
    public static void Open(params string[] arguments)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "MeltypeSettings.exe");
        try
        {
            var start = new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            // 前に出す権利は、クリックを受けた Meltype.exe にある。起動した設定アプリが、開いている窓を前に出せるように渡す
            AllowSetForegroundWindow(process.Id);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            // Meltype.Windows だけをビルドして動かしているとき (設定アプリは別のプロジェクト)
            MessageBox.Show($"設定アプリを起動できませんでした: {ex.Message}\n\n{path}", "Meltype", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
