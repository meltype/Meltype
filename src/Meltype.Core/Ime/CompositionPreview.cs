// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Frozen;
using System.Globalization;
using Meltype.Config;

namespace Meltype.Ime;

/// <summary>
/// 変換中の文字を、確定する前からアプリの入力欄にも入れておくか。キーを送って文字を入れるフロント (Meltype キーボード) が使う。
/// チャットのアプリは、入力欄の文字が変わったときに相手へ「入力中」を送る。変換ボックスにだけ出していると、確定するまで相手に何も伝わらない。
/// OS の IME として動くフロントは、変換中の文字をアプリに渡しているので使わない。
/// </summary>
public static class CompositionPreview
{
    /// <summary>
    /// 入力中を相手に見せるチャットのアプリ。ほかのアプリでは入れない: 補完の付いた入力欄 (アドレス欄・エディター) は、
    /// 入れた文字に続きを足すので、Backspace で消す数が合わなくなる。
    /// 名前が違っていても、今までどおり確定したときに入るだけ。
    /// </summary>
    private static readonly FrozenSet<string> ChatApps = new[]
    {
        "Discord.exe", "DiscordPTB.exe", "DiscordCanary.exe", "Vesktop.exe",
        "Signal.exe", "slack.exe", "ms-teams.exe", "Element.exe", "Messenger.exe",
        // WhatsApp.Root.exe は WebView2 版
        "WhatsApp.exe", "WhatsApp.Root.exe",
        "VRChat.exe",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>変換中の文字 composing のうち、入力欄に入れておく分 (先頭から)。入れないアプリなら空文字列。</summary>
    public static string For(Settings settings, ImeField field, string composing)
    {
        // 貼り付けで入れるアプリは、キーで送った文字を正しく受け取れない
        if (field.App is not { } app || !ChatApps.Contains(app) ||
            PastePolicy.ShouldPaste(settings, app, PastePolicy.IsQtWindowClass(field.WindowClass))) return "";
        var length = 0;
        var elements = StringInfo.GetTextElementEnumerator(composing);
        while (elements.MoveNext() && elements.GetTextElement() is [var c] && IsPlain(c)) length++;
        return composing[..length];
    }

    // Backspace 1 回で 1 文字が消える文字だけにする。絵文字・結合文字は、消える単位がアプリによって違う。
    // ASCII の記号は、アプリが打った時点で別のものに変える (:) や :smile: は絵文字、- と空白は箇条書き) か、候補の一覧を開く (@ # / :)
    private static bool IsPlain(char c) => char.IsAscii(c) ? char.IsAsciiLetterOrDigit(c) || c == ' ' : !char.IsControl(c);

    /// <summary>入力欄の shown を next にするために、末尾から消す文字の数と、続けて入れる文字。</summary>
    public static (int Backspaces, string Text) Change(string shown, string next)
    {
        var common = shown.AsSpan().CommonPrefixLength(next);
        return (shown.Length - common, next[common..]);
    }
}
