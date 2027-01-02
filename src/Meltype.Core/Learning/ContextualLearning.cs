// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text.Json;
using Meltype.Config;
using Meltype.Libraries.Chars;

namespace Meltype.Learning;

/// <summary>
/// 文脈の手がかり (左文脈の 語+助詞、右文脈の >内容語) と語のレア度に基づく軽量な変換学習テーブル。
/// ユーザーがその読みで実際に選んだ表記 (完全一致) のみを記録・適用するため、存在しない語を合成しない。
/// %LOCALAPPDATA%\Meltype\contextual-conversions.json に保存する。
/// </summary>
internal sealed class ContextualLearning
{
    private const int MaxCueReadings = 4000;
    private const double FireThreshold = 0.85;
    private const double DecayedFloor = 0.86;
    private const double MinVisibleScore = 0.15;
    private const double MaxScore = 3.0;
    private const double CompetingDecay = 0.4;
    private const double HighRarityWeight = 1.0;
    private const double LowRarityWeight = 0.35;
    private const double PassiveReinforceScale = 0.25;
    private const int MaxPrecedingLength = 48;
    private const int MaxFollowingLength = 24;
    private const char KeySeparator = '\t';
    private const string RightCuePrefix = ">";

    private readonly string? _path;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly object _fileGate = new();
    private readonly DeferredSaver _saver;
    private readonly FileStamp _stamp;
    private bool _forceWrite;
    private Dictionary<(string Cue, string Reading), Dictionary<string, ContextualEntry>> _exact = new();
    private HashSet<string> _readings = new(StringComparer.Ordinal);
    private volatile bool _hasEntries;

    internal sealed class ContextualEntry
    {
        public double Score { get; set; }
        public DateTime Used { get; set; }
    }

    internal sealed class Snapshot
    {
        public Dictionary<string, Dictionary<string, ContextualEntry>> Exact { get; set; } = new(StringComparer.Ordinal);
    }

    internal readonly record struct Cue(string Word, string Particle, double Weight)
    {
        public string Key => Word + Particle;
    }

    public ContextualLearning(string? path = null, LearningSaves? saves = null, TimeProvider? time = null)
    {
        _path = path;
        _time = time ?? TimeProvider.System;
        _saver = new DeferredSaver(Write, saves);
        _stamp = new FileStamp(path);
        Reload();
    }

    public int Version { get; private set; }

    public int Count
    {
        get { lock (_gate) return _exact.Values.Sum(b => b.Count); }
    }

    public int CountSince(DateTime sinceUtc)
    {
        lock (_gate) return _exact.Values.Sum(b => b.Values.Count(e => e.Used >= sinceUtc));
    }

    /// <summary>設定アプリの「学習した語」に表示するための一覧。Reading は元の読みのまま返し、Delete で Forget(reading) できるようにする。</summary>
    public IReadOnlyList<(string Reading, string Text, DateTime Used)> Entries()
    {
        lock (_gate)
        {
            var items = new List<(string Reading, string Text, DateTime Used)>();
            foreach (var ((cue, reading), candidates) in _exact)
            {
                foreach (var (text, entry) in candidates)
                {
                    if (entry.Score >= MinVisibleScore)
                        items.Add((reading, $"{text} ({cue})", entry.Used));
                }
            }
            return items;
        }
    }

    /// <summary>ほかのプロセス (設定アプリ) が contextual-conversions.json を書き換えていたら読み直す。</summary>
    internal void Refresh()
    {
        if (_path is null) return;
        lock (_fileGate)
        {
            if (_stamp.Changed) Reload();
        }
    }

    private void Reload()
    {
        if (_path is null) return;
        _stamp.Synced();
        if (Load(_path, _stamp) is not { } loaded) return;
        lock (_gate)
        {
            _exact = loaded;
            RebuildReadingsLocked();
            Version++;
        }
    }

    private static Dictionary<(string Cue, string Reading), Dictionary<string, ContextualEntry>>? Load(string path, FileStamp stamp)
    {
        var exact = new Dictionary<(string Cue, string Reading), Dictionary<string, ContextualEntry>>();
        var read = DataFile.Load(path, "文脈変換の学習データ", content =>
        {
            var snapshot = JsonSerializer.Deserialize(content, LearningJsonContext.Default.ContextualConversions);
            if (snapshot?.Exact is null) return;
            foreach (var (rawKey, candidates) in snapshot.Exact)
            {
                if (candidates is null) continue;
                var sep = rawKey.IndexOf(KeySeparator);
                if (sep <= 0 || sep >= rawKey.Length - 1) continue;
                var cue = rawKey[..sep];
                var reading = rawKey[(sep + 1)..];
                var bucket = new Dictionary<string, ContextualEntry>(StringComparer.Ordinal);
                foreach (var (text, entry) in candidates)
                {
                    if (string.IsNullOrEmpty(text) || entry is null || !double.IsFinite(entry.Score) || entry.Score < MinVisibleScore) continue;
                    if (StaleWords.IsStale(reading, text)) continue;
                    bucket[text] = new ContextualEntry { Score = Math.Min(MaxScore, entry.Score), Used = entry.Used };
                }
                if (bucket.Count > 0) exact[(cue, reading)] = bucket;
            }
        }, stamp);
        return read == DataFileRead.Loaded ? exact : null;
    }

    /// <summary>
    /// 直前の文脈 (preceding) と直後の文脈 (following) に対して、読み reading → 確定表記 text を記録する。
    /// </summary>
    public bool Remember(string preceding, string reading, string text, bool changed, string? following = null, Func<string, int?>? surfaceCost = null)
    {
        if (string.IsNullOrEmpty(reading) || string.IsNullOrEmpty(text) || StaleWords.IsStale(reading, text)) return false;
        var cues = ExtractAllCues(preceding, following, surfaceCost);
        if (cues.Count == 0) return false;

        var now = _time.GetUtcNow().UtcDateTime;
        var modified = false;

        lock (_gate)
        {
            foreach (var cue in cues)
            {
                var delta = changed ? cue.Weight : cue.Weight * PassiveReinforceScale;
                if (UpdateBucket(_exact, (cue.Key, reading), text, delta, changed, now)) modified = true;
            }
            if (modified)
            {
                if (PruneIfNeeded(_exact)) RebuildReadingsLocked();
                else
                {
                    _readings.Add(reading);
                    _hasEntries = _exact.Count > 0;
                }
                Version++;
            }
        }

        if (modified) _saver.Request();
        return modified;
    }

    /// <summary>読み reading に紐づく文脈学習エントリが 1 件以上あるか (ExtractAllCues 前の高速スキップ用)。</summary>
    public bool HasReading(string reading)
    {
        if (!_hasEntries || string.IsNullOrEmpty(reading)) return false;
        lock (_gate) return _readings.Contains(reading);
    }

    /// <summary>
    /// 直前の文脈 (preceding) と直後の文脈 (following) と読み reading に対して、文脈学習でスコアが付いている候補をスコア降順で返す。
    /// 1 位昇格の閾値 (FireThreshold) 未満の候補も含むため、1 位を奪わずに 2 位・3 位へ繰り上げるリランキングに使える。
    /// </summary>
    public IReadOnlyList<(string Text, double Score)> Rank(string preceding, string reading, string? engineText = null, string? following = null, Func<string, int?>? surfaceCost = null)
    {
        _ = engineText;
        if (string.IsNullOrEmpty(reading) || (string.IsNullOrEmpty(preceding) && string.IsNullOrEmpty(following))) return [];
        if (!_hasEntries) return [];
        lock (_gate)
        {
            if (!_readings.Contains(reading)) return [];
        }
        var cues = ExtractAllCues(preceding, following, surfaceCost);
        if (cues.Count == 0) return [];

        var now = _time.GetUtcNow().UtcDateTime;
        lock (_gate)
        {
            var totals = CollectScores(_exact, cues, reading, now);
            if (totals is null || totals.Count == 0) return [];
            return [.. totals.OrderByDescending(kv => kv.Value).Select(kv => (kv.Key, kv.Value))];
        }
    }

    /// <summary>
    /// 直前の文脈 (preceding) と直後の文脈 (following) と読み reading から、文脈学習で 1 位に優先すべき表記を返す。
    /// 閾値に達する手がかりが無ければ null。
    /// </summary>
    public string? Choose(string preceding, string reading, string? engineText = null, string? following = null, Func<string, int?>? surfaceCost = null)
    {
        var ranked = Rank(preceding, reading, engineText, following, surfaceCost);
        return ShouldPromoteFirst(ranked) ? ranked[0].Text : null;
    }

    internal static bool ShouldPromoteFirst(IReadOnlyList<(string Text, double Score)> ranked) =>
        ranked.Count > 0 && ranked[0].Score >= FireThreshold && ranked[0].Score - (ranked.Count > 1 ? ranked[1].Score : 0.0) >= 0.3;

    public bool Forget(string reading)
    {
        bool removed;
        lock (_fileGate)
        {
            if (_path is not null && _stamp.Changed) Reload();
            removed = false;
            lock (_gate)
            {
                foreach (var key in _exact.Keys.Where(k => k.Reading == reading).ToList())
                {
                    _exact.Remove(key);
                    removed = true;
                }
                if (removed)
                {
                    _readings.Remove(reading);
                    _hasEntries = _exact.Count > 0;
                    Version++;
                }
            }
            if (removed) _forceWrite = true;
        }
        if (removed) _saver.WriteNow();
        return removed;
    }

    /// <summary>設定アプリの「学習した語」に表示される 1 行 ("表記 (文脈)") だけを削除する。</summary>
    public bool ForgetEntry(string reading, string displayText)
    {
        bool removed;
        lock (_fileGate)
        {
            if (_path is not null && _stamp.Changed) Reload();
            removed = false;
            lock (_gate)
            {
                foreach (var key in _exact.Keys.Where(k => k.Reading == reading).ToList())
                {
                    var candidates = _exact[key];
                    foreach (var text in candidates.Keys.Where(t => $"{t} ({key.Cue})" == displayText).ToList())
                    {
                        candidates.Remove(text);
                        removed = true;
                    }
                    if (candidates.Count == 0) _exact.Remove(key);
                }
                if (removed)
                {
                    RebuildReadingsLocked();
                    Version++;
                }
            }
            if (removed) _forceWrite = true;
        }
        if (removed) _saver.WriteNow();
        return removed;
    }

    public int ForgetSince(DateTime sinceUtc)
    {
        int removed;
        lock (_fileGate)
        {
            if (_path is not null && _stamp.Changed) Reload();
            lock (_gate)
            {
                removed = RemoveSince(_exact, sinceUtc);
                if (removed > 0)
                {
                    RebuildReadingsLocked();
                    Version++;
                }
            }
            if (removed > 0) _forceWrite = true;
        }
        if (removed > 0) _saver.WriteNow();
        return removed;
    }

    public void Clear()
    {
        bool write;
        lock (_fileGate)
        {
            if (_path is not null && _stamp.Changed) Reload();
            bool hadData;
            lock (_gate)
            {
                hadData = _exact.Count > 0;
                _exact.Clear();
                _readings.Clear();
                _hasEntries = false;
                Version++;
            }
            write = hadData || _path is not null && File.Exists(_path);
            if (write) _forceWrite = true;
        }
        if (write) _saver.WriteNow();
    }

    private bool Write()
    {
        if (_path is null) return true;
        try
        {
            lock (_fileGate)
            {
                if (!_forceWrite && _stamp.Changed)
                {
                    Reload();
                    return true;
                }
                string json;
                lock (_gate) json = JsonSerializer.Serialize(BuildSnapshot(), LearningJsonContext.Default.ContextualConversions);
                DataFile.Write(_path, temp => File.WriteAllText(temp, json));
                _forceWrite = false;
                _stamp.Synced();
            }
            return true;
        }
        catch (Exception ex) when (DataFile.IsFileError(ex))
        {
            Diagnostics.Log.Warn($"文脈変換の学習データを保存できませんでした: {ex.Message}");
            return false;
        }
    }

    private Snapshot BuildSnapshot()
    {
        var snapshot = new Snapshot();
        foreach (var (key, candidates) in _exact)
            snapshot.Exact[key.Cue + KeySeparator + key.Reading] = new Dictionary<string, ContextualEntry>(candidates, StringComparer.Ordinal);
        return snapshot;
    }

    private static bool UpdateBucket(
        Dictionary<(string Cue, string Reading), Dictionary<string, ContextualEntry>> table,
        (string Cue, string Reading) key, string text, double delta, bool changed, DateTime now)
    {
        if (!table.TryGetValue(key, out var candidates))
        {
            // 選び直していない通常の確定では、既に同じ (Cue, Reading) に競合エントリがあるときだけ減衰・補強する
            if (!changed) return false;
            table[key] = candidates = new Dictionary<string, ContextualEntry>(StringComparer.Ordinal);
        }

        // 別の表記が選ばれたら、競合する既存表記のスコアを減衰し、一覧に出ないスコア未満は削除する
        List<string>? pruned = null;
        foreach (var (otherText, otherEntry) in candidates)
        {
            if (otherText == text) continue;
            otherEntry.Score *= changed ? CompetingDecay : 0.75;
            if (otherEntry.Score < MinVisibleScore) (pruned ??= []).Add(otherText);
        }
        if (pruned is not null)
            foreach (var drop in pruned) candidates.Remove(drop);

        if (!candidates.TryGetValue(text, out var entry))
            candidates[text] = entry = new ContextualEntry();

        entry.Score = Math.Min(MaxScore, Decayed(entry, now) + delta);
        entry.Used = now;
        return true;
    }

    private static Dictionary<string, double>? CollectScores(
        Dictionary<(string Cue, string Reading), Dictionary<string, ContextualEntry>> table,
        List<Cue> cues, string reading, DateTime now)
    {
        Dictionary<string, double>? totals = null;
        foreach (var cue in cues)
        {
            if (!table.TryGetValue((cue.Key, reading), out var candidates)) continue;
            foreach (var (text, entry) in candidates)
            {
                var score = Decayed(entry, now);
                if (score <= 0.05) continue;
                totals ??= new Dictionary<string, double>(StringComparer.Ordinal);
                totals[text] = totals.GetValueOrDefault(text) + score;
            }
        }
        return totals;
    }

    // 30 日で緩やかに半減させるが、既に 1 位昇格の水準に達した記憶は時間経過だけで 1 位から脱落させない (競合候補との優先順比較にのみ減衰を効かせる)
    private static double Decayed(ContextualEntry entry, DateTime now)
    {
        if (entry.Used == default) return entry.Score;
        var days = Math.Max(0.0, (now - entry.Used).TotalDays);
        var decayed = entry.Score * Math.Pow(0.5, days / 30.0);
        return entry.Score >= FireThreshold ? Math.Max(DecayedFloor, decayed) : decayed;
    }

    private static int RemoveSince(Dictionary<(string Cue, string Reading), Dictionary<string, ContextualEntry>> table, DateTime sinceUtc)
    {
        var count = 0;
        foreach (var (key, candidates) in table.ToList())
        {
            foreach (var text in candidates.Where(c => c.Value.Used >= sinceUtc).Select(c => c.Key).ToList())
            {
                candidates.Remove(text);
                count++;
            }
            if (candidates.Count == 0) table.Remove(key);
        }
        return count;
    }

    private void RebuildReadingsLocked()
    {
        _readings.Clear();
        foreach (var (_, reading) in _exact.Keys) _readings.Add(reading);
        _hasEntries = _exact.Count > 0;
    }

    private static bool PruneIfNeeded(Dictionary<(string Cue, string Reading), Dictionary<string, ContextualEntry>> table)
    {
        if (table.Count <= MaxCueReadings) return false;
        var removeCount = table.Count - MaxCueReadings * 9 / 10;
        var oldest = table
            .OrderBy(kv => kv.Value.Values.Max(e => e.Used))
            .Take(removeCount)
            .Select(kv => kv.Key)
            .ToList();
        foreach (var key in oldest) table.Remove(key);
        return true;
    }

    private static readonly ImmutableArray<string> Particles =
    [
        "のために", "について", "に対して", "にとって", "によって",
        "から", "まで", "より", "には", "では", "とは", "にも", "でも", "への",
        "を", "に", "が", "は", "で", "と", "へ", "の", "も",
    ];

    private static readonly FrozenSet<char> SentenceBreaks = ['。', '！', '？', '!', '?', '\n', '\r'];

    internal static List<Cue> ExtractAllCues(string preceding, string? following, Func<string, int?>? surfaceCost = null)
    {
        var list = ExtractCues(preceding, surfaceCost);
        if (!string.IsNullOrEmpty(following))
            ExtractRightCuesInto(following, list, surfaceCost);
        return list;
    }

    /// <summary>
    /// 直前の文字列から、同じ文の中にある (内容語 + 助詞) の手がかりを抽出する。
    /// 例: "VRCに友人を" → [("VRC", "に"), ("友人", "を")]
    /// </summary>
    internal static List<Cue> ExtractCues(string preceding, Func<string, int?>? surfaceCost = null)
    {
        var result = new List<Cue>();
        if (string.IsNullOrEmpty(preceding)) return result;

        var start = Math.Max(0, preceding.Length - MaxPrecedingLength);
        var slice = preceding.AsSpan(start);
        for (var i = slice.Length - 1; i >= 0; i--)
        {
            if (SentenceBreaks.Contains(slice[i]))
            {
                slice = slice[(i + 1)..];
                break;
            }
        }
        if (slice.Length < 2) return result;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pos = 0;
        while (pos < slice.Length)
        {
            var wordEnd = ScanContentWord(slice, pos);
            if (wordEnd <= pos)
            {
                pos++;
                continue;
            }
            var word = slice[pos..wordEnd].ToString();
            var particle = MatchParticle(slice[wordEnd..]);
            if (particle is not null)
            {
                var key = word + particle;
                if (seen.Add(key))
                    result.Add(new Cue(word, particle, RarityWeight(word, surfaceCost)));
                pos = wordEnd + particle.Length;
            }
            else
            {
                pos = wordEnd;
            }
        }
        return result;
    }

    /// <summary>
    /// 直後の文字列から、最初の内容語 (最大 2 語) を右文脈キー (">お茶", ">速度" 等) として抽出する。
    /// </summary>
    internal static void ExtractRightCuesInto(string following, List<Cue> destination, Func<string, int?>? surfaceCost = null)
    {
        var len = Math.Min(following.Length, MaxFollowingLength);
        var slice = following.AsSpan(0, len);
        for (var i = 0; i < slice.Length; i++)
        {
            if (SentenceBreaks.Contains(slice[i]))
            {
                slice = slice[..i];
                break;
            }
        }
        if (slice.Length == 0) return;

        var added = 0;
        var pos = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (pos < slice.Length && added < 2)
        {
            var wordEnd = ScanContentWord(slice, pos);
            if (wordEnd <= pos)
            {
                if (slice[pos] is 'お' or 'ご' && pos + 1 < slice.Length)
                {
                    var nextEnd = ScanContentWord(slice, pos + 1);
                    if (nextEnd > pos + 1)
                    {
                        var polite = slice[pos..nextEnd].ToString();
                        if (seen.Add(polite))
                        {
                            destination.Add(new Cue(RightCuePrefix, polite, RightCueWeight(polite, surfaceCost)));
                            added++;
                        }
                        pos = nextEnd;
                        continue;
                    }
                }
                pos++;
                continue;
            }
            var word = slice[pos..wordEnd].ToString();
            if (seen.Add(word))
            {
                destination.Add(new Cue(RightCuePrefix, word, RightCueWeight(word, surfaceCost)));
                added++;
            }
            pos = wordEnd;
        }
    }

    private static double RightCueWeight(string word, Func<string, int?>? surfaceCost) =>
        Math.Max(0.9, RarityWeight(word, surfaceCost));

    private static int ScanContentWord(ReadOnlySpan<char> text, int start)
    {
        var first = text[start];
        if (char.IsAsciiLetter(first))
        {
            var i = start + 1;
            while (i < text.Length && (char.IsAsciiLetterOrDigit(text[i]) || text[i] is '_' or '-')) i++;
            return i - start >= 2 ? i : start;
        }
        if (IsKatakana(first))
        {
            var i = start + 1;
            while (i < text.Length && (IsKatakana(text[i]) || text[i] == 'ー')) i++;
            return i - start >= 2 ? i : start;
        }
        if (KanaChars.IsKanji(first))
        {
            var i = start + 1;
            while (i < text.Length && (KanaChars.IsKanji(text[i]) || text[i] == '々')) i++;
            return i;
        }
        return start;
    }

    private static bool IsKatakana(char c) => c is >= 'ァ' and <= 'ヴ';

    private static string? MatchParticle(ReadOnlySpan<char> rest)
    {
        if (rest.Length == 0) return null;
        foreach (var p in Particles)
        {
            if (rest.StartsWith(p.AsSpan(), StringComparison.Ordinal))
                return p;
        }
        return null;
    }

    internal static double RarityWeight(string word, Func<string, int?>? surfaceCost = null)
    {
        if (string.IsNullOrEmpty(word)) return LowRarityWeight;
        if (char.IsAsciiLetter(word[0]))
            return CommonEnglishWords.Contains(word) ? LowRarityWeight : HighRarityWeight;
        if (CommonNouns.Contains(word))
            return LowRarityWeight;
        if (surfaceCost is not null)
        {
            var cost = surfaceCost(word);
            if (cost is null) return HighRarityWeight;
            if (cost.Value <= 5000) return LowRarityWeight;
            if (cost.Value >= 6800) return HighRarityWeight;
            return LowRarityWeight + (HighRarityWeight - LowRarityWeight) * (cost.Value - 5000.0) / 1800.0;
        }
        if (IsKatakana(word[0]))
            return HighRarityWeight;
        if (word.Length == 1 && CommonSingleKanji.Contains(word[0]))
            return LowRarityWeight;
        return HighRarityWeight;
    }

    private static readonly FrozenSet<string> CommonEnglishWords = FrozenSet.ToFrozenSet(
        ["the", "and", "for", "that", "this", "with", "you", "your", "have", "from", "are", "was", "were", "not", "but", "all", "can", "one", "out"],
        StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> CommonNouns = FrozenSet.ToFrozenSet(
        [
            "友人", "友達", "彼女", "彼氏", "自分", "相手", "家族", "先生", "人間", "子供", "大人", "みんな",
            "会社", "学校", "仕事", "時間", "場所", "部屋", "名前", "言葉", "気持", "気持ち", "問題", "理由", "意味", "方法", "結果", "世界",
            "今日", "明日", "昨日", "毎日", "最近", "最初", "最後", "全部", "普通", "本当", "一緒", "大丈夫",
            "電話", "写真", "動画", "音楽", "映画", "画面", "文字", "文章", "予定", "確認", "連絡", "相談", "説明", "準備", "開始", "終了",
            "ゲーム", "アプリ", "パソコン", "スマホ", "データ", "ファイル", "テスト", "エラー", "メモ", "メール",
        ],
        StringComparer.Ordinal);

    private static readonly FrozenSet<char> CommonSingleKanji = FrozenSet.ToFrozenSet(
        ['人', '事', '物', '日', '時', '年', '月', '今', '前', '後', '中', '上', '下', '外', '私', '僕', '俺', '彼', '君', '方', '所', '気', '手', '目', '口', '心', '話', '声', '道', '家', '店', '車', '水', '本', '金']);
}
