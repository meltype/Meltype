// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Libraries.Lexicon;

namespace Meltype.Dictionary;

/// <summary>
/// 変換候補の補助辞書 (読み → 候補)。語の辞書の語 (RARE の読みは変換エンジンが出せない活用する語などだけ) と絵文字を足す。
/// 組み込みの語の辞書 (dictionaries/words/)・絵文字の辞書 (dictionaries/special/emoji.txt・emoji-cldr.generated.txt) と、%LOCALAPPDATA%\Meltype\dictionaries\candidates.txt
/// (1 行に「読み 候補 候補 …」。# 以降はコメント)・%LOCALAPPDATA%\Meltype\dictionaries\emoji.txt (<see cref="AddTabText"/>) を読む。
/// 組み込み辞書はすべて読み取り専用の <see cref="PackedKeyTable"/> としてプロセスで一度だけ構築し、カタカナ表記と英語の綴りは初回参照時に構築する。
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "日本語入力の辞書を表す既存の公開名。コレクション型を表すものではない。")]
internal sealed class CandidateDictionary
{
    private static readonly Lazy<BuiltInData> SharedBuiltIn = new(LoadBuiltIn);

    private readonly BuiltInData _builtIn;
    private readonly Dictionary<string, List<string>> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _emoji = new(StringComparer.Ordinal);

    public CandidateDictionary() : this(BuiltInData.Empty) { }

    private CandidateDictionary(BuiltInData builtIn) => _builtIn = builtIn;

    public int Count =>
        _builtIn.Count +
        _entries.Keys.Count(k => !_builtIn.Contains(k)) +
        _emoji.Keys.Count(k => !_builtIn.Contains(k) && !_entries.ContainsKey(k));

    public static CandidateDictionary Load(string? userDirectory)
    {
        var dictionary = new CandidateDictionary(SharedBuiltIn.Value);
        Config.DataFile.LoadUserText(userDirectory, "emoji.txt", "ユーザーの絵文字辞書", dictionary.AddTabText);
        Config.DataFile.LoadUserText(userDirectory, "candidates.txt", "ユーザーの候補辞書", dictionary.AddText);
        return dictionary;
    }

    private static BuiltInData LoadBuiltIn()
    {
        // RARE でない読みは、Mozc のデータに渡す語も足し、読み全体を 1 つの文節にまとめる (Contains)。Mozc は短い読みを分ける
        // (ななひ → 七 + ひ・さんじょう → 三 + じょう) ので、Mozc のデータにある語でも、読み全体の語 (七柊・惨状) は Mozc の候補に出ない。
        // RARE の読み (分野の辞書の語) は、Mozc が出せない語 (活用する語など) だけを足し、
        // ほかは Mozc の候補の順 (同じ読みの Mozc の語より後ろ) で出す (#1650)。文節もまとめない: 読みが多く、
        // ふだんの文 (えかく → 絵|描く) が駅名 (永覚) に合わさる
        var table = new System.Text.StringBuilder();
        var wholeReadings = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in WordDictionary.EmbeddedNames) WordDictionary.AppendReadingTable(name, DictionarySource.Words, table, wholeReadings);
        var entries = PackedKeyTable.FromTabText(table.ToString());
        // 絵文字・顔文字 (手で書いた emoji.txt の後に、Unicode CLDR から作った emoji-cldr.generated.txt が並ぶ)
        table.Clear();
        foreach (var name in WordDictionary.EmojiNames) WordDictionary.AppendReadingTable(name, DictionarySource.Special, table, wholeReadings);
        var emoji = PackedKeyTable.FromTabText(table.ToString());
        // 英単語のカタカナ表記 (katakana-spellings.generated.txt) は初回参照時に構築する
        var katakana = new Lazy<PackedKeyTable>(() =>
            PackedKeyTable.FromSpaceText(DictionarySource.ReadEmbedded("katakana-spellings.generated.txt")));
        return new(entries, PackedWordSet.FromWords(wholeReadings), emoji, katakana, new(LoadEnglish));
    }

    /// <summary>
    /// カタカナ → 英語の綴りの表。手で書いた katakana-to-english.txt の後に、katakana-spellings.generated.txt を逆にした組を並べる。
    /// 逆にした組は 3 文字以上のカタカナだけ: 2 文字の読み (あい → eye) は、普段の日本語の語と重なる。2 文字の語 (バグ → bug) は katakana-to-english.txt に選んで書く。
    /// </summary>
    private static PackedKeyTable LoadEnglish()
    {
        var table = new System.Text.StringBuilder(DictionarySource.ReadEmbedded("katakana-to-english.txt")).Append('\n');
        foreach (var (_, line) in DictionarySource.ScanLinesWithoutComments(DictionarySource.ReadEmbedded("katakana-spellings.generated.txt")))
        {
            var fields = line.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            foreach (var katakana in fields.Skip(1).Where(k => k.Length >= 3)) table.Append(katakana).Append('\t').Append(fields[0]).Append('\n');
        }
        return PackedKeyTable.FromTabText(table.ToString());
    }

    public void AddText(string text)
    {
        foreach (var (_, line) in DictionarySource.ScanLinesWithoutComments(text))
        {
            string? reading = null;
            List<string>? list = null;
            var i = 0;
            while (i < line.Length)
            {
                while (i < line.Length && DictionarySource.IsSpaceSeparator(line[i])) i++;
                var start = i;
                while (i < line.Length && !DictionarySource.IsSpaceSeparator(line[i])) i++;
                if (i == start) break;
                var token = line[start..i].ToString();
                if (reading is null) reading = token;
                else AddUnique(list ??= GetOrCreate(_entries, reading), token);
            }
        }
    }

    /// <summary>
    /// ユーザーの絵文字・顔文字の辞書 (emoji.txt。1 行に「読み&lt;TAB&gt;候補&lt;TAB&gt;候補 …」)。顔文字には空白や # が入るので、区切りはタブだけ、コメントは行頭の # だけ。
    /// </summary>
    public void AddTabText(string text)
    {
        foreach (var (_, line) in DictionarySource.ScanDataLines(text))
        {
            string? reading = null;
            List<string>? list = null;
            foreach (var range in line.Split('\t'))
            {
                var field = line[range].Trim();
                if (field.IsEmpty) continue;
                var token = field.ToString();
                if (reading is null) reading = token;
                else AddUnique(list ??= GetOrCreate(_emoji, reading), token);
            }
        }
    }

    /// <summary>
    /// 読みそのものが辞書 (絵文字を含む) にあるか (先頭一致ではなく)。読み全体を 1 つの文節にまとめるのに使う。
    /// </summary>
    public bool Contains(string reading) =>
        _builtIn.WholeReadings.Contains(reading) || _entries.ContainsKey(reading) || _emoji.ContainsKey(reading);

    public void Add(string reading, IEnumerable<string> words)
    {
        var list = GetOrCreate(_entries, reading);
        foreach (var word in words) AddUnique(list, word);
    }

    private static List<string> GetOrCreate(Dictionary<string, List<string>> entries, string reading)
    {
        if (!entries.TryGetValue(reading, out var list))
        {
            list = [];
            entries[reading] = list;
        }
        return list;
    }

    private static void AddUnique(List<string> list, string word)
    {
        if (!list.Contains(word)) list.Add(word);
    }

    /// <summary>候補 (同音異義語などの後ろに絵文字・顔文字)。</summary>
    public IReadOnlyList<string> Lookup(string reading) =>
        LookupWords(reading).Concat(LookupEmoji(reading)).Distinct().ToList();

    /// <summary>絵文字・顔文字以外の候補 (語の辞書の語とユーザーの candidates.txt の語)。</summary>
    public IReadOnlyList<string> LookupWords(string reading) => Lookup(_builtIn.Entries, _entries, reading);

    /// <summary>英単語 (小文字) のカタカナ表記 (export → エクスポート)。無ければ空。</summary>
    public IReadOnlyList<string> KatakanaSpellings(string word) => _builtIn.Katakana.Value.Lookup(word);

    /// <summary>
    /// カタカナ語の英語の綴り (デプロイ → deploy)。無ければ空。語末の ー の有無 (サーバー・サーバ) は人によって違うので、両方で引く。
    /// ー を除いて 2 文字以下の語は両方で引かない (かれ (彼) に カレー の curry が出る)。
    /// </summary>
    public IReadOnlyList<string> EnglishSpellings(string katakana)
    {
        var words = new List<string>();
        var table = _builtIn.English.Value;
        table.AppendValues(katakana, words);
        var stem = katakana.EndsWith('ー') ? katakana[..^1] : katakana;
        if (stem.Length >= 3) table.AppendValues(stem.Length < katakana.Length ? stem : katakana + "ー", words);
        return words;
    }

    /// <summary>絵文字・顔文字の候補 (手で書いた emoji.txt の順 → CLDR の順)。</summary>
    public IReadOnlyList<string> LookupEmoji(string reading) => Lookup(_builtIn.Emoji, _emoji, reading);

    // 読みの全体が一致する語だけを引く。助詞の付いた文節 (りなっくすで) の語は、Mozc のデータに入れた語を Mozc が出す
    private static List<string> Lookup(PackedKeyTable builtIn, Dictionary<string, List<string>> extra, string reading)
    {
        var values = new List<string>();
        builtIn.AppendValues(reading, values);
        foreach (var word in extra.GetValueOrDefault(reading) ?? []) AddUnique(values, word);
        return values;
    }

    private sealed class BuiltInData(PackedKeyTable entries, PackedWordSet wholeReadings, PackedKeyTable emoji, Lazy<PackedKeyTable> katakana, Lazy<PackedKeyTable> english)
    {
        public static BuiltInData Empty { get; } = new(PackedKeyTable.Empty, PackedWordSet.Empty, PackedKeyTable.Empty, new(PackedKeyTable.Empty), new(PackedKeyTable.Empty));

        public PackedKeyTable Entries { get; } = entries;
        public PackedWordSet WholeReadings { get; } = wholeReadings;
        public PackedKeyTable Emoji { get; } = emoji;
        public Lazy<PackedKeyTable> Katakana { get; } = katakana;
        public Lazy<PackedKeyTable> English { get; } = english;
        public int Count { get; } = entries.Count + emoji.CountKeysNotIn(entries);

        public bool Contains(ReadOnlySpan<char> reading) => Entries.ContainsKey(reading) || Emoji.ContainsKey(reading);
    }
}
