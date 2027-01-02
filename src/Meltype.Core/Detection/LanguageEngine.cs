// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using MeltCore.Conversion;
using MeltCore.Detection;
using MeltCore.Lexicon;
using MeltCore.Romaji;

namespace Meltype.Detection;

/// <summary>
/// 日英の区切りとかな漢字変換のエンジン (MeltCore)。どちらも同じ辞書 (meltype.dic) の語と重みで決めるので、判定と変換で 1 つを共有する。
/// </summary>
internal sealed class LanguageEngine
{
    /// <summary>辞書のファイルを指す環境変数 (開発・テスト用)。無ければ、プログラムの隣の <see cref="DictionaryName"/> を使う。</summary>
    private const string DictionaryVariable = "MELTYPE_DIC";
    private const string DictionaryName = "meltype.dic";

    /// <summary>同梱の meltype.dic を置いたフォルダーを伝える (macOS の Contents/Resources など、実行ファイルと別の場所にあるとき)。</summary>
    internal static void SetDictionaryDirectory(string directory)
    {
        if (string.IsNullOrEmpty(directory) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(DictionaryVariable))) return;
        var path = Path.Combine(directory, DictionaryName);
        if (File.Exists(path)) Environment.SetEnvironmentVariable(DictionaryVariable, path);
    }

    // 辞書はファイルをメモリに割り当てて読むだけで、書き換えない。プロセスで 1 つを共有する
    private static readonly Lazy<KanaKanjiConverter> Shared = new(() => new KanaKanjiConverter(SystemDictionary.Load(DictionaryPath())));

    public LanguageEngine(LanguageLexicon lexicon, RomajiConverter romaji)
    {
        Detector = new LanguageDetector(lexicon, romaji, Converter, UserWords);
        SurfaceCost = Converter.Dictionary.MinSurfaceCost;
    }

    public LanguageDetector Detector { get; }

    public KanaKanjiConverter Converter { get; } = Shared.Value;

    /// <summary>表層コスト参照デリゲート (キーごとに作り直さず 1 つを使い回す)。</summary>
    internal Func<string, int?> SurfaceCost { get; }

    /// <summary>ユーザー辞書の語。判定にも変換にも使う。</summary>
    public EngineUserWords UserWords { get; } = new();

    /// <summary>設定「ローマ字の表」と romaji.txt を重ねたローマ字の表。</summary>
    public static RomajiConverter LoadRomaji(string? userDictionaryDirectory, Config.RomajiTable table) =>
        new(MeltCore.Romaji.RomajiTable.CreateStandard(RomajiDetector.CustomSpellings(userDictionaryDirectory, table).Select(row => (row.Key, row.Value))));

    /// <summary>辞書の英単語と、ユーザー辞書のフォルダーの一覧 (english.txt・propernouns.txt・japanese.txt)。</summary>
    public static LanguageLexicon LoadLexicon(string? userDictionaryDirectory, RomajiConverter romaji) =>
        LanguageLexicon.Load(Shared.Value.Dictionary, romaji, userDictionaryDirectory);

    private static string DictionaryPath()
    {
        var path = Environment.GetEnvironmentVariable(DictionaryVariable) is { Length: > 0 } set ? set : Path.Combine(AppContext.BaseDirectory, DictionaryName);
        return File.Exists(path) ? path : throw new FileNotFoundException($"変換の辞書 ({DictionaryName}) がありません", path);
    }
}

/// <summary>ユーザー辞書の語の 1 つの形。WholeOnly なら、変換する読み全体がこの語のときだけ使う。</summary>
internal readonly record struct EngineUserWord(string Reading, ExtraWord Word, bool WholeOnly = false);

/// <summary>ユーザー辞書の語。語が変わったら丸ごと置き換える (<see cref="Replace"/>)。</summary>
internal sealed class EngineUserWords : IUserWords
{
    private sealed record Words(ILookup<string, ExtraWord> Anywhere, ILookup<string, ExtraWord> Whole, int LongestReading, HashSet<(string Reading, string Surface)> Unwanted, int Version);

    private volatile Words _words = Group([], [], version: 0);

    /// <summary>置き換えるたびに変わる (前の結果を使い回してよいかを見るのに使う)。</summary>
    public int Version => _words.Version;

    /// <param name="unwanted">変換に出さない、辞書の語。</param>
    public void Replace(IEnumerable<EngineUserWord> words, IEnumerable<(string Reading, string Surface)> unwanted) => _words = Group([.. words.Distinct()], [.. unwanted], _words.Version + 1);

    private static Words Group(IReadOnlyCollection<EngineUserWord> words, HashSet<(string Reading, string Surface)> unwanted, int version) => new(
        words.Where(w => !w.WholeOnly).ToLookup(w => w.Reading, w => w.Word), words.Where(w => w.WholeOnly).ToLookup(w => w.Reading, w => w.Word),
        words.Select(w => w.Reading.Length).DefaultIfEmpty().Max(), unwanted, version);

    /// <summary>読み whole の全体を変換するときの語。</summary>
    public IUserWords For(string whole) => _words.Whole.Contains(whole) ? new WithWhole(this, whole) : this;

    public int MaxExtraReadingLength => _words.LongestReading;

    public bool HasUnwanted => _words.Unwanted.Count > 0;

    public IEnumerable<ExtraWord> ExtraWords(string reading) => _words.Anywhere[reading];

    public bool IsUnwanted(ReadOnlySpan<char> reading, string surface) => _words.Unwanted is { Count: > 0 } unwanted && unwanted.Contains((reading.ToString(), surface));

    public bool IsRegistered(ReadOnlySpan<char> letters) => _words.LongestReading > 0 && letters.ToString() is var typed && (_words.Anywhere.Contains(typed) || _words.Whole.Contains(typed));

    private sealed class WithWhole(EngineUserWords words, string whole) : IUserWords
    {
        public int MaxExtraReadingLength => words.MaxExtraReadingLength;

        public bool HasUnwanted => words.HasUnwanted;

        public int Version => words.Version;

        public IEnumerable<ExtraWord> ExtraWords(string reading) => reading == whole ? words._words.Whole[reading].Concat(words.ExtraWords(reading)) : words.ExtraWords(reading);

        public bool IsUnwanted(ReadOnlySpan<char> reading, string surface) => words.IsUnwanted(reading, surface);

        public bool IsRegistered(ReadOnlySpan<char> letters) => words.IsRegistered(letters);
    }
}
