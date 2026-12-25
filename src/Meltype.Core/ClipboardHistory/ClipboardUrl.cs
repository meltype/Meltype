// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Text;

namespace Meltype.ClipboardHistory;

internal static class ClipboardUrl
{
    public static bool IsNetworkUrl(string value) =>
        // Uri は本文中の空白や改行もエスケープして受理する。コピー全体が URL のときだけ扱う。
        // IsWellFormedOriginalString は、実際の URL によくある ?x[]=1 や ?q=a|b を拒否するので使わない。
        HasNetworkScheme(value) && !value.Any(char.IsWhiteSpace) && Uri.TryCreate(value, UriKind.Absolute, out _);

    public static bool HasNetworkScheme(string value) =>
        value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || value.StartsWith("http://", StringComparison.OrdinalIgnoreCase);

    public static string StripParameters(string value)
    {
        var url = value.Trim();
        int index = url.AsSpan().IndexOfAny('?', '#');
        // 「/12の対応は#34」のように URL の直後へ続く本文は、日本語をそのまま含む URL と区別できない。
        // 本文を失わないように、ASCII 以外の文字があれば何も消さない。
        return index >= 0 && Ascii.IsValid(value) && IsNetworkUrl(url) ? url[..index] : value;
    }
}
