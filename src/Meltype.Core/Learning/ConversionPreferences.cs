// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Text.Json;
using System.Text.Json.Serialization;
using Meltype.Config;

namespace Meltype.Learning;

/// <summary>
/// 文脈の手がかりで変換を選ぶ規則 (dictionaries/special/contexts.txt)。
/// 形式は 1 行に「読み 候補 : 手がかり 手がかり …」。前後の文字列に手がかりが含まれていれば、その候補を最初にする
/// (気温 が近くにあれば あつい → 暑い、財布 なら かわ → 革)。変換エンジンだけでは文脈を読み切れない語を補う。
/// </summary>
internal sealed class ContextRules
{
    private readonly Dictionary<string, List<(string Candidate, string[] Cues)>> _rules = new(StringComparer.Ordinal);

    // 語の後ろに続く助詞・助動詞・活用語尾の頭の文字 (はし|を、あつい|ので、かく|けど、せんたく|してる)。
    // る・い・き・り などで始まる残りは語の続き (はし|る → 走る、かわ|いい、いし|き) なので補正しない。
    private const string EndingHeads = "をがはにでともへのやかなだけよねさしすせまたてぞぜわっじば";

    public int Count => _rules.Sum(r => r.Value.Count);

    public static ContextRules Load(string? userDirectory)
    {
        var rules = new ContextRules();
        rules.AddText(Libraries.Lexicon.DictionarySource.ReadEmbedded("contexts.txt"));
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
        }
    }

    /// <summary>
    /// 文節の読み (はしを) と変換エンジンの結果 (engineText: 橋を) に対して、前後の文字列 (surrounding) の手がかりに合う候補 (箸を) を返す。無ければ null。
    /// 辞書にある最長の先頭部分で探し、残り (を) はそのまま付ける。手がかりが多く当たった規則を優先する。
    /// 残りがあるときは、語の境界と活用を Meltype では判定せず、変換エンジンに確かめる (issue #348)。
    /// 変換エンジンの結果が「先頭部分の語 + 残りのかな」になっていて、その語が先頭部分の読みの変換 (同じ規則の候補か、
    /// convertStem で先頭部分だけを変換した結果) であるときだけ置き換える。
    /// 隠して は かく の変換ではないので 書くして に、変わった は かわ の変換ではないので 川った に、確認 は にん で終わらないので 書くにん にしない。
    /// </summary>
    public string? Choose(string reading, string surrounding, string engineText, Func<string, string?> convertStem)
    {
        if (surrounding.Length == 0) return null;
        for (var length = reading.Length; length >= 1; length--)
        {
            var head = reading[..length];
            if (!_rules.TryGetValue(head, out var list)) continue;
            var ending = reading[length..];
            if (ending.Length > 0)
            {
                if (!EndingHeads.Contains(ending[0]) || !engineText.EndsWith(ending, StringComparison.Ordinal)) return null;
                var stem = engineText[..^ending.Length];
                if (stem != head && !list.Any(rule => rule.Candidate == stem) && convertStem(head) != stem) return null;
            }
            var best = list
                .Select(rule => (rule.Candidate, Hits: rule.Cues.Count(cue => HasCue(surrounding, cue))))
                .Where(r => r.Hits > 0)
                .OrderByDescending(r => r.Hits)
                .FirstOrDefault();
            return best.Hits > 0 ? best.Candidate + ending : null;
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

/// <summary>変換した文節が、入力全体か (き)、文の中の一部か (きをみる の き)。同じ読みでも、別々に学習する。</summary>
internal enum ConversionPlace
{
    Alone,
    InSentence,
}

/// <summary>
/// ユーザーが選び直した変換の記録 (Microsoft IME の学習と同じ)。次に同じ読みを、同じ所 (<see cref="ConversionPlace"/>) で変換したとき最初の候補にする。
/// %LOCALAPPDATA%\Meltype\conversions.json に「文節の読み → 選んだ文字列」だけを保存する。
/// </summary>
internal sealed class ConversionHistory
{
    private const int MaxEntries = 5000;
    private readonly string? _path;
    private Dictionary<string, Learned> _entries;
    // 保存 (DeferredSaver) はタイマーのスレッドで読むので取る
    private readonly object _gate = new();
    private readonly object _fileGate = new();
    private readonly DeferredSaver _saver;
    private readonly FileStamp _stamp;
    private (int Version, (string Reading, string Text, DateTime Used, int Order)[] Items)? _index;

    internal sealed record Entry(string Text, DateTime Used);

    /// <summary>1 つの読みの学習。Alone・InSentence の少なくとも 1 つがある。</summary>
    private sealed record Learned(Entry? Alone, Entry? InSentence)
    {
        /// <summary>一覧に出す学習。どちらの所でも同じ語なら 1 件にする。</summary>
        public IEnumerable<Entry> Listed => new[] { Alone, InSentence }.OfType<Entry>().GroupBy(e => e.Text, StringComparer.Ordinal).Select(g => g.MaxBy(e => e.Used)!);

        public DateTime Used => Listed.Max(e => e.Used);

        /// <summary>keep に合う学習だけを残したもの。無くなれば null。</summary>
        public Learned? Where(Func<Entry, bool> keep) =>
            new Learned(Alone is { } alone && keep(alone) ? alone : null, InSentence is { } inSentence && keep(inSentence) ? inSentence : null) is var left and not (null, null) ? left : null;
    }

    /// <summary>conversions.json の 1 つの読み。Text・Used は、選んだ所を分けずに覚えていた前のバージョンの形で、読むだけ。</summary>
    internal sealed class SavedReading
    {
        public Entry? Alone { get; set; }
        public Entry? InSentence { get; set; }

        // null も書き出す。前のバージョンは Text が null の読みを捨てるが、Text が無い読みは空の語として候補に出す
        public string? Text { get; set; }

        // 前のバージョンは null の日時を読めない
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DateTime? Used { get; set; }
    }

    /// <summary>読み reading の文節が、入力全体の読み input のどこにあるか。覚える側と使う側の条件がずれないように、どちらもここで決める。</summary>
    internal static ConversionPlace PlaceOf(string reading, string input) => reading == input ? ConversionPlace.Alone : ConversionPlace.InSentence;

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

    private static Dictionary<string, Learned>? Load(string? path, Config.FileStamp stamp)
    {
        var entries = new Dictionary<string, Learned>(StringComparer.Ordinal);
        var read = Config.DataFile.Load(path, "変換の学習データ", content =>
        {
            var loaded = JsonSerializer.Deserialize(content, LearningJsonContext.Default.Conversions);
            // 日時や版から作る語 (StaleWords.IsStale) は、以前の版で覚えてしまったものも使わない。
            // 値・Text が null の読みは捨てる (手で書き換えたファイル・細工したバックアップ。System.Text.Json は辞書の値の null を拒まない)
            if (loaded is not null)
                foreach (var (reading, saved) in loaded)
                    if (saved is not null && Parse(reading, saved).Where(e => e.Text is not null && !StaleWords.IsStale(reading, e.Text)) is { } learned) entries[TypedSymbolReading(reading)] = learned;
        }, stamp);
        return read == Config.DataFileRead.Loaded ? entries : null;
    }

    /// <summary>
    /// 前のバージョンが覚えた語は、選んだ所が分からないので、どちらの所でも使う。
    /// 1 文字の読みと数字だけの読みは、文の中で使うと別の語に当たる (1 → ① が 第①位: issue #3005) ので、単独で選んだものとして読む。
    /// </summary>
    private static Learned Parse(string reading, SavedReading saved)
    {
        if (saved.Text is null) return new(saved.Alone, saved.InSentence);
        var entry = new Entry(saved.Text, saved.Used ?? default);
        return new(entry, reading.Length == 1 || reading.All(char.IsAsciiDigit) ? null : entry);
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

    /// <summary><see cref="Entries"/> の件数。</summary>
    public int Count => Entries().Count;

    public string? Get(string reading, ConversionPlace place)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(reading, out var learned)) return null;
            return (place == ConversionPlace.Alone ? learned.Alone : learned.InSentence)?.Text;
        }
    }

    /// <summary>place で選んだ変換を覚える。</summary>
    public void Remember(string reading, string text, ConversionPlace place) =>
        Remember(reading, text, (learned, entry) => place == ConversionPlace.Alone ? learned with { Alone = entry } : learned with { InSentence = entry });

    /// <summary>どこで変換しても使う語 (固有名詞の表記: iphone) を覚える。</summary>
    public void Remember(string reading, string text) => Remember(reading, text, (_, entry) => new(entry, entry));

    private void Remember(string reading, string text, Func<Learned, Entry, Learned> with)
    {
        if (reading.Length == 0 || text.Length == 0 || StaleWords.IsStale(reading, text)) return;
        lock (_gate)
        {
            _entries[reading] = with(_entries.GetValueOrDefault(reading) ?? new(null, null), new Entry(text, DateTime.UtcNow));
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

    /// <summary>読み reading で text を選んだ学習を、どちらの所からも忘れる (<see cref="Entries"/> の 1 件)。</summary>
    public void Forget(string reading, string text) => Forget((r, e) => r == reading && e.Text == text);

    /// <summary>forgotten に合う学習を忘れる。忘れた数を、<see cref="Entries"/> の件数で返す。</summary>
    private int Forget(Func<string, Entry, bool> forgotten)
    {
        int count;
        lock (_gate)
        {
            count = Listed().Count(e => forgotten(e.Reading, e.Entry));
            if (count == 0) return 0;
            _entries = _entries.Select(e => (e.Key, Left: e.Value.Where(entry => !forgotten(e.Key, entry)))).Where(e => e.Left is not null).ToDictionary(e => e.Key, e => e.Left!, StringComparer.Ordinal);
            Version++;
        }
        _saver.WriteNow();
        return count;
    }

    // _gate の中で呼ぶ
    private IEnumerable<(string Reading, Entry Entry)> Listed() => _entries.SelectMany(e => e.Value.Listed.Select(entry => (e.Key, entry)));

    /// <summary>読みが prefix で始まり prefix より長い、学習した変換の語 (新しく使ったものから。Entries() から探すのと同じ順)。</summary>
    public IEnumerable<string> TextsStartingWith(string prefix)
    {
        (int Version, (string Reading, string Text, DateTime Used, int Order)[] Items) index;
        lock (_gate)
        {
            if (_index is not { } built || built.Version != Version)
            {
                var order = 0;
                var items = Listed().Select(e => (e.Reading, e.Entry.Text, e.Entry.Used, order++)).ToArray();
                Array.Sort(items, (a, b) => string.CompareOrdinal(a.Reading, b.Reading));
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
        lock (_gate) return Listed().OrderByDescending(e => e.Entry.Used).Select(e => (e.Reading, e.Entry.Text, e.Entry.Used)).ToList();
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

    /// <summary>sinceUtc 以後に覚えた (使った) 変換の数 (<see cref="ForgetSince"/> で消える件数。削除前の確認に使う)。</summary>
    public int CountSince(DateTime sinceUtc) => Entries().Count(e => e.Used >= sinceUtc);

    /// <summary>sinceUtc より後に覚えた (使った) 変換を忘れる (設定アプリの「最近の学習を消す」)。忘れた数を返す。</summary>
    public int ForgetSince(DateTime sinceUtc) => Forget((_, e) => e.Used >= sinceUtc);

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
                lock (_gate)
                    json = JsonSerializer.Serialize(_entries.ToDictionary(e => e.Key, e => new SavedReading { Alone = e.Value.Alone, InSentence = e.Value.InSentence }), LearningJsonContext.Default.Conversions);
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
