// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Text.Json;
using System.Text.Json.Serialization;
using Meltype.Config;

namespace Meltype.Learning;

/// <summary>
/// ユーザーが選び直した変換の記録 (Microsoft IME の学習と同じ)。次に同じ読みを変換したとき最初の候補にする。
/// 「文節の読み → 選んだ文字列」だけを JSON で保存する。変換エンジン (conversions.json) と Meltype.Core (Core が足した候補を選んだもの) が、それぞれ 1 つずつ持つ。
/// </summary>
internal sealed class ConversionHistory
{
    private const int MaxEntries = 5000;
    private readonly string? _path;
    private Dictionary<string, Entry> _entries;
    // 保存 (DeferredSaver) はタイマーのスレッドで読むので取る
    private readonly object _gate = new();
    private readonly object _fileGate = new();
    private readonly DeferredSaver _saver;
    private readonly FileStamp _stamp;
    private (int Version, (string Reading, string Text, DateTime Used, int Order)[] Items)? _index;

    internal sealed class Entry
    {
        public string Text { get; set; } = "";
        public DateTime Used { get; set; }
    }

    /// <summary>
    /// 覚える読みか。1 文字のかな・英字 (き → 記) を覚えると、関係ない変換 (き + ごうとう) まで巻き込むので 2 文字以上だけ。
    /// ただし数字・記号の 1 文字 (1 → ①、( → （) は、かなの途中に巻き込まれないので覚える (issue #672)。
    /// 読み込むときも同じ条件で選ぶ (違うと、覚えた 1 → ① が再起動で消える: issue #2267)。
    /// </summary>
    internal static bool IsLearnableReading(string reading) =>
        reading.Length >= 2 || reading.Length == 1 && reading[0] is < 'ぁ' or > 'ヿ' && !char.IsAsciiLetter(reading[0]);

    /// <summary>
    /// 前の版が覚えた記号だけの読み (？ ＊ ’ ” ￥) を、打った半角の読み (? * ' " \) にする。今の版は、記号を打った半角のまま読みにする。
    /// 読みに半角の記号があれば、今の版が覚えた読みなので変えない。
    /// </summary>
    internal static string TypedSymbolReading(string reading) =>
        reading.Length > 0 && reading.All(c => c is '’' or '”' or '￥' || c is >= '！' and <= '～' && !char.IsLetterOrDigit(c))
            ? string.Concat(reading.Select(c => c switch { '’' => '\'', '”' => '"', '￥' => '\\', _ => (char)(c - 0xFEE0) }))
            : reading;

    public ConversionHistory(string? path, LearningSaves? saves = null)
    {
        _saver = new DeferredSaver(Write, saves);
        _path = path;
        _stamp = new FileStamp(path);
        _entries = new(StringComparer.Ordinal);
        Reload();
    }

    private static Dictionary<string, Entry>? Load(string? path, FileStamp stamp)
    {
        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        var read = Config.DataFile.Load(path, "変換の学習データ", content =>
        {
            var loaded = JsonSerializer.Deserialize(content, ConversionHistoryJsonContext.Default.Conversions);
            // 覚えない読み・日時や版から作る語 (StaleWords.IsStale) は、以前の版で覚えてしまったものも使わない。
            // 値・Text が null の読みは捨てる (手で書き換えたファイル・細工したバックアップ。System.Text.Json は辞書の値の null を拒まない)
            if (loaded is not null)
                foreach (var (reading, entry) in loaded)
                    if (entry?.Text is not null && IsLearnableReading(reading) && !StaleWords.IsStale(reading, entry.Text)) entries[TypedSymbolReading(reading)] = entry;
        }, stamp);
        return read == Config.DataFileRead.Loaded ? entries : null;
    }

    /// <summary>ほかのプロセス (設定アプリ) が conversions.json を書き換えていたら読み直す (<see cref="FileStamp"/>)。</summary>
    internal void Refresh()
    {
        lock (_fileGate)
        {
            if (_stamp.Changed) Reload();
        }
    }

    // _fileGate の中で呼ぶ。読む前に更新時刻を覚える (読んでいる間に書かれても、次にまた読み直す)
    private void Reload()
    {
        _stamp.Synced();
        // 読めなかったら前の中身のまま (Config.DataFile.Load)
        if (Load(_path, _stamp) is not { } entries) return;
        lock (_gate)
        {
            _entries = entries;
            Version++;
        }
    }

    /// <summary>学習した内容が変わるたびに増える (変換結果のキャッシュを捨てるため)。</summary>
    public int Version { get; private set; }

    public int Count
    {
        get { lock (_gate) return _entries.Count; }
    }

    public string? Get(string reading)
    {
        lock (_gate) return _entries.TryGetValue(reading, out var entry) ? entry.Text : null;
    }

    public void Remember(string reading, string text)
    {
        if (reading.Length == 0 || text.Length == 0 || StaleWords.IsStale(reading, text)) return;
        lock (_gate)
        {
            _entries[reading] = new Entry { Text = text, Used = DateTime.UtcNow };
            if (_entries.Count > MaxEntries)
            {
                foreach (var old in _entries.OrderBy(e => e.Value.Used).Take(_entries.Count - MaxEntries * 9 / 10).Select(e => e.Key).ToList())
                {
                    _entries.Remove(old);
                }
            }
            Version++;
        }
        _saver.Request();
    }

    public void Forget(string reading)
    {
        lock (_gate)
        {
            if (!_entries.Remove(reading)) return;
            Version++;
        }
        _saver.WriteNow();
    }

    /// <summary>
    /// 読みが moves に当たる記録を、使った日時のまま other に移す (学習データを変換エンジンと Meltype.Core に分けた版への移行)。
    /// 先に other を保存するので、途中で終わっても記録は消えない。
    /// </summary>
    internal void MoveTo(ConversionHistory other, Func<string, bool> moves)
    {
        List<KeyValuePair<string, Entry>> moved;
        lock (_gate)
        {
            moved = [.. _entries.Where(e => moves(e.Key))];
            if (moved.Count == 0) return;
            foreach (var entry in moved) _entries.Remove(entry.Key);
            Version++;
        }
        lock (other._gate)
        {
            foreach (var (reading, entry) in moved) other._entries[reading] = entry;
            other.Version++;
        }
        other._saver.WriteNow();
        _saver.WriteNow();
    }

    /// <summary>読みが prefix で始まり prefix より長い、学習した変換の語 (新しく使ったものから。Entries() から探すのと同じ順)。</summary>
    public IEnumerable<string> TextsStartingWith(string prefix)
    {
        (int Version, (string Reading, string Text, DateTime Used, int Order)[] Items) index;
        lock (_gate)
        {
            if (_index is not { } built || built.Version != Version)
            {
                var order = 0;
                var items = _entries.Select(e => (e.Key, e.Value.Text, e.Value.Used, order++)).ToArray();
                Array.Sort(items, (a, b) => string.CompareOrdinal(a.Key, b.Key));
                _index = built = (Version, items);
            }
            index = built;
        }
        var matches = new List<(string Text, DateTime Used, int Order)>();
        for (var i = LowerBound(index.Items, prefix); i < index.Items.Length && index.Items[i].Reading.StartsWith(prefix, StringComparison.Ordinal); i++)
        {
            if (index.Items[i].Reading.Length > prefix.Length) matches.Add((index.Items[i].Text, index.Items[i].Used, index.Items[i].Order));
        }
        return matches.OrderByDescending(m => m.Used).ThenBy(m => m.Order).Select(m => m.Text);
    }

    private static int LowerBound((string Reading, string Text, DateTime Used, int Order)[] items, string prefix)
    {
        int low = 0, high = items.Length;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (string.CompareOrdinal(items[middle].Reading, prefix) < 0) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    /// <summary>学習した変換 (読み → 選んだ語) の一覧 (新しく使ったものから)。設定の「学習した語」に出す。</summary>
    public IReadOnlyList<(string Reading, string Text, DateTime Used)> Entries()
    {
        lock (_gate) return _entries.OrderByDescending(e => e.Value.Used).Select(e => (e.Key, e.Value.Text, e.Value.Used)).ToList();
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            Version++;
        }
        _saver.WriteNow();
    }

    /// <summary>sinceUtc 以後に覚えた (使った) 変換の読み (新しい順)。<see cref="CountSince"/> と <see cref="ForgetSince"/> は同じ一覧を使う。</summary>
    private List<string> RecentKeys(DateTime sinceUtc)
    {
        lock (_gate) return _entries.Where(e => e.Value.Used >= sinceUtc).Select(e => e.Key).ToList();
    }

    /// <summary>sinceUtc 以後に覚えた (使った) 変換の数 (<see cref="ForgetSince"/> で消える件数。削除前の確認に使う)。</summary>
    public int CountSince(DateTime sinceUtc) => RecentKeys(sinceUtc).Count;

    /// <summary>sinceUtc より後に覚えた (使った) 変換を忘れる (設定アプリの「最近の学習を消す」)。忘れた数を返す。</summary>
    public int ForgetSince(DateTime sinceUtc)
    {
        var recent = RecentKeys(sinceUtc);
        if (recent.Count == 0) return 0;
        lock (_gate)
        {
            foreach (var reading in recent) _entries.Remove(reading);
            Version++;
        }
        _saver.WriteNow();
        return recent.Count;
    }

    private bool Write()
    {
        if (_path is null) return true;
        try
        {
            lock (_fileGate)
            {
                if (_stamp.Changed)
                {
                    Reload();
                    return true;
                }
                string json;
                lock (_gate) json = JsonSerializer.Serialize(_entries, ConversionHistoryJsonContext.Default.Conversions);
                Config.DataFile.Write(_path, temp => File.WriteAllText(temp, json));
                _stamp.Synced();
            }
            return true;
        }
        catch (Exception ex) when (Config.DataFile.IsFileError(ex))
        {
            Diagnostics.Log.Warn($"変換の学習データを保存できませんでした: {ex.Message}");
            return false;
        }
    }
}

[JsonSerializable(typeof(Dictionary<string, ConversionHistory.Entry>), TypeInfoPropertyName = "Conversions")]
internal sealed partial class ConversionHistoryJsonContext : JsonSerializerContext;
