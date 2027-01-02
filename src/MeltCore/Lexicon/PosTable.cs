// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
using System.Globalization;
using System.Text.RegularExpressions;

namespace MeltCore.Lexicon;

/// <summary>Parts of speech by id (the ids of the Mozc OSS data, id.def). Each id has an IPAdic style feature
/// string such as 名詞,一般,*,*,*,* or 動詞,自立,*,*,五段・カ行イ音便,連用形,*.</summary>
public sealed class PosTable
{
    private const ushort FlagNeedsWordBefore = 1 << 0;
    private const ushort FlagIsStem = 1 << 1;
    private const ushort FlagIsCounter = 1 << 2;
    private const ushort FlagIsVerbOrAdj = 1 << 3;
    private const ushort FlagIsNonNounSuffix = 1 << 4;
    private const ushort FlagIsOpeningPos = 1 << 5;
    private const ushort FlagIsShortIchidanStem = 1 << 6;
    private const ushort FlagIsNonIndependentNoun = 1 << 7;
    private const ushort FlagIsProperPersonOrPlace = 1 << 8;

    private string[]? _features;
    private readonly string[] _values;
    private readonly int[] _fieldIds;
    private string[]? _expanded;
    private readonly int[] _fieldStarts;
    private Dictionary<string, int>? _byFeature;
    private readonly PosKind[] _kinds;
    private readonly ushort[] _flags;
    private readonly int _sentenceEndBang;
    private readonly int _sentenceEndQuestion;
    private readonly int _sentenceEndPeriod;
    private readonly int _sentenceEndEllipsis;

    public PosTable(IReadOnlyList<string> features)
    {
        _kinds = new PosKind[features.Count];
        _fieldStarts = new int[Count + 1];
        for (int i = 0; i < Count; i++)
            _fieldStarts[i + 1] = checked(_fieldStarts[i] + 1 + features[i].AsSpan().Count(','));
        _fieldIds = new int[_fieldStarts[Count]];
        _flags = new ushort[Count];
        var interned = new Dictionary<string, int>(StringComparer.Ordinal);
        _sentenceEndBang = _sentenceEndQuestion = _sentenceEndPeriod = _sentenceEndEllipsis = -1;
        for (int i = 0; i < Count; i++)
        {
            string feature = features[i];
            string[] f = feature.Split(',');
            for (int j = 0; j < f.Length; j++)
            {
                string value = f[j];
                if (!interned.TryGetValue(value, out var shared))
                {
                    shared = interned.Count;
                    interned.Add(value, shared);
                }
                _fieldIds[_fieldStarts[i] + j] = shared;
            }
            switch (feature)
            {
                case "記号,句点,*,*,*,*,!" when _sentenceEndBang < 0: _sentenceEndBang = i; break;
                case "記号,句点,*,*,*,*,?" when _sentenceEndQuestion < 0: _sentenceEndQuestion = i; break;
                case "記号,句点,*,*,*,*,。" when _sentenceEndPeriod < 0: _sentenceEndPeriod = i; break;
                case "記号,句点,*,*,*,*,…" when _sentenceEndEllipsis < 0: _sentenceEndEllipsis = i; break;
            }
            PosKind kind = Classify(f);
            _kinds[i] = kind;
            ushort flags = 0;
            bool isLargeUnit = f is ["名詞", "数", "漢数字", .., "万" or "億" or "兆"];
            if (kind == PosKind.Particle
                || kind == PosKind.Suffix && !feature.StartsWith("名詞,非自立", StringComparison.Ordinal)
                || feature.EndsWith(",の", StringComparison.Ordinal)
                || isLargeUnit)
                flags |= FlagNeedsWordBefore;
            if (kind is PosKind.Verb or PosKind.Adjective && f.Length > 5
                && f[5] is "連用タ接続" or "未然形" or "未然ヌ接続" or "未然レル接続" or "仮定形")
                flags |= FlagIsStem;
            if (feature.StartsWith("名詞,接尾,助数詞", StringComparison.Ordinal))
                flags |= FlagIsCounter;
            if (f.Length > 0 && f[0] is "動詞" or "形容詞")
                flags |= FlagIsVerbOrAdj;
            if (kind == PosKind.Suffix && (f.Length == 0 || f[0] != "名詞"))
                flags |= FlagIsNonNounSuffix;
            if (f is ["感動詞" or "フィラー" or "副詞" or "連体詞", ..] or ["名詞", "代名詞" or "副詞可能", ..] or ["名詞", "一般", "あと", ..])
                flags |= FlagIsOpeningPos;
            if (f is ["動詞", "自立", _, _, "一段", "連用形" or "未然形", ..])
                flags |= FlagIsShortIchidanStem;
            if (feature.StartsWith("名詞,非自立", StringComparison.Ordinal))
                flags |= FlagIsNonIndependentNoun;
            if (f is ["名詞", "固有名詞", "人名" or "地域", ..])
                flags |= FlagIsProperPersonOrPlace;
            _flags[i] = flags;
        }
        _values = new string[interned.Count];
        foreach (var (value, index) in interned) _values[index] = value;
    }

    public int Count => _kinds.Length;
    public string Feature(int id) => (uint)id < (uint)Count ? Features[id] : "";

    internal FieldRow Row(int id) => new(_values, _fieldIds.AsSpan(_fieldStarts[id], _fieldStarts[id + 1] - _fieldStarts[id]));

    // Dictionary tools need contiguous strings. Conversion only reads individual fields.
    public ReadOnlySpan<string> Fields(int id)
    {
        var fields = Volatile.Read(ref _expanded);
        if (fields is null)
        {
            var expanded = new string[_fieldIds.Length];
            for (int i = 0; i < expanded.Length; i++) expanded[i] = _values[_fieldIds[i]];
            fields = Interlocked.CompareExchange(ref _expanded, expanded, null) ?? expanded;
        }
        return fields.AsSpan(_fieldStarts[id], _fieldStarts[id + 1] - _fieldStarts[id]);
    }

    internal readonly ref struct FieldRow(ReadOnlySpan<string> values, ReadOnlySpan<int> ids)
    {
        private readonly ReadOnlySpan<string> _values = values;
        private readonly ReadOnlySpan<int> _ids = ids;
        public int Length => _ids.IsEmpty ? _values.Length : _ids.Length;
        public string this[int index] => _values[_ids.IsEmpty ? index : _ids[index]];
    }

    /// <summary>A word that only follows another: 〜側, 〜てきた, の, は, 〜万. Not こと and もの (ことがある begins a sentence).</summary>
    public bool NeedsWordBefore(int id) => (uint)id < (uint)_flags.Length && (_flags[id] & FlagNeedsWordBefore) != 0;

    /// <summary>The part of a verb or an adjective that only goes on: 買っ, 買わ, 高けれ. Not 行こ, 高 and なきゃ: people say so.</summary>
    public bool IsStem(int id) => (uint)id < (uint)_flags.Length && (_flags[id] & FlagIsStem) != 0;

    /// <summary>本 in 三本.</summary>
    public bool IsCounter(int id) => (uint)id < (uint)_flags.Length && (_flags[id] & FlagIsCounter) != 0;

    internal bool IsVerbOrAdj(int id) => (uint)id < (uint)_flags.Length && (_flags[id] & FlagIsVerbOrAdj) != 0;
    internal bool IsNonNounSuffix(int id) => (uint)id < (uint)_flags.Length && (_flags[id] & FlagIsNonNounSuffix) != 0;
    internal bool IsOpeningPos(int id) => (uint)id < (uint)_flags.Length && (_flags[id] & FlagIsOpeningPos) != 0;
    internal bool IsShortIchidanStem(int id) => (uint)id < (uint)_flags.Length && (_flags[id] & FlagIsShortIchidanStem) != 0;
    internal bool IsNonIndependentNoun(int id) => (uint)id < (uint)_flags.Length && (_flags[id] & FlagIsNonIndependentNoun) != 0;
    internal bool IsProperPersonOrPlace(int id) => (uint)id < (uint)_flags.Length && (_flags[id] & FlagIsProperPersonOrPlace) != 0;

    /// <summary>What a mark that ends a sentence is to the words before it. Mozc's data have the ASCII period after Latin letters only:
    /// in Japanese it is typed for 。, and several in a row for ….</summary>
    public int SentenceEnd(ReadOnlySpan<char> mark) => mark switch
    {
        ['!' or '！'] => _sentenceEndBang,
        ['?' or '？'] => _sentenceEndQuestion,
        [_] => _sentenceEndPeriod,
        _ => _sentenceEndEllipsis,
    };

    public PosKind Kind(int id) => (uint)id < (uint)_kinds.Length ? _kinds[id] : PosKind.Other;
    // Conversion needs only the fields. Reconstruct full rows for dictionary tools.
    public IReadOnlyList<string> Features
    {
        get
        {
            if (Volatile.Read(ref _features) is { } features) return features;
            var rows = new string[Count];
            for (int i = 0; i < rows.Length; i++)
            {
                int start = _fieldStarts[i], end = _fieldStarts[i + 1];
                if (start == end) { rows[i] = ""; continue; }
                int total = end - start - 1;
                for (int j = start; j < end; j++) total += _values[_fieldIds[j]].Length;
                rows[i] = string.Create(total, (start, end, _fieldIds, _values), static (dst, s) =>
                {
                    int pos = 0;
                    for (int j = s.start; j < s.end; j++)
                    {
                        if (j > s.start) dst[pos++] = ',';
                        var part = s._values[s._fieldIds[j]];
                        part.CopyTo(dst[pos..]);
                        pos += part.Length;
                    }
                });
            }
            return Interlocked.CompareExchange(ref _features, rows, null) ?? rows;
        }
    }

    public int Find(string feature)
    {
        var index = Volatile.Read(ref _byFeature);
        if (index is null)
        {
            var built = new Dictionary<string, int>(Count, StringComparer.Ordinal);
            var rows = Features;
            for (int i = 0; i < Count; i++) built.TryAdd(rows[i], i);
            index = Interlocked.CompareExchange(ref _byFeature, built, null) ?? built;
        }
        return index.TryGetValue(feature, out int id) ? id : -1;
    }

    /// <summary>Finds the first id whose feature matches a pattern (see <see cref="PosPattern"/>).</summary>
    public int FindFirst(string pattern)
    {
        var p = PosPattern.Parse(pattern);
        for (int i = 0; i < Count; i++) if (p.Matches(Row(i))) return i;
        return -1;
    }

    public static PosTable ParseIdDef(IEnumerable<string> lines)
    {
        var list = new List<string>();
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            int sp = line.IndexOf(' ');
            int id = int.Parse(line.AsSpan(0, sp), CultureInfo.InvariantCulture);
            while (list.Count <= id) list.Add("");
            list[id] = line[(sp + 1)..];
        }
        return new PosTable(list);
    }

    private static PosKind Classify(string[] f)
    {
        if (f.Length == 0) return PosKind.Other;
        return f[0] switch
        {
            "BOS/EOS" => PosKind.BosEos,
            "助詞" => PosKind.Particle,
            "助動詞" => PosKind.AuxVerb,
            "名詞" when f.Length > 1 && f[1] is "接尾" or "非自立" => PosKind.Suffix,
            "名詞" when f.Length > 1 && f[1] == "数" => PosKind.Number,
            "名詞" when f.Length > 1 && f[1] == "固有名詞" => PosKind.ProperNoun,
            "名詞" => PosKind.Noun,
            "動詞" when f.Length > 1 && f[1] is "非自立" or "接尾" => PosKind.Suffix,
            "動詞" => PosKind.Verb,
            "形容詞" when f.Length > 1 && f[1] is "非自立" or "接尾" => PosKind.Suffix,
            "形容詞" => PosKind.Adjective,
            "接頭詞" => PosKind.Prefix,
            "記号" => PosKind.Symbol,
            "副詞" => PosKind.Adverb,
            "連体詞" => PosKind.Adnominal,
            "接続詞" => PosKind.Conjunction,
            "感動詞" or "フィラー" or "その他" => PosKind.Interjection,
            _ => PosKind.Other,
        };
    }
}

public enum PosKind : byte
{
    Other,
    BosEos,
    Noun,
    ProperNoun,
    Number,
    Verb,
    Adjective,
    Adverb,
    Adnominal,
    Conjunction,
    Interjection,
    Prefix,
    Suffix,
    Particle,
    AuxVerb,
    Symbol,
}

/// <summary>A feature pattern of the Mozc rule files: comma separated fields, each a regular expression that must
/// match the whole field, '*' for any field. A leading '^' and trailing '$' are anchors and are ignored, and a
/// pattern with fewer fields matches by prefix.</summary>
public sealed class PosPattern
{
    private readonly Regex?[] _fields;
    private readonly bool _any;

    private PosPattern(Regex?[] fields, bool any)
    {
        _fields = fields;
        _any = any;
    }

    public static PosPattern Parse(string pattern)
    {
        var p = pattern.Trim();
        if (p == "*") return new PosPattern([], true);
        if (p.StartsWith('^')) p = p[1..];
        var parts = p.Split(',');
        var fields = new Regex?[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            var f = parts[i].Trim();
            if (f.EndsWith('$')) f = f[..^1];
            if (f.Length == 0 || f == "*") fields[i] = null;
            else fields[i] = new Regex("^(?:" + f + ")$", RegexOptions.CultureInvariant);
        }
        return new PosPattern(fields, false);
    }

    public bool Matches(ReadOnlySpan<string> fields) => Matches(new PosTable.FieldRow(fields, []));

    internal bool Matches(PosTable.FieldRow fields)
    {
        if (_any) return true;
        for (int i = 0; i < _fields.Length; i++)
        {
            var r = _fields[i];
            if (r is null) continue;
            if (i >= fields.Length) return false;
            if (!r.IsMatch(fields[i])) return false;
        }
        return true;
    }
}
