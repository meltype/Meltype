// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Text.Json;
using Meltype.Config;

namespace Meltype.Learning;

/// <summary>
/// ユーザーが contexts.txt に書いた、文脈の手がかりで変換を選ぶ規則。
/// 形式は 1 行に「読み 候補 : 手がかり 手がかり …」。前後の文字列に手がかりが含まれていれば、その候補を最初にする
/// (気温 が近くにあれば あつい → 暑い、財布 なら かわ → 革)。
/// 同梱の手がかり (dictionaries/special/contexts.txt) は、変換の辞書の重みにしてあるので、ここでは読まない。ここの規則は
/// 変換エンジンの答えを必ず置き換えるので、同梱の分まで当てると、1 つの手がかりだけで正しい答えを変えてしまう (一 があれば あと → 後 で、あと一人 が 後一人 になる)。
/// </summary>
internal sealed class ContextRules
{
    private readonly Dictionary<string, List<(string Candidate, string[] Cues)>> _rules = new(StringComparer.Ordinal);
    private int _maxReadingLength;

    // 語の後ろに続く助詞・助動詞・活用語尾の頭の文字 (はし|を、あつい|ので、かく|けど、せんたく|してる)。
    // る・い・き・り などで始まる残りは語の続き (はし|る → 走る、かわ|いい、いし|き) なので補正しない。
    private const string EndingHeads = "をがはにでともへのやかなだけよねさしすせまたてぞぜわっじば";

    public int Count => _rules.Sum(r => r.Value.Count);

    /// <summary>読み reading (またはその接頭辞) に対する文脈ルールが存在するか。</summary>
    public bool HasRulesFor(string reading)
    {
        if (_rules.Count == 0 || reading.Length == 0) return false;
        var lookup = _rules.GetAlternateLookup<ReadOnlySpan<char>>();
        var max = Math.Min(reading.Length, _maxReadingLength);
        var span = reading.AsSpan();
        for (var length = max; length >= 1; length--)
        {
            if (lookup.ContainsKey(span[..length])) return true;
        }
        return false;
    }

    public static ContextRules Load(string? userDirectory)
    {
        var rules = new ContextRules();
        Config.DataFile.LoadUserText(userDirectory, "contexts.txt", "ユーザーの文脈辞書", rules.AddText);
        return rules;
    }

    public void AddText(string text)
    {
        foreach (var line in Libraries.Lexicon.DictionarySource.LinesWithoutComments(text))
        {
            var colon = line.IndexOf(':');
            if (colon < 0) continue;
            var head = line[..colon].Split([' ', '\t', '　'], StringSplitOptions.RemoveEmptyEntries);
            var cues = line[(colon + 1)..].Split([' ', '\t', '\r', '　'], StringSplitOptions.RemoveEmptyEntries);
            if (head.Length != 2 || cues.Length == 0) continue;
            if (!_rules.TryGetValue(head[0], out var list)) _rules[head[0]] = list = [];
            list.Add((head[1], cues));
            _maxReadingLength = Math.Max(_maxReadingLength, head[0].Length);
        }
    }

    /// <summary>
    /// 文節の読み (はしを) と変換エンジンの結果 (engineText: 橋を) に対して、前後の文字列 (surrounding) の手がかりに合う候補 (箸を) を返す。無ければ null。
    /// 辞書にある最長の先頭部分で探し、残り (を) はそのまま付ける。手がかりが多く当たった規則を優先する。
    /// 残りがあるときは、語の境界と活用を Meltype では判定せず、変換エンジンの結果で確かめる (issue #348)。
    /// 変換エンジンの結果が「先頭部分の語 + 残りのかな」になっていて、その語が先頭部分の読みそのものか同じ規則の候補であるときだけ置き換える。
    /// 隠して は かく の規則の候補ではないので 書くして に、変わった は かわ の規則の候補ではないので 川った に、確認 は にん で終わらないので 書くにん にしない。
    /// </summary>
    public string? Choose(string reading, string surrounding, string engineText)
    {
        if (_rules.Count == 0 || surrounding.Length == 0 || reading.Length == 0) return null;
        var lookup = _rules.GetAlternateLookup<ReadOnlySpan<char>>();
        var span = reading.AsSpan();
        for (var length = Math.Min(reading.Length, _maxReadingLength); length >= 1; length--)
        {
            var head = span[..length];
            if (!lookup.TryGetValue(head, out var list)) continue;
            var ending = span[length..];
            if (ending.Length > 0)
            {
                if (!EndingHeads.Contains(ending[0]) || !engineText.AsSpan().EndsWith(ending, StringComparison.Ordinal)) return null;
                var stem = engineText.AsSpan(0, engineText.Length - ending.Length);
                if (!stem.SequenceEqual(head))
                {
                    var matchesCandidate = false;
                    foreach (var rule in list)
                    {
                        if (stem.SequenceEqual(rule.Candidate)) { matchesCandidate = true; break; }
                    }
                    if (!matchesCandidate) return null;
                }
            }
            var bestCandidate = (string?)null;
            var bestHits = 0;
            foreach (var rule in list)
            {
                var hits = 0;
                foreach (var cue in rule.Cues)
                {
                    if (HasCue(surrounding, cue)) hits++;
                }
                if (hits > bestHits)
                {
                    bestHits = hits;
                    bestCandidate = rule.Candidate;
                }
            }
            return bestCandidate is not null ? string.Concat(bestCandidate, ending) : null;
        }
        return null;
    }

    /// <summary>
    /// 手がかりの端が英字なら、その端は英単語の境界でだけ当てる (ph を graph・php・iphone に当てない、AC を ACCESS に当てない)。
    /// かなや漢字の手がかりは部分一致のまま (蒸し → 蒸し暑い)。
    /// </summary>
    private static bool HasCue(string surrounding, string cue)
    {
        for (var at = surrounding.IndexOf(cue, StringComparison.Ordinal); at >= 0; at = surrounding.IndexOf(cue, at + 1, StringComparison.Ordinal))
        {
            var end = at + cue.Length;
            if (char.IsAsciiLetter(cue[0]) && at > 0 && char.IsAsciiLetter(surrounding[at - 1])) continue;
            if (char.IsAsciiLetter(cue[^1]) && end < surrounding.Length && char.IsAsciiLetter(surrounding[end])) continue;
            return true;
        }
        return false;
    }
}

/// <summary>
/// ユーザーが選び直した変換の記録 (Microsoft IME の学習と同じ)。次に同じ読みを変換したとき最初の候補にする。
/// %LOCALAPPDATA%\Meltype\conversions.json に「文節の読み → 選んだ文字列」だけを保存する。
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
    private bool _forceWrite;
    private (int Version, (string Reading, string Text, DateTime Used, int Order)[] Items)? _index;

    /// <summary>文脈の手がかり (語 + 助詞) と語のレア度に基づく共起学習テーブル。</summary>
    internal ContextualLearning Contextual { get; }

    /// <summary>Shift+←→ で直して確定した文節の区切り学習。</summary>
    internal ClauseBoundaryLearning Boundaries { get; }

    internal sealed class Entry
    {
        public string Text { get; set; } = "";
        public DateTime Used { get; set; }
    }

    /// <summary>
    /// 覚える読みか。1 文字のかな・英字 (き → 記) を覚えると、関係ない変換 (き + ごうとう) まで巻き込むので 2 文字以上だけ。
    /// ただし数字・記号の 1 文字 (1 → ①、( → （) は覚える (issue #672)。語の一部の数字は <see cref="IsPartOfWord"/> で除き、
    /// 英数字と一緒に打った記号は変換する側が打ったままにする (AnswerFixes.KeepTypedSymbols)。
    /// 読み込むときも同じ条件で選ぶ (違うと、覚えた 1 → ① が再起動で消える: issue #2267)。
    /// </summary>
    internal static bool IsLearnableReading(string reading) =>
        reading.Length >= 2 || reading.Length == 1 && reading[0] is < 'ぁ' or > 'ヿ' && !char.IsAsciiLetter(reading[0]);

    /// <summary>
    /// 数字だけの読み reading が、入力 input の語の一部か (第1位・1日・中1 の 1)。
    /// 数字だけを打って選んだ 1 → ① と、語の中の 1 は、読みが同じでも別の変換なので、語の中の数字は覚えず、覚えたものも使わない (issue #3005)。
    /// 覚える側と使う側の条件がずれないように、どちらもここで決める。
    /// </summary>
    internal static bool IsPartOfWord(string reading, string input) => reading.All(char.IsAsciiDigit) && input != reading;

    /// <summary>
    /// 前の版が覚えた記号だけの読み (？ ＊ ’ ” ￥) を、打った半角の読み (? * ' " \) にする。今の版は、記号を打った半角のまま読みにする。
    /// 読みに半角の記号があれば、今の版が覚えた読みなので変えない。
    /// </summary>
    internal static string TypedSymbolReading(string reading) =>
        reading.Length > 0 && reading.All(c => c is '’' or '”' or '￥' || c is >= '！' and <= '～' && !char.IsLetterOrDigit(c))
            ? string.Concat(reading.Select(c => c switch { '’' => '\'', '”' => '"', '￥' => '\\', _ => (char)(c - 0xFEE0) }))
            : reading;

    public ConversionHistory(string? path, LearningSaves? saves = null, TimeProvider? time = null)
    {
        _saver = new DeferredSaver(Write, saves);
        _path = path;
        _stamp = new FileStamp(path);
        _entries = new(StringComparer.Ordinal);
        Contextual = new ContextualLearning(ContextualPath(path), saves, time);
        Boundaries = new ClauseBoundaryLearning(BoundariesPath(path), saves, time);
        Reload();
    }

    private static string? ContextualPath(string? path) =>
        path is null ? null : Path.Combine(Path.GetDirectoryName(path) ?? "", "contextual-conversions.json");

    private static string? BoundariesPath(string? path) =>
        path is null ? null : Path.Combine(Path.GetDirectoryName(path) ?? "", "clause-boundaries.json");

    private static Dictionary<string, Entry>? Load(string? path, Config.FileStamp stamp)
    {
        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        var read = Config.DataFile.Load(path, "変換の学習データ", content =>
        {
            var loaded = JsonSerializer.Deserialize(content, LearningJsonContext.Default.Conversions);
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
        Contextual.Refresh();
        Boundaries.Refresh();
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
        get { lock (_gate) return _entries.Count + Contextual.Count + Boundaries.Count; }
    }

    public IReadOnlyList<(string Reading, string Text)>? GetBoundary(string reading) => Boundaries.Get(reading);

    public void RememberBoundary(IReadOnlyList<(string Reading, string Text)> clauses)
    {
        if (Boundaries.Remember(clauses)) lock (_gate) Version++;
    }

    public string? Get(string reading)
    {
        lock (_gate) return _entries.TryGetValue(reading, out var entry) ? entry.Text : null;
    }

    public bool HasContextualReading(string reading) => Contextual.HasReading(reading);

    public string? GetContextual(string reading, string preceding, string? engineText = null, string? following = null, Func<string, int?>? surfaceCost = null) =>
        Contextual.Choose(preceding, reading, engineText, following, surfaceCost);

    public IReadOnlyList<(string Text, double Score)> RankContextual(string reading, string preceding, string? engineText = null, string? following = null, Func<string, int?>? surfaceCost = null) =>
        Contextual.Rank(preceding, reading, engineText, following, surfaceCost);

    public string? Get(string reading, string? preceding, string? engineText = null, string? following = null, Func<string, int?>? surfaceCost = null) =>
        ((!string.IsNullOrEmpty(preceding) || !string.IsNullOrEmpty(following)) ? Contextual.Choose(preceding ?? "", reading, engineText, following, surfaceCost) : null) ?? Get(reading);

    public void Remember(string reading, string text, string? preceding = null, bool changed = true, string? following = null, Func<string, int?>? surfaceCost = null)
    {
        if (reading.Length == 0 || text.Length == 0 || StaleWords.IsStale(reading, text)) return;
        var contextualModified = (!string.IsNullOrEmpty(preceding) || !string.IsNullOrEmpty(following))
            && Contextual.Remember(preceding ?? "", reading, text, changed, following, surfaceCost);
        if (!changed)
        {
            if (contextualModified) lock (_gate) Version++;
            return;
        }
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
        var contextualRemoved = Contextual.Forget(reading);
        var boundaryRemoved = Boundaries.Forget(reading);
        bool removed;
        lock (_fileGate)
        {
            if (_path is not null && _stamp.Changed) Reload();
            lock (_gate)
            {
                removed = _entries.Remove(reading);
                if (removed || contextualRemoved || boundaryRemoved) Version++;
            }
            if (removed) _forceWrite = true;
        }
        if (removed) _saver.WriteNow();
    }

    /// <summary>一覧の 1 行 (文脈学習の "表記 (文脈)"、文節区切り学習の "文節1 | 文節2"、または通常の変換学習の表記) だけを削除する。</summary>
    public void Forget(string reading, string text)
    {
        if (Contextual.ForgetEntry(reading, text) || Boundaries.ForgetEntry(reading, text))
        {
            lock (_gate) Version++;
            return;
        }
        bool removed;
        lock (_fileGate)
        {
            if (_path is not null && _stamp.Changed) Reload();
            removed = false;
            lock (_gate)
            {
                if (_entries.TryGetValue(reading, out var entry) && entry.Text == text)
                {
                    _entries.Remove(reading);
                    removed = true;
                    Version++;
                }
            }
            if (removed) _forceWrite = true;
        }
        if (removed) _saver.WriteNow();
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
        List<(string Reading, string Text, DateTime Used)> items;
        lock (_gate) items = _entries.Select(e => (e.Key, e.Value.Text, e.Value.Used)).ToList();
        items.AddRange(Contextual.Entries());
        items.AddRange(Boundaries.Entries());
        return items.OrderByDescending(e => e.Used).ToList();
    }

    public void Clear()
    {
        Contextual.Clear();
        Boundaries.Clear();
        lock (_fileGate)
        {
            if (_path is not null && _stamp.Changed) Reload();
            lock (_gate)
            {
                _entries.Clear();
                Version++;
            }
            _forceWrite = true;
        }
        _saver.WriteNow();
    }

    /// <summary>sinceUtc 以後に覚えた (使った) 変換の読み (新しい順)。<see cref="CountSince"/> と <see cref="ForgetSince"/> は同じ一覧を使う。</summary>
    private List<string> RecentKeys(DateTime sinceUtc)
    {
        lock (_gate) return _entries.Where(e => e.Value.Used >= sinceUtc).Select(e => e.Key).ToList();
    }

    /// <summary>sinceUtc 以後に覚えた (使った) 変換の数 (<see cref="ForgetSince"/> で消える件数。削除前の確認に使う)。</summary>
    public int CountSince(DateTime sinceUtc) => RecentKeys(sinceUtc).Count + Contextual.CountSince(sinceUtc) + Boundaries.CountSince(sinceUtc);

    /// <summary>sinceUtc より後に覚えた (使った) 変換を忘れる (設定アプリの「最近の学習を消す」)。忘れた数を返す。</summary>
    public int ForgetSince(DateTime sinceUtc)
    {
        var contextualRemoved = Contextual.ForgetSince(sinceUtc);
        var boundaryRemoved = Boundaries.ForgetSince(sinceUtc);
        var extraRemoved = contextualRemoved + boundaryRemoved;
        int removedCount;
        lock (_fileGate)
        {
            if (_path is not null && _stamp.Changed) Reload();
            var recent = RecentKeys(sinceUtc);
            removedCount = recent.Count;
            if (removedCount == 0)
            {
                if (extraRemoved > 0) lock (_gate) Version++;
                return extraRemoved;
            }
            lock (_gate)
            {
                foreach (var reading in recent) _entries.Remove(reading);
                Version++;
            }
            _forceWrite = true;
        }
        _saver.WriteNow();
        return removedCount + extraRemoved;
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
                lock (_gate) json = JsonSerializer.Serialize(_entries, LearningJsonContext.Default.Conversions);
                Config.DataFile.Write(_path, temp => File.WriteAllText(temp, json));
                _forceWrite = false;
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
