// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Text;
using Meltype.Config;

namespace Meltype.Notation;

/// <summary>
/// 設定の句読点。読み・変換・学習では設定によらず 、。 で持つ。
/// 当てるのは打った句読点の区間 (<see cref="SpanKind.Punctuation"/>) だけで、語の中の 、。 (モーニング娘。) は変えない。
/// </summary>
internal static class Punctuation
{
    /// <summary>文字列にする。</summary>
    public static string Write(ComposedText text, PunctuationStyle style)
    {
        var (comma, period) = Marks(style);
        var spans = text.Spans;
        // 区間が 1 つなら、つなぐ文字列を作らない
        if (spans.Count == 1) return Single(spans[0], comma, period);
        var written = new StringBuilder();
        for (var i = 0; i < spans.Count; i++) written.Append(Single(spans[i], comma, period));
        return written.ToString();
    }

    private static string Single(TextSpan span, char comma, char period) => span.Kind switch
    {
        SpanKind.Punctuation => span.Text.Replace('、', comma).Replace('。', period),
        SpanKind.Japanese or SpanKind.English or SpanKind.Protected => span.Text,
        SpanKind.Symbol => throw new InvalidOperationException("幅を決めていない記号を文字列にした (NotationRules.Show を通していない)"),
        _ => throw new InvalidOperationException($"区間の種類 {span.Kind} の書き方が無い"),
    };

    /// <summary>
    /// 読みのままの文字 text (打った 、。 を含む) を、<see cref="Write"/> と同じ設定の句読点にした文字。
    /// 打った句読点が区間のまま残る文字 (読みの 、。 と記号) だけに使う。打った句読点の無い文字は、そのまま返る (置き換えは文字列を作らない)。
    /// </summary>
    public static string Rewrite(string text, PunctuationStyle style)
    {
        var (comma, period) = Marks(style);
        return text.Replace('、', comma).Replace('。', period);
    }

    /// <summary>入力欄から読んだ文字の、設定の句読点を 、。 に戻す。</summary>
    public static string Read(string text, PunctuationStyle style)
    {
        var (comma, period) = Marks(style);
        return text.Replace(comma, '、').Replace(period, '。');
    }

    internal static (char Comma, char Period) Marks(PunctuationStyle style) => style switch
    {
        PunctuationStyle.Japanese => ('、', '。'),
        PunctuationStyle.FullWidthCommaPeriod => ('，', '．'),
        PunctuationStyle.FullWidthCommaKuten => ('，', '。'),
        PunctuationStyle.ToutenFullWidthPeriod => ('、', '．'),
        _ => throw new InvalidOperationException($"句読点の設定 {style} の文字が無い"),
    };
}
