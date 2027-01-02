// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;
using Meltype.Libraries.Lexicon;

namespace Meltype.Conversion.Utility;

/// <summary>
/// 毎年の祝日・年中行事・二十四節気・記念日の名前に、次の日までの日数を出す (くりすます → クリスマスまであと14日)。
/// 行事は dictionaries/special/annual-events.txt。足すときは、表に行を足すだけでよい。
/// 節気の名前は普段の語と同じ読みが多い (たいせつ: 大雪・大切、とうじ: 冬至・当時) ので、変換の候補の後ろに足す。
/// </summary>
internal sealed class AnnualEventConversion : IUtilityConversion
{
    /// <summary>Starts は、その年に始まる日付 (1 年に何度もある行事は複数。日付を決められない年は空)。</summary>
    internal sealed record AnnualEvent(ImmutableArray<string> Keys, string Name, Func<int, IEnumerable<DateOnly>> Starts, int Days, bool Solemn);

    private static readonly Lazy<ImmutableArray<AnnualEvent>> Bundled = new(() => Parse(DictionarySource.ReadEmbedded("annual-events.txt")));

    /// <summary>太陽の黄経 (度) → 日付。solar-terms.generated.txt (「黄経&lt;Tab&gt;日付 日付 …」の行)。</summary>
    private static readonly Lazy<FrozenDictionary<int, ImmutableArray<DateOnly>>> SolarTerms = new(() =>
        DictionarySource.DataLines(DictionarySource.ReadEmbedded("solar-terms.generated.txt"))
            .Select(line => line.Split('\t'))
            .ToFrozenDictionary(fields => Int(fields[0]),
                fields => fields[1].Split(' ').Select(d => DateOnly.ParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture)).ToImmutableArray()));

    public UtilityCandidates? Convert(UtilityInput input)
    {
        var typed = input.Reading ?? input.Text.Raw.ToLowerInvariant();
        var candidates = Candidates(typed, DateOnly.FromDateTime(input.Context.Now), Bundled.Value);
        return candidates.Count > 0 ? UtilityCandidates.Rankable("annual-event", candidates) : null;
    }

    /// <summary>typed (読みか、小文字にした綴り) が指す行事の、名前と候補。近い順。</summary>
    internal static List<(string Name, string Text)> Candidates(string typed, DateOnly today, ImmutableArray<AnnualEvent> events) =>
    [
        .. events.Where(e => e.Keys.Contains(typed))
            .SelectMany(e => Next(e, today) is { } start ? [(Event: e, Start: start)] : Array.Empty<(AnnualEvent Event, DateOnly Start)>())
            .OrderBy(next => next.Start)
            .Select(next => (next.Event.Name, Text(next.Event, next.Start, today))),
    ];

    /// <summary>today に続いているか、次に来る回の初日。</summary>
    private static DateOnly? Next(AnnualEvent annual, DateOnly today) =>
        new[] { today.Year, today.Year + 1 }.SelectMany(annual.Starts)
            .Where(start => today <= start.AddDays(annual.Days - 1))
            .Order().Select(start => (DateOnly?)start).FirstOrDefault();

    private static string Text(AnnualEvent annual, DateOnly start, DateOnly today)
    {
        if (today < start) return $"{annual.Name}まであと{start.DayNumber - today.DayNumber}日";
        if (annual.Days == 1) return $"今日は{annual.Name}{(annual.Solemn ? "" : "！")}";
        var last = start.AddDays(annual.Days - 1);
        return $"{annual.Name}は{last.Month}月{last.Day}日まで";
    }

    /// <summary>annual-events.txt を読む。形式はファイルの先頭のコメントにある。</summary>
    internal static ImmutableArray<AnnualEvent> Parse(string text) =>
    [
        .. DictionarySource.DataLines(text).Select(line =>
        {
            var fields = line.Split('\t');
            var days = fields.Skip(3).FirstOrDefault(f => f.StartsWith("DAYS ", StringComparison.Ordinal));
            return new AnnualEvent([.. fields[0].Split(' ')], fields[1], Rule(fields[2].Split(' ')), days is null ? 1 : Int(days[5..]), fields.Contains("SOLEMN"));
        }),
    ];

    private static Func<int, IEnumerable<DateOnly>> Rule(string[] rule) => rule switch
    {
        [.. var shifted, ['+' or '-', ..] and var days] => Shift(Rule(shifted), Int(days)),
        ["date", var month, var day] => Once(year => new DateOnly(year, Int(month), Int(day))),
        ["weekday", var month, var day, var nth] => Once(year => Weekday(year, Int(month), Enum.Parse<DayOfWeek>(day), Int(nth))),
        ["day-of-year", var day] => Once(year => new DateOnly(year, 1, 1).AddDays(Int(day) - 1)),
        ["easter"] => Once(Easter),
        ["sun", var longitude] => year => Sun(Int(longitude), year),
        ["lunar", var month, var day] => year => DaysOf(year).Where(date => Lunar.For(date.ToDateTime(default)) is { Leap: false } lunar && (lunar.Month, lunar.Day) == (Int(month), Int(day))),
        // 夏の土用は、黄経 117 度の日から立秋 (135 度) の前日まで
        ["doyo-no-ushi"] => year => DaysOf(year).Where(date => Branch(date) == 1 && Sun(117, year).Any(first => first <= date) && Sun(135, year).Any(autumn => date < autumn)),
        ["tori-no-ichi"] => year => DaysOf(year).Where(date => date.Month == 11 && Branch(date) == 9),
        _ => throw new FormatException($"annual-events.txt の日付の決まりが違います: {string.Join(' ', rule)}"),
    };

    private static Func<int, IEnumerable<DateOnly>> Shift(Func<int, IEnumerable<DateOnly>> starts, int days) => year => starts(year).Select(date => date.AddDays(days));

    private static Func<int, IEnumerable<DateOnly>> Once(Func<int, DateOnly> date) => year => [date(year)];

    private static IEnumerable<DateOnly> DaysOf(int year) =>
        Enumerable.Range(0, DateTime.IsLeapYear(year) ? 366 : 365).Select(new DateOnly(year, 1, 1).AddDays);

    private static IEnumerable<DateOnly> Sun(int longitude, int year) => SolarTerms.Value[longitude].Where(date => date.Year == year);

    /// <summary>日の十二支 (子が 0、丑が 1 … 酉が 9)。12 日で一巡りする。3 は、西暦 1 年 1 月 1 日 (DayNumber 0) が卯の日であること。</summary>
    private static int Branch(DateOnly date) => (date.DayNumber + 3) % 12;

    private static DateOnly Weekday(int year, int month, DayOfWeek day, int nth)
    {
        var first = new DateOnly(year, month, 1);
        return first.AddDays((day - first.DayOfWeek + 7) % 7 + (nth - 1) * 7);
    }

    /// <summary>グレゴリオ暦の復活祭 (Meeus/Jones/Butcher の算法)。</summary>
    private static DateOnly Easter(int year)
    {
        int a = year % 19, b = year / 100, c = year % 100;
        var h = (19 * a + b - b / 4 - (b - (b + 8) / 25 + 1) / 3 + 15) % 30;
        var l = (32 + 2 * (b % 4) + 2 * (c / 4) - h - c % 4) % 7;
        var n = h + l - 7 * ((a + 11 * h + 22 * l) / 451) + 114;
        return new DateOnly(year, n / 31, n % 31 + 1);
    }

    private static int Int(string digits) => int.Parse(digits, CultureInfo.InvariantCulture);
}
