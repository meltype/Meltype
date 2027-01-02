// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Globalization;

namespace Meltype.Conversion.Utility;

/// <summary>
/// きょう に今日の日付を出す (issue #208)。
/// 2026年10月9日 / 2026年10月9日(金) / 10月9日(金) / 2026/10/09 / 2026/10/09(金) / 10/9(金) / 10/9(Fri) / 2026-10-09 / 2026.10.09 / 金曜日 / 20261009 / 261009 / 令和8年10月9日 …
/// 区切りの / と : は、Windows の地域の設定に左右されないように数字から組み立てる (DateTime の書式の / : は地域の区切りになる)。
/// 表記を選ぶ設定は持たない。組織ごとに違う表記も既定の候補に並べ、選んだ表記を Rankable の学習で先に出す。
/// </summary>
internal sealed class TodayConversion : IUtilityConversion
{
    public UtilityCandidates? Convert(UtilityInput input)
    {
        if (input.Reading != "きょう") return null;
        var now = input.Context.Now;
        var day = UtilityConversions.WeekDays[(int)now.DayOfWeek];
        var date = $"{now.Year}年{now.Month}月{now.Day}日";
        var monthDay = $"{now.Month}月{now.Day}日";
        var slashDate = $"{now.Year:D4}/{now.Month:D2}/{now.Day:D2}";
        // 英語の曜日は地域の設定によらず InvariantCulture の略称 (Tue) にする
        var englishDay = now.ToString("ddd", CultureInfo.InvariantCulture);
        return UtilityCandidates.Rankable("today", [("yyyy年M月d日", date), ("yyyy年M月d日(ddd)", $"{date}({day})"), ("M月d日", monthDay), ("M月d日(ddd)", $"{monthDay}({day})"),
            ("yyyy/MM/dd", slashDate), ("yyyy/MM/dd(ddd)", $"{slashDate}({day})"), ("M/d(ddd)", $"{now.Month}/{now.Day}({day})"),
            ("M/d(ddd) en", $"{now.Month}/{now.Day}({englishDay})"),
            ("yyyy-MM-dd", $"{now.Year:D4}-{now.Month:D2}-{now.Day:D2}"), ("yyyy.MM.dd", $"{now.Year:D4}.{now.Month:D2}.{now.Day:D2}"),
            ("dddd", $"{day}曜日"), ("yyyyMMdd", $"{now.Year:D4}{now.Month:D2}{now.Day:D2}"), ("yyMMdd", $"{now.Year % 100:D2}{now.Month:D2}{now.Day:D2}"),
            // 和暦は ICU の ja-JP (JapaneseCalendar の元号名) に頼らず、EraConversion の元号の表で出す。改元の年は年末の元号になる (LatestEraYear)
            ("gy年M月d日", $"{EraConversion.LatestEraYear(now.Year)}{now.Month}月{now.Day}日"),
            .. Rokuyo.Candidates(now)]);
    }
}
