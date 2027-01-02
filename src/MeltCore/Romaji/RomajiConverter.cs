// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
using System.Text;

namespace MeltCore.Romaji;

/// <summary>One converted unit: raw keys [RawStart, RawEnd) produced <see cref="Text"/>.
/// <see cref="IsKana"/> is false when the keys could not be read as romaji and are kept as typed.</summary>
public readonly record struct RomajiUnit(int RawStart, int RawEnd, string Text, bool IsKana);

public sealed class RomajiResult
{
    public required IReadOnlyList<RomajiUnit> Units { get; init; }
    /// <summary>Keys that are still waiting for more input (the "k" of "kyouk").</summary>
    public required string Pending { get; init; }

    public string Kana
    {
        get
        {
            var sb = new StringBuilder();
            foreach (var u in Units) sb.Append(u.Text);
            return sb.ToString();
        }
    }
}

/// <summary>Converts typed keys to kana with a <see cref="RomajiTable"/>, remembering which keys made which kana.</summary>
public sealed class RomajiConverter
{
    private readonly RomajiTable _table;

    public RomajiConverter(RomajiTable table) => _table = table;

    public RomajiTable Table => _table;

    /// <summary>Converts <paramref name="raw"/>. With <paramref name="flush"/>, pending keys that form a full rule
    /// (and a final "n") are converted too, as when the text is committed.</summary>
    /// <param name="loneNs">Keys n that are ん, whatever follows them.</param>
    public RomajiResult Convert(ReadOnlySpan<char> raw, bool flush = false, params ReadOnlySpan<int> loneNs)
    {
        var units = new List<RomajiUnit>();
        var lower = raw.ToString().ToLowerInvariant();
        int at = 0;
        for (; (loneNs.Contains(at) ? new RomajiUnit(at, at + 1, "ん", true) : UnitAt(lower, at)) is { } unit; at = unit.RawEnd)
            units.Add(unit.IsKana ? unit : unit with { Text = raw.Slice(at, 1).ToString() });
        while (flush && at < lower.Length)
        {
            var next = FlushUnit(lower.AsSpan(at), at);
            units.Add(next.IsKana ? next : next with { Text = raw.Slice(at, 1).ToString() });
            at = next.RawEnd;
        }
        return new RomajiResult { Units = units, Pending = raw[at..].ToString() };
    }

    /// <summary>The unit that begins at <paramref name="start"/>, or null when there are no keys or more of them could still
    /// change it.</summary>
    /// <param name="lower">Small letters.</param>
    public RomajiUnit? UnitAt(ReadOnlySpan<char> lower, int start) => _table.MatchUnit(lower, start);

    private RomajiUnit FlushUnit(ReadOnlySpan<char> rest, int start)
    {
        if (_table.TryGet(rest, out var rule) && rule.Remain.Length == 0) return RomajiTable.ToUnit(start, rule);
        if (rest is "n") return new RomajiUnit(start, start + 1, "ん", true);
        for (int len = rest.Length - 1; len > 0; len--)
            if (_table.TryGet(rest[..len], out rule)) return RomajiTable.ToUnit(start, rule);
        return new RomajiUnit(start, start + 1, "", false);
    }

    /// <summary>True when the whole of <paramref name="raw"/> reads as romaji.</summary>
    public bool IsRomaji(ReadOnlySpan<char> raw) => Convert(raw, flush: true).Units.All(u => u.IsKana);

    /// <summary>Converts all of it. Keys that are not romaji stay as typed.</summary>
    public string ToKana(ReadOnlySpan<char> raw)
    {
        Span<char> buffer = raw.Length <= 128 ? stackalloc char[256] : new char[raw.Length];
        int length = ToKana(raw, buffer);
        if (length > buffer.Length)
        {
            buffer = new char[length];
            ToKana(raw, buffer);
        }
        return new string(buffer[..length]);
    }

    /// <summary>Returns the required length even when the destination is too short.</summary>
    internal int ToKana(ReadOnlySpan<char> raw, Span<char> destination)
    {
        Span<char> lower = raw.Length <= 256 ? stackalloc char[raw.Length] : new char[raw.Length];
        raw.ToLowerInvariant(lower);
        int written = 0;
        bool flushing = false;
        for (int at = 0; at < raw.Length;)
        {
            // Once a prefix is pending, flush the entire remainder by longest complete rule.
            var matched = flushing ? null : _table.MatchUnit(lower, at, keepRaw: false);
            flushing = matched is null;
            var unit = matched ?? FlushUnit(lower[at..], at);
            var text = unit.IsKana ? unit.Text.AsSpan() : raw.Slice(at, 1);
            if (text.Length <= destination.Length - written) text.CopyTo(destination[written..]);
            written = checked(written + text.Length);
            at = unit.RawEnd;
        }
        return written;
    }
}
