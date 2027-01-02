// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Text.Json;
using Meltype.Config;
using Meltype.Libraries.Chars;

namespace Meltype.Learning;

/// <summary>
/// ユーザーが Shift+←→ で文節の区切りを直して確定した区切り方の学習。
/// %LOCALAPPDATA%\Meltype\clause-boundaries.json に「つないだ読み → (文節の読み, 選んだ表記) の並び」を保存する。
/// 変換の文節の外側の境目が一致するときだけ当て、関係ない語の途中で切らない。
/// </summary>
internal sealed class ClauseBoundaryLearning
{
    private const int MaxEntries = 2000;
    internal const int MinReadingLength = 3;
    internal const int MaxReadingLength = 24;
    internal const int MaxClausesPerEntry = 6;
    private const string SingleClauseSuffix = " (区切り)";
    private const string MultiClauseSeparator = " | ";

    private readonly string? _path;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly object _fileGate = new();
    private readonly DeferredSaver _saver;
    private readonly FileStamp _stamp;
    private Dictionary<string, BoundaryEntry> _entries = new(StringComparer.Ordinal);
    private bool _forceWrite;

    internal sealed class ClauseSegment
    {
        public string Reading { get; set; } = "";
        public string Text { get; set; } = "";
    }

    internal sealed class BoundaryEntry
    {
        public List<ClauseSegment> Clauses { get; set; } = [];
        public DateTime Used { get; set; }
    }

    public ClauseBoundaryLearning(string? path = null, LearningSaves? saves = null, TimeProvider? time = null)
    {
        _path = path;
        _time = time ?? TimeProvider.System;
        _saver = new DeferredSaver(Write, saves);
        _stamp = new Config.FileStamp(path);
        Reload();
    }

    public int Count
    {
        get { lock (_gate) return _entries.Count; }
    }

    internal void Refresh()
    {
        lock (_fileGate)
        {
            if (_stamp.Changed) Reload();
        }
    }

    /// <summary>読み reading に学習した文節の区切りがあれば、(読み, 表記) の並びを返す。</summary>
    public IReadOnlyList<(string Reading, string Text)>? Get(string reading)
    {
        if (reading.Length is < MinReadingLength or > MaxReadingLength) return null;
        lock (_gate)
        {
            if (_entries.Count == 0 || !_entries.TryGetValue(reading, out var entry)) return null;
            return [.. entry.Clauses.Select(c => (c.Reading, c.Text))];
        }
    }

    /// <summary>ユーザーが区切り直して確定した連続文節を覚える。</summary>
    public bool Remember(IReadOnlyList<(string Reading, string Text)> clauses)
    {
        if (!IsValidClauses(clauses, out var spanReading)) return false;
        var now = _time.GetUtcNow().UtcDateTime;
        lock (_gate)
        {
            _entries[spanReading] = new BoundaryEntry
            {
                Clauses = [.. clauses.Select(c => new ClauseSegment { Reading = c.Reading, Text = c.Text })],
                Used = now,
            };
            if (_entries.Count > MaxEntries)
            {
                foreach (var old in _entries.OrderBy(e => e.Value.Used).Take(_entries.Count - MaxEntries * 9 / 10).Select(e => e.Key).ToList())
                    _entries.Remove(old);
            }
        }
        _saver.Request();
        return true;
    }

    public bool Forget(string reading)
    {
        bool removed;
        lock (_fileGate)
        {
            if (_path is not null && _stamp.Changed) Reload();
            lock (_gate) removed = _entries.Remove(reading);
            if (removed) _forceWrite = true;
        }
        if (removed) _saver.WriteNow();
        return removed;
    }

    /// <summary>一覧の 1 行 (reading と FormatDisplay(entry) が一致する項目) を削除する。</summary>
    public bool ForgetEntry(string reading, string displayText)
    {
        bool removed;
        lock (_fileGate)
        {
            if (_path is not null && _stamp.Changed) Reload();
            removed = false;
            lock (_gate)
            {
                if (_entries.TryGetValue(reading, out var entry) && FormatDisplay(entry.Clauses) == displayText)
                {
                    _entries.Remove(reading);
                    removed = true;
                }
            }
            if (removed) _forceWrite = true;
        }
        if (removed) _saver.WriteNow();
        return removed;
    }

    public IReadOnlyList<(string Reading, string Text, DateTime Used)> Entries()
    {
        lock (_gate)
        {
            return _entries
                .Select(e => (e.Key, FormatDisplay(e.Value.Clauses), e.Value.Used))
                .OrderByDescending(e => e.Used)
                .ToList();
        }
    }

    public int CountSince(DateTime sinceUtc)
    {
        lock (_gate) return _entries.Count(e => e.Value.Used >= sinceUtc);
    }

    public int ForgetSince(DateTime sinceUtc)
    {
        int removedCount;
        lock (_fileGate)
        {
            if (_path is not null && _stamp.Changed) Reload();
            lock (_gate)
            {
                var recent = _entries.Where(e => e.Value.Used >= sinceUtc).Select(e => e.Key).ToList();
                removedCount = recent.Count;
                foreach (var key in recent) _entries.Remove(key);
            }
            if (removedCount > 0) _forceWrite = true;
        }
        if (removedCount > 0) _saver.WriteNow();
        return removedCount;
    }

    public void Clear()
    {
        lock (_fileGate)
        {
            if (_path is not null && _stamp.Changed) Reload();
            bool had;
            lock (_gate)
            {
                had = _entries.Count > 0;
                _entries.Clear();
            }
            if (had) _forceWrite = true;
        }
        _saver.WriteNow();
    }

    internal static string FormatDisplay(IReadOnlyList<ClauseSegment> clauses) =>
        clauses.Count == 1 ? clauses[0].Text + SingleClauseSuffix : string.Join(MultiClauseSeparator, clauses.Select(c => c.Text));

    internal static bool IsValidReadingChar(char c) =>
        KanaChars.IsHiraganaOrLongMark(c) || KanaChars.IsKatakana(c) || char.IsAsciiDigit(c);

    private static bool IsValidClauses(IReadOnlyList<(string Reading, string Text)> clauses, out string spanReading)
    {
        spanReading = "";
        if (clauses.Count is < 1 or > MaxClausesPerEntry) return false;
        var sb = new System.Text.StringBuilder();
        foreach (var (reading, text) in clauses)
        {
            if (string.IsNullOrEmpty(reading) || string.IsNullOrEmpty(text)) return false;
            if (!reading.All(IsValidReadingChar) || StaleWords.IsStale(reading, text)) return false;
            sb.Append(reading);
        }
        spanReading = sb.ToString();
        return spanReading.Length is >= MinReadingLength and <= MaxReadingLength;
    }

    private void Reload()
    {
        _stamp.Synced();
        if (Load(_path, _stamp) is not { } loaded) return;
        lock (_gate) _entries = loaded;
    }

    private static Dictionary<string, BoundaryEntry>? Load(string? path, FileStamp stamp)
    {
        var entries = new Dictionary<string, BoundaryEntry>(StringComparer.Ordinal);
        var read = Config.DataFile.Load(path, "文節区切りの学習データ", content =>
        {
            var loaded = JsonSerializer.Deserialize(content, LearningJsonContext.Default.ClauseBoundaries);
            if (loaded is null) return;
            foreach (var (reading, entry) in loaded)
            {
                if (entry?.Clauses is null) continue;
                var pairs = entry.Clauses.Where(c => c is not null).Select(c => (c.Reading, c.Text)).ToList();
                if (pairs.Count == entry.Clauses.Count && IsValidClauses(pairs, out var joined) && joined == reading)
                    entries[reading] = entry;
            }
        }, stamp);
        return read == Config.DataFileRead.Loaded ? entries : null;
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
                lock (_gate) json = JsonSerializer.Serialize(_entries, LearningJsonContext.Default.ClauseBoundaries);
                Config.DataFile.Write(_path, temp => File.WriteAllText(temp, json));
                _forceWrite = false;
                _stamp.Synced();
            }
            return true;
        }
        catch (Exception ex) when (Config.DataFile.IsFileError(ex))
        {
            Diagnostics.Log.Warn($"文節区切りの学習データを保存できませんでした: {ex.Message}");
            return false;
        }
    }
}
