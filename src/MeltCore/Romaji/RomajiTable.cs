// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
using System.Collections.Frozen;
using System.Runtime.CompilerServices;

namespace MeltCore.Romaji;

/// <summary>One rule of a romaji table: typed <see cref="Input"/> becomes <see cref="Output"/>,
/// and <see cref="Remain"/> is kept as the start of the next unit (kk → っ + k).</summary>
public readonly record struct RomajiRule(string Input, string Output, string Remain);

/// <summary>A romaji table with prefix lookups. It does not change once it is made.</summary>
public sealed class RomajiTable
{
    private const int AsciiSize = 128;

    // the tables are asked for parts of the typed keys
    private readonly FrozenDictionary<string, RomajiRule>.AlternateLookup<ReadOnlySpan<char>> _rules;
    /// <summary>The first keys of longer rules, and the characters that their kana can begin with.</summary>
    private readonly FrozenDictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> _prefixes;

    private readonly byte[] _charToAlpha = [];
    private readonly int _alphaSize;
    private readonly short[] _next = [];
    private readonly short[] _ruleIndex = [];
    private readonly string?[] _beginnings = [];
    private readonly RomajiRule[] _ruleList = [];

    private RomajiTable(Dictionary<string, RomajiRule> rules)
    {
        MaxInputLength = rules.Keys.Max(input => input.Length);
        Span<byte> alphabet = stackalloc byte[AsciiSize];
        alphabet.Fill(byte.MaxValue);
        foreach (var key in rules.Keys)
        {
            foreach (char c in key)
            {
                if (c >= AsciiSize || rules.Count >= short.MaxValue)
                {
                    BuildFallback(rules, out _rules, out _prefixes);
                    return;
                }
                if (alphabet[c] == byte.MaxValue) alphabet[c] = (byte)_alphaSize++;
            }
        }

        // Count shared states before allocating the dense table. Zero denotes a missing edge.
        var edges = new Dictionary<(short State, byte Letter), short>(rules.Count);
        var beginnings = new List<string?> { null };
        var indices = new List<short> { -1 };
        RomajiRule[] ruleList = [.. rules.Values];
        for (int i = 0; i < ruleList.Length; i++)
        {
            var rule = ruleList[i];
            short state = 0;
            foreach (char c in rule.Input)
            {
                if (state != 0)
                {
                    char kana = rule.Output[0];
                    string previous = beginnings[state] ?? "";
                    if (!previous.Contains(kana)) beginnings[state] = previous + kana;
                }
                var edge = (state, alphabet[c]);
                if (!edges.TryGetValue(edge, out state))
                {
                    if (indices.Count == short.MaxValue)
                    {
                        BuildFallback(rules, out _rules, out _prefixes);
                        return;
                    }
                    state = (short)indices.Count;
                    edges.Add(edge, state);
                    indices.Add(-1);
                    beginnings.Add(null);
                }
            }
            indices[state] = (short)i;
        }

        // Number prefixes first so leaves need no transition row.
        var ids = new short[indices.Count];
        int prefixCount = 1;
        for (int i = 1; i < ids.Length; i++)
            if (beginnings[i] is not null) ids[i] = (short)prefixCount++;
        _beginnings = new string?[prefixCount];
        _ruleIndex = new short[indices.Count];
        int leaf = prefixCount;
        for (int i = 0; i < ids.Length; i++)
        {
            if (i > 0 && ids[i] == 0) ids[i] = (short)leaf++;
            else _beginnings[ids[i]] = beginnings[i];
            _ruleIndex[ids[i]] = indices[i];
        }
        _ruleList = ruleList;
        _charToAlpha = alphabet.ToArray();
        _next = new short[prefixCount * _alphaSize];
        foreach (var (edge, child) in edges) _next[ids[edge.State] * _alphaSize + edge.Letter] = ids[child];
    }

    private static void BuildFallback(Dictionary<string, RomajiRule> rules,
        out FrozenDictionary<string, RomajiRule>.AlternateLookup<ReadOnlySpan<char>> lookup,
        out FrozenDictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> prefixes)
    {
        lookup = rules.ToFrozenDictionary(StringComparer.Ordinal).GetAlternateLookup<ReadOnlySpan<char>>();
        prefixes = rules.Values.SelectMany(rule => Enumerable.Range(1, rule.Input.Length - 1)
                .Select(length => (Keys: rule.Input[..length], Kana: rule.Output[0])))
            .ToLookup(p => p.Keys, p => p.Kana)
            .ToFrozenDictionary(p => p.Key, p => string.Concat(p.Distinct()), StringComparer.Ordinal)
            .GetAlternateLookup<ReadOnlySpan<char>>();
    }

    public int MaxInputLength { get; }

    internal bool HasDenseDfa => _next.Length != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int StepPrefix(int state, char c)
    {
        if ((uint)state >= (uint)_beginnings.Length) return -1;
        int next = Step(state, c);
        return next == 0 ? -1 : next;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsPrefixState(int state) => state > 0 && state < _beginnings.Length;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryGetCompleteState(int state) => (uint)state < (uint)_ruleIndex.Length && _ruleIndex[state] is >= 0 and var idx && _ruleList[idx].Remain.Length == 0;

    public bool TryGet(ReadOnlySpan<char> input, out RomajiRule rule)
    {
        if (_next.Length == 0) return _rules.TryGetValue(input, out rule);
        int state = Walk(input);
        int index = state < 0 ? -1 : _ruleIndex[state];
        rule = index < 0 ? default : _ruleList[index];
        return index >= 0;
    }

    /// <summary>True when some longer rule starts with <paramref name="input"/>.</summary>
    public bool IsPrefix(ReadOnlySpan<char> input)
    {
        if (_next.Length == 0) return _prefixes.ContainsKey(input);
        return IsPrefixState(Walk(input));
    }

    /// <summary>The characters that the kana can begin with whose first keys are <paramref name="input"/>.</summary>
    public string Beginnings(ReadOnlySpan<char> input)
    {
        if (_next.Length == 0) return _prefixes.TryGetValue(input, out var kana) ? kana : "";
        int state = Walk(input);
        return state > 0 && state < _beginnings.Length ? _beginnings[state]! : "";
    }

    public bool Contains(ReadOnlySpan<char> input)
    {
        if (_next.Length == 0) return _rules.ContainsKey(input);
        int state = Walk(input);
        return state >= 0 && _ruleIndex[state] >= 0;
    }

    /// <summary>Returns null while a longer rule can still complete.</summary>
    internal RomajiUnit? MatchUnit(ReadOnlySpan<char> lower, int start, bool keepRaw = true)
    {
        if (_next.Length == 0) return MatchUnitFallback(lower, start, keepRaw);
        int state = 0, longestIdx = -1;
        for (int end = start; end < lower.Length; end++)
        {
            state = Step(state, lower[end]);
            if (state == 0) return FinishUnit(lower, start, longestIdx, keepRaw);
            int idx = _ruleIndex[state];
            if (idx >= 0) longestIdx = idx;
            if (state >= _beginnings.Length) return FinishUnit(lower, start, longestIdx, keepRaw);
        }
        return null;
    }

    private int Step(int state, char c)
    {
        if (c >= AsciiSize) return 0;
        byte letter = _charToAlpha[c];
        return letter == byte.MaxValue ? 0 : _next[state * _alphaSize + letter];
    }

    private int Walk(ReadOnlySpan<char> input)
    {
        int state = 0;
        foreach (char c in input)
        {
            if (state >= _beginnings.Length) return -1;
            state = Step(state, c);
            if (state == 0) return -1;
        }
        return state;
    }

    private RomajiUnit FinishUnit(ReadOnlySpan<char> lower, int start, int longestIdx, bool keepRaw) =>
        longestIdx >= 0
            ? ToUnit(start, _ruleList[longestIdx])
            : new RomajiUnit(start, start + 1, keepRaw ? lower.Slice(start, 1).ToString() : "", false);

    private RomajiUnit? MatchUnitFallback(ReadOnlySpan<char> lower, int start, bool keepRaw)
    {
        RomajiRule? longest = null;
        for (int end = start + 1; end <= lower.Length; end++)
        {
            var typed = lower[start..end];
            if (_rules.TryGetValue(typed, out var rule)) longest = rule;
            if (_prefixes.ContainsKey(typed)) continue;
            return longest is { } r ? ToUnit(start, r) : new RomajiUnit(start, start + 1, keepRaw ? lower.Slice(start, 1).ToString() : "", false);
        }
        return null;
    }

    // the keys that remain are the first of the next unit
    internal static RomajiUnit ToUnit(int start, RomajiRule rule) =>
        new(start, start + rule.Input.Length - rule.Remain.Length, rule.Output, true);

    /// <summary>The spellings of Microsoft IME.</summary>
    /// <param name="own">Spellings of the user, which win over the standard ones.</param>
    public static RomajiTable CreateStandard(IEnumerable<(string Input, string Output)>? own = null)
    {
        var rules = new Dictionary<string, RomajiRule>(StringComparer.Ordinal);
        AddStandard(rules);
        foreach (var (input, output) in own ?? []) if (input.Length > 0 && output.Length > 0) rules[input.ToLowerInvariant()] = new RomajiRule(input.ToLowerInvariant(), output, "");
        return new RomajiTable(rules);
    }

    private static void AddStandard(Dictionary<string, RomajiRule> rules)
    {
        void Add(string input, string output, string remain = "") => rules[input] = new RomajiRule(input, output, remain);

        void Row(string consonant, string kana)
        {
            // kana: five entries separated by ',' for a, i, u, e, o; "-" means no rule
            var parts = kana.Split(',');
            const string vowels = "aiueo";
            for (int i = 0; i < 5; i++)
                if (parts[i] != "-") Add(consonant + vowels[i], parts[i]);
        }

        Row("", "あ,い,う,え,お");
        Row("k", "か,き,く,け,こ");
        Row("s", "さ,し,す,せ,そ");
        Row("t", "た,ち,つ,て,と");
        Row("n", "な,に,ぬ,ね,の");
        Row("h", "は,ひ,ふ,へ,ほ");
        Row("m", "ま,み,む,め,も");
        Row("y", "や,い,ゆ,いぇ,よ");
        Row("r", "ら,り,る,れ,ろ");
        Row("w", "わ,うぃ,う,うぇ,を");
        Row("g", "が,ぎ,ぐ,げ,ご");
        Row("z", "ざ,じ,ず,ぜ,ぞ");
        Row("d", "だ,ぢ,づ,で,ど");
        Row("b", "ば,び,ぶ,べ,ぼ");
        Row("p", "ぱ,ぴ,ぷ,ぺ,ぽ");
        Row("c", "か,し,く,せ,こ");
        Row("q", "くぁ,くぃ,く,くぇ,くぉ");
        Row("f", "ふぁ,ふぃ,ふ,ふぇ,ふぉ");
        Row("v", "ゔぁ,ゔぃ,ゔ,ゔぇ,ゔぉ");
        Row("j", "じゃ,じ,じゅ,じぇ,じょ");
        Row("l", "ぁ,ぃ,ぅ,ぇ,ぉ");
        Row("x", "ぁ,ぃ,ぅ,ぇ,ぉ");
        Row("ky", "きゃ,きぃ,きゅ,きぇ,きょ");
        Row("sy", "しゃ,しぃ,しゅ,しぇ,しょ");
        Row("sh", "しゃ,し,しゅ,しぇ,しょ");
        Row("ty", "ちゃ,ちぃ,ちゅ,ちぇ,ちょ");
        Row("ch", "ちゃ,ち,ちゅ,ちぇ,ちょ");
        Row("cy", "ちゃ,ちぃ,ちゅ,ちぇ,ちょ");
        Row("ny", "にゃ,にぃ,にゅ,にぇ,にょ");
        Row("hy", "ひゃ,ひぃ,ひゅ,ひぇ,ひょ");
        Row("my", "みゃ,みぃ,みゅ,みぇ,みょ");
        Row("ry", "りゃ,りぃ,りゅ,りぇ,りょ");
        Row("gy", "ぎゃ,ぎぃ,ぎゅ,ぎぇ,ぎょ");
        Row("zy", "じゃ,じぃ,じゅ,じぇ,じょ");
        Row("jy", "じゃ,じぃ,じゅ,じぇ,じょ");
        Row("dy", "ぢゃ,ぢぃ,ぢゅ,ぢぇ,ぢょ");
        Row("by", "びゃ,びぃ,びゅ,びぇ,びょ");
        Row("py", "ぴゃ,ぴぃ,ぴゅ,ぴぇ,ぴょ");
        Row("fy", "ふゃ,ふぃ,ふゅ,ふぇ,ふょ");
        Row("vy", "ゔゃ,ゔぃ,ゔゅ,ゔぇ,ゔょ");
        Row("qy", "くゃ,くぃ,くゅ,くぇ,くょ");
        Row("ts", "つぁ,つぃ,つ,つぇ,つぉ");
        Row("th", "てゃ,てぃ,てゅ,てぇ,てょ");
        Row("dh", "でゃ,でぃ,でゅ,でぇ,でょ");
        Row("wh", "うぁ,うぃ,う,うぇ,うぉ");
        Row("tw", "とぁ,とぃ,とぅ,とぇ,とぉ");
        Row("dw", "どぁ,どぃ,どぅ,どぇ,どぉ");
        Row("kw", "くぁ,くぃ,くぅ,くぇ,くぉ");
        Row("qw", "くぁ,くぃ,くぅ,くぇ,くぉ");
        Row("gw", "ぐぁ,ぐぃ,ぐぅ,ぐぇ,ぐぉ");
        Row("sw", "すぁ,すぃ,すぅ,すぇ,すぉ");
        Row("zw", "ずぁ,ずぃ,ずぅ,ずぇ,ずぉ");
        Row("hw", "ふぁ,ふぃ,-,ふぇ,ふぉ");
        Row("fw", "ふぁ,ふぃ,ふぅ,ふぇ,ふぉ");
        Row("xy", "ゃ,ぃ,ゅ,ぇ,ょ");
        Row("ly", "ゃ,ぃ,ゅ,ぇ,ょ");
        Add("ye", "いぇ");
        Add("wyi", "ゐ");
        Add("wye", "ゑ");
        Add("xtu", "っ");
        Add("ltu", "っ");
        Add("xtsu", "っ");
        Add("ltsu", "っ");
        Add("xwa", "ゎ");
        Add("lwa", "ゎ");
        Add("xka", "ヵ");
        Add("lka", "ヵ");
        Add("xke", "ヶ");
        Add("lke", "ヶ");
        Add("tsu", "つ");
        Add("shi", "し");
        Add("chi", "ち");
        Add("nn", "ん");
        Add("n'", "ん");
        Add("xn", "ん");
        Add("-", "ー");
        Add("~", "〜");
        // z + key symbols (Microsoft IME compatible) and z> for the full width period
        Add("z/", "・");
        Add("z.", "…");
        Add("z,", "‥");
        Add("zh", "←");
        Add("zj", "↓");
        Add("zk", "↑");
        Add("zl", "→");
        Add("z-", "〜");
        Add("z[", "『");
        Add("z]", "』");
        Add("z>", "．");
        Add("z<", "，");

        // n before a consonant or ー is ん; doubled consonants are っ.
        Add("n-", "ん", "-");
        const string consonants = "bcdfghjklmpqrstvwxyz";
        foreach (char c in consonants)
        {
            if (c != 'y') Add("n" + c, "ん", c.ToString());
            Add($"{c}{c}", "っ", c.ToString());
        }
        // tch → っch (matcha)
        Add("tch", "っ", "ch");
    }
}
