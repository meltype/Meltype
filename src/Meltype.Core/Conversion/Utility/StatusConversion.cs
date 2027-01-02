// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Globalization;
using Meltype.Conversion.Utility.SystemStatus;

namespace Meltype.Conversion.Utility;

/// <summary>
/// すてーたす (ー を母音で打った すてえたす も)・英字の status に、今の CPU とメモリの使用率 (CPU 23%・メモリ 8.1/16 GB (51%)) を出す。
/// 測り終わるまで (<see cref="SystemStatusSource"/>) は出さず、測り終わったら開いている候補に足す。読めない項目は出さない。
/// </summary>
internal sealed class StatusConversion : IUtilityConversion
{
    public UtilityCandidates? Convert(UtilityInput input) =>
        input.Reading is "すてーたす" or "すてえたす" || input.Text.Raw.Equals("status", StringComparison.OrdinalIgnoreCase)
            ? new(Candidates(input.Context.Sources.SystemUsage()), UtilityPlacement.Append) : null;

    internal static string[] Candidates(SystemUsage? usage)
    {
        List<string> items = [];
        if (usage?.CpuPercent is { } cpu) items.Add(string.Create(CultureInfo.InvariantCulture, $"CPU {cpu}%"));
        if (usage?.Memory is { } memory)
            items.Add(string.Create(CultureInfo.InvariantCulture, $"メモリ {Gigabytes(memory.Used)}/{Gigabytes(memory.Total)} GB ({Math.Round(memory.Used * 100.0 / memory.Total)}%)"));
        return items.Count == 0 ? [] : [string.Join("・", items)];
    }

    // タスクマネージャーと同じく 1024³ バイトを 1 GB と数える。搭載量も丸めない (16 GB の PC でも、OS が使える量は 15.9 GB のことがある)
    private static string Gigabytes(ulong bytes) => (bytes / (double)(1UL << 30)).ToString("0.#", CultureInfo.InvariantCulture);
}
