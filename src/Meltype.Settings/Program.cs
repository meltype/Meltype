// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using FluentAvalonia.Styling;
using Meltype.Config;
using Meltype.Diagnostics;

namespace Meltype.SettingsApp;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // OS の設定 (GNOME の入力ソースなど) から開くと、標準エラー出力はどこにも残らない
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            CrashLog.Write($"Meltype の設定 {ProjectInfo.WithCommit(ProjectInfo.CoreVersion)}", e.ExceptionObject);
        // --setup <setup.exe> <setup.exe の引数>: インストールのウィザード (setup.exe が一時フォルダーに展開したこの exe を起動する)
        if (OperatingSystem.IsWindows() && SetupWindow.FromArgs(args) is { } setup) return Run(args, setup);
        return StartupCommand.Parse(args) switch
        {
            StartupCommand.Open open => OperatingSystem.IsWindows() && RunningWindow.Show(open.Screen) ? 0 : Run(args, () => SettingsWindow(open.Screen)),
            StartupCommand.SetEnabled enabled => ConsoleCommands.SetEnabled(enabled.Change),
            StartupCommand.Help => ConsoleCommands.Help(),
            StartupCommand.Invalid invalid => ConsoleCommands.Invalid(invalid.Given),
            _ => throw new UnreachableException(),
        };
    }

    private static int Run(string[] args, Func<Window> window)
    {
        FamilylessFonts.Exclude();
        var builder = AppBuilder.Configure(() => new App(window)).UsePlatformDetect()
            .With(new FontManagerOptions { DefaultFamilyName = JapaneseFont() });
        // Wayland セッションの XWayland では IM の環境変数が設定されない (LinuxInputMethod を参照)。
        // 見つけた IME は LANG が CJK でなくても使う (Avalonia の X11 バックエンドは LANG で有効にするかを決める)。
        if (LinuxInputMethod.TryEnable()) builder = builder.With(new X11PlatformOptions { EnableIme = true });
        return builder.StartWithClassicDesktopLifetime(args);
    }

    private static MainWindow SettingsWindow(StartScreen screen)
    {
        if (OperatingSystem.IsWindows())
        {
            WindowsCards.StartMeltype();
            WindowsCards.CloseWithMeltype();
        }
        return new MainWindow(screen);
    }

    /// <summary>
    /// 画面の既定のフォント。日本語のフォントにする: OS の既定のフォントに漢字が無いと、Avalonia は代わりに中国語の字形のフォントで漢字を描くことがある。
    /// Linux は入っているフォントが PC ごとに違うので、fontconfig に日本語のゴシックを聞く。
    /// </summary>
    private static string JapaneseFont()
    {
        if (OperatingSystem.IsWindows()) return "Yu Gothic UI";
        if (OperatingSystem.IsMacOS()) return "Hiragino Sans";
        try
        {
            using var match = Process.Start(new ProcessStartInfo("fc-match", ["--format=%{family[0]}", "sans-serif:lang=ja"]) { RedirectStandardOutput = true })!;
            var family = match.StandardOutput.ReadToEnd().Trim();
            match.WaitForExit();
            if (family.Length > 0) return family;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // fc-match が無い (fontconfig の道具が入っていない)
        }
        return "Noto Sans CJK JP";
    }
}

/// <summary>見た目は WinUI 3 の Fluent 2 (FluentAvalonia) に、Meltype の色と丸い角を重ねる (<see cref="MeltypeTheme"/>)。ライト / ダークは OS に合わせる。</summary>
/// <param name="window">最初の窓 (設定アプリか、インストールのウィザード) を作るもの。</param>
internal sealed class App(Func<Window> window) : Application
{
    public override void Initialize()
    {
        Name = "Meltype";
        // UseSystemFontOnWindows: 既定のフォントを Segoe UI にしない (Segoe UI に漢字が無い。JapaneseFont を参照)
        // PreferSystemTheme: Windows のハイコントラストを読み、FluentAvaloniaTheme.HighContrastTheme にする (Avalonia の既定はライト / ダークしか見ない)。
        // ワークアラウンド: FluentAvalonia 3.1.0 は、PreferSystemTheme・PreferUserAccentColor で Linux の OS の設定を gsettings で読み、gsettings が無いと起動時に例外を投げる (GUI の無い環境など)。
        // そのため PreferSystemTheme は Windows だけにし、Mac・Linux のライト / ダークは Avalonia の既定 (RequestedThemeVariant = Default) で OS に合わせる。アクセントの色は OS ではなく Meltype の水色にする
        Styles.Add(new FluentAvaloniaTheme { UseSystemFontOnWindows = false, CustomAccentColor = MeltypeTheme.Brand, PreferSystemTheme = OperatingSystem.IsWindows() });
        MeltypeTheme.Apply(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.MainWindow = window();
        base.OnFrameworkInitializationCompleted();
    }
}
