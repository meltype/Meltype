// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Globalization;

namespace Meltype.Conversion.Utility;

/// <summary>旧暦の月日。閏月は、直前の月と同じ月番号で Leap が true になる。</summary>
internal readonly record struct Lunar(int Month, int Day, bool Leap)
{
    /// <summary>date の旧暦の月日。換算できる範囲の外なら null。</summary>
    internal static Lunar? For(DateTime date)
    {
        var calendar = new JapaneseLunisolarCalendar();
        if (date < calendar.MinSupportedDateTime || date > calendar.MaxSupportedDateTime) return null;
        // 改元直後の旧暦の年と元号が食い違う日 (1989/1/8 など) も、旧暦の年初なら同じ元号で閏月を調べられる。
        var first = date.AddDays(1 - calendar.GetDayOfYear(date));
        var leap = calendar.GetLeapMonth(calendar.GetYear(first), calendar.GetEra(first));
        var month = calendar.GetMonth(date);
        // GetMonth は閏月も 1 か月と数える
        return new(leap != 0 && month >= leap ? month - 1 : month, calendar.GetDayOfMonth(date), leap != 0 && month == leap);
    }
}
