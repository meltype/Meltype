// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Immutable;
using System.Globalization;
using Meltype.Libraries.Lexicon;

namespace Meltype.Conversion.Utility;

/// <summary>
/// 催しの名前 (こみけ・tgs) に、開催中か次の回の名前・初日までの日数・日程を出す。回の名前 (c110) には、その回の日程を出す。
/// 終わった回は、表で KEEP を付けた回 (c29) だけ、回の名前で日程を引ける。表から行が消える前の版を使い続けても、ほかの終わった日程は出ない。
/// 日程は同梱した dictionaries/special/events.txt。催しを足すときは、表に行を足すだけでよい。
/// </summary>
internal sealed class EventConversion : IUtilityConversion
{
    internal sealed record Edition(ImmutableArray<string> Keys, string Name, DateOnly Start, DateOnly End, bool Keep);

    private static readonly Lazy<ImmutableArray<Edition>> Bundled = new(() => Parse(DictionarySource.ReadEmbedded("events.txt")));

    /// <summary>events.txt (「読み・綴り&lt;Tab&gt;回の名前&lt;Tab&gt;初日&lt;Tab&gt;最終日[&lt;Tab&gt;KEEP]」の行) を読む。</summary>
    internal static ImmutableArray<Edition> Parse(string text) =>
    [
        .. DictionarySource.DataLines(text)
            .Select(line => line.Split('\t') is [var keys, var name, var start, var end, .. [] or ["KEEP"]] fields
                ? new Edition([.. keys.Split(' ')], name, Day(start), Day(end), Keep: fields.Length == 5)
                : throw new FormatException($"events.txt の行の形式が違います: {line}")),
    ];

    private static DateOnly Day(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    public UtilityCandidates? Convert(UtilityInput input)
    {
        var today = DateOnly.FromDateTime(input.Context.Now);
        if (input.Reading is { } reading && Candidates(reading, today, Bundled.Value) is { } named) return new(named, UtilityPlacement.AfterFirst);
        // 英数字の短い名前 (m3・c4) はほかの意味でも打つので、候補の後ろに足す
        return Candidates(input.Text.Raw.ToLowerInvariant(), today, Bundled.Value) is { } typed ? new(typed, UtilityPlacement.Append) : null;
    }

    /// <summary>typed (読みか、小文字にした綴り) が指す回の候補。どの回も指さないか、終わった回 (KEEP を除く) か、催しの次の回が表に無ければ null。</summary>
    internal static List<string>? Candidates(string typed, DateOnly today, ImmutableArray<Edition> editions)
    {
        if (editions.FirstOrDefault(e => (e.Keep || today <= e.End) && e.Name.Equals(typed, StringComparison.OrdinalIgnoreCase)) is { } exact)
            return [.. Countdown(exact, today), Dates(exact)];
        return editions.Where(e => today <= e.End && e.Keys.Contains(typed)).MinBy(e => e.Start) is { } next
            ? [next.Name, .. Countdown(next, today), Dates(next)]
            : null;
    }

    private static IEnumerable<string> Countdown(Edition edition, DateOnly today) =>
        today < edition.Start ? [$"{edition.Name}まであと{edition.Start.DayNumber - today.DayNumber}日"] : [];

    private static string Dates(Edition edition)
    {
        var (start, end) = (edition.Start, edition.End);
        var first = $"{start.Year}年{MonthDay(start)}";
        return start == end ? first : $"{first}～{(start.Year == end.Year ? "" : $"{end.Year}年")}{MonthDay(end)}";
    }

    private static string MonthDay(DateOnly date) =>
        $"{date.Month}月{date.Day}日({UtilityConversions.WeekDays[(int)date.DayOfWeek]})";
}
