// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Net.Sockets;
using Tmds.DBus.Protocol;

namespace Meltype.SettingsApp;

/// <summary>
/// Avalonia の X11 バックエンドは、IME の環境変数がどれも設定されていないと、fcitx5 や IBus が動いていても
/// 入力メソッドに接続しない (AvaloniaUI/Avalonia#23407)。Wayland セッションでは X11 の im-config が
/// その環境変数を設定しないので、XWayland で動く設定アプリは日本語を入力できない。
/// Avalonia を起動する前に、セッションの DBus で動いている IME を調べ、対応する値を AVALONIA_IM_MODULE に設定する。
/// ワークアラウンド: Avalonia が環境変数の無い環境でも IME を自動で選ぶようになったら削除する。
/// </summary>
internal static class LinuxInputMethod
{
    // Avalonia が接続先を決めるのに読む環境変数。どれかが設定されていれば、利用者の設定を変えない。
    private static readonly string[] EnvironmentVariables =
        ["AVALONIA_IM_MODULE", "GTK_IM_MODULE", "QT_IM_MODULE", "XMODIFIERS"];

    // AVALONIA_IM_MODULE に書く値と、その IME がセッションの DBus に持つ名前 (Avalonia の X11DBusImeHelper と同じ)。
    private static readonly (string Module, string[] BusNames)[] InputMethods =
    [
        ("fcitx", ["org.freedesktop.portal.Fcitx", "org.fcitx.Fcitx"]),
        ("ibus", ["org.freedesktop.portal.IBus"]),
    ];

    /// <summary>IME を見つけて AVALONIA_IM_MODULE を設定したら true。</summary>
    public static bool TryEnable()
    {
        if (!OperatingSystem.IsLinux()) return false;
        // X11 バックエンドは Wayland セッションでは XWayland (DISPLAY) で動く。
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))
            || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) return false;
        if (EnvironmentVariables.Any(v => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(v)))) return false;
        if (FindInputMethod() is not { } module) return false;
        Environment.SetEnvironmentVariable("AVALONIA_IM_MODULE", module);
        return true;
    }

    private static string? FindInputMethod()
    {
        try
        {
            if (DBusAddress.Session is not { } address) return null;
            using var connection = new DBusConnection(new DBusConnectionOptions(address) { AutoConnect = false });
            connection.ConnectAsync().AsTask().GetAwaiter().GetResult();
            foreach (var (module, names) in InputMethods)
                foreach (var name in names)
                    if (NameHasOwner(connection, name)) return module;
        }
        catch (Exception e) when (e is IOException or SocketException or DBusExceptionBase or ArgumentException or InvalidOperationException)
        {
            // DBus が使えない環境でも設定アプリは起動させる (IME に接続できないだけで、今までと同じ動作になる)。
        }
        return null;
    }

    private static bool NameHasOwner(DBusConnection connection, string name)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "NameHasOwner", "s", MessageFlags.None);
        writer.WriteString(name);
        return connection.CallMethodAsync(writer.CreateMessage(), static (Message message, object? _) => message.GetBodyReader().ReadBool(), null)
            .GetAwaiter().GetResult();
    }
}
