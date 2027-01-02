// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

namespace Meltype.Conversion.Utility;

/// <summary>旧暦の月と日の和を 6 で割った余りで六曜を求める。旧暦の元日は先勝。</summary>
internal static class Rokuyo
{
    internal static (string Format, string Text)[] Candidates(DateTime date) =>
        For(date) is { } rokuyo ? [("yyyy年M月d日(六曜)", $"{date.Year}年{date.Month}月{date.Day}日({rokuyo})")] : [];

    /// <summary>六曜では、閏月は直前の月と同じ月番号で数える。</summary>
    internal static string? For(DateTime date) => Lunar.For(date) is not { } lunar ? null : ((lunar.Month + lunar.Day) % 6) switch
    {
        0 => "大安",
        1 => "赤口",
        2 => "先勝",
        3 => "友引",
        4 => "先負",
        _ => "仏滅",
    };
}
