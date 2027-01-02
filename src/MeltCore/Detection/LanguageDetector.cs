// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
using MeltCore.Conversion;
using MeltCore.Lexicon;
using MeltCore.Romaji;

namespace MeltCore.Detection;

public enum SpanKind : byte
{
    Japanese,
    English,
    /// <summary>Digits and symbols: they take the style of the text around them.</summary>
    Literal,
    Space,
    /// <summary>Text that must stay exactly as typed (/command, $skill, @file, URLs, :emoji_code:).</summary>
    Verbatim,
}

public enum DetectionMode
{
    /// <summary>Decide per word (the default).</summary>
    Auto,
    /// <summary>Japanese unless a word starts with an upper case letter.</summary>
    JapaneseFirst,
    /// <summary>Every key is Japanese.</summary>
    JapaneseOnly,
}

public sealed class DetectionOptions
{
    public DetectionMode Mode { get; set; } = DetectionMode.Auto;
    /// <summary>"@ の後ろを英語にする": @name stays as typed.</summary>
    public bool AtSignVerbatim { get; set; } = true;
    /// <summary>Treat /command and $skill as verbatim.</summary>
    public bool CommandPrefixVerbatim { get; set; } = true;
    /// <summary>The text right before the composition, which the keys may go on with ("I " then "want").</summary>
    public string TextBefore { get; set; } = "";
    /// <summary>English follows the composition in the text (| is great).</summary>
    public bool BeforeEnglish { get; set; }
    /// <summary>Added to what every typed English word costs, to find the other ways to read the keys: below 0 for more English, above
    /// for less.</summary>
    public int EnglishBias { get; set; }
    /// <summary>The same for every ん typed with one n where the next key could go on with it (tanni: 単に or 単位).</summary>
    public int LoneNBias { get; set; }
}

/// <summary>A word of the typed keys: which of them it has, what it stands for, and what it costs alone.</summary>
public readonly record struct KeyWord(int Start, int End, SpanKind Kind, string Surface, int Cost)
{
    /// <summary>The keys n that are ん alone, though the table reads them together with the next key (nihonno → にほんの).</summary>
    public IReadOnlyList<int> LoneNs { get; init; } = [];
    /// <summary>The reading of a word that has typed letters in it (みとうjr), or null.</summary>
    public string? Reading { get; init; }
    /// <summary>- between two English words (lo-fi): the three are one word.</summary>
    public bool IsHyphen { get; init; }
    /// <summary>w for laughing (sugoiwww).</summary>
    public bool IsLaughter { get; init; }
    /// <summary>What the words up to this one cost together.</summary>
    public int Total { get; init; }
}

/// <summary>A way to read typed keys: its words in a row, and what they cost together.</summary>
public sealed record KeyReading(IReadOnlyList<KeyWord> Words, int Cost);

/// <summary>Remembered decisions: a word the user switched with 半角/全角 is read the same way next time.</summary>
public interface IDetectionMemory
{
    SpanKind? Lookup(ReadOnlySpan<char> lowerWord);

    /// <summary>Monotonically incremented whenever remembered decisions change.</summary>
    int Version => 0;
}

/// <summary>Splits typed keys into English words and Japanese romaji ("kyouhagoogledekensaku" → kyouha | google | dekensaku).
/// Every Japanese word of the dictionary that the keys spell and every English word go into one lattice, and the search of the
/// converter finds the cheapest way through it. An English word costs what its katakana word does and a little more, and has its
/// weights (ゲート and gate both go with 閉じる), so one set of numbers weighs both languages.</summary>
public sealed class LanguageDetector
{
    private readonly KanaKanjiConverter _converter;
    private readonly KeyVocabulary _words;

    public LanguageDetector(LanguageLexicon lexicon, RomajiConverter romaji, KanaKanjiConverter converter, IUserWords? extra = null)
    {
        _converter = converter;
        Romaji = romaji;
        _words = new KeyVocabulary(converter.Dictionary, lexicon, romaji, KeyConnections.For(converter.Dictionary, converter.English), extra);
    }

    public RomajiConverter Romaji { get; }

    [ThreadStatic]
    private static KeyLatticeScratch? t_scratch;

    /// <summary>Safe tail window (in keys) before the edit point for incremental long-sentence detection: exceeds LongestWord (40)
    /// and 3 content words of context.</summary>
    private const int TailWindow = 44;

    private readonly record struct OptionsKey(DetectionMode Mode, bool AtSignVerbatim, bool CommandPrefixVerbatim, string TextBefore, bool BeforeEnglish, int EnglishBias, int LoneNBias);

    private readonly record struct CachedWord(KeyWord Word, int CumulativeCost, int Lid, int Rid, uint Last, uint Content, bool IsEnglish, WordFlags Flags);

    private sealed record CachedReading(string Raw, OptionsKey Options, IDetectionMemory? Memory, int MemoryVersion, int UserWordsVersion, int CForK, CachedWord[] Words, IReadOnlyList<uint> BeforeContent);

    private volatile CachedReading? _last;

    private static int FirstTypedWord(List<KanaKanjiConverter.Node> path, int before)
    {
        // A path is in input order, so previously typed words form a prefix.
        int first = 0;
        while (first < path.Count && path[first].Begin < before) first++;
        return first;
    }

    /// <summary>The cheapest way to read the keys, word by word.</summary>
    public KeyReading ReadWords(string raw, DetectionOptions? options = null, IDetectionMemory? memory = null)
    {
        if (raw.Length == 0) return new KeyReading([], 0);
        options ??= new DetectionOptions();
        var optKey = new OptionsKey(options.Mode, options.AtSignVerbatim, options.CommandPrefixVerbatim, options.TextBefore, options.BeforeEnglish, options.EnglishBias, options.LoneNBias);
        var scratch = t_scratch ??= new KeyLatticeScratch();
        bool borrowed = !scratch.InUse;
        if (borrowed) scratch.InUse = true;
        try
        {
            var connections = _words.Connections;
            int hyphenId = connections.IdOf(KeyPos.EnglishHyphen);
            string text = options.TextBefore;
            int at = options.Mode == DetectionMode.Auto ? LastTyped(text) : text.Length;
            int before = text.Length - at;
            string fullRaw = before == 0 ? raw : text[at..] + raw;
            int cForK = KeyLattice.ComputeCForK(fullRaw);
            int memoryVer = memory?.Version ?? 0;
            int userVer = _words.Extra?.Version ?? 0;
            int tailWindow = Math.Max(TailWindow, (_words.Extra?.MaxExtraReadingLength ?? 0) * 2 + 16);

            // Incremental reuse for long sentences: keep a >= tailWindow overlap before the edit point,
            // only rebuilding KeyLattice and running Search on the suffix.
            if (options.Mode == DetectionMode.Auto && _last is { } prev
                && prev.Options == optKey && ReferenceEquals(prev.Memory, memory) && prev.MemoryVersion == memoryVer
                && prev.UserWordsVersion == userVer && prev.CForK == cForK
                && FindSplit(prev, raw, fullRaw, before, tailWindow, options) is var (splitIdx, splitPos) && splitIdx >= 0)
            {
                var splitWord = prev.Words[splitIdx];
                var content = CollectContent(prev, splitIdx);
                var prevNode = new KanaKanjiConverter.Node { Lid = splitWord.Lid, Rid = splitWord.Rid, Word = splitWord.Last, IsEnglish = splitWord.IsEnglish, Flags = splitWord.Flags };
                var follows = new TextBefore(prevNode, content);
                var keys = KeyLattice.Build(_words, fullRaw, before, false, options, memory, borrowed ? scratch : null, start: before + splitPos, cForKOverride: cForK);
                var ways = _converter.Search(keys, follows, 1);
                var suffixPath = ways[0].Words;
                int prefixCount = splitIdx + 1;
                var cached = new CachedWord[prefixCount + suffixPath.Count];
                Array.Copy(prev.Words, cached, prefixCount);
                var words = new KeyWord[cached.Length];
                for (int k = 0; k < prefixCount; k++) words[k] = prev.Words[k].Word;
                int baseCost = splitWord.CumulativeCost;
                for (int k = 0; k < suffixPath.Count; k++)
                {
                    var w = (KeyNode)suffixPath[k];
                    var kw = ToKeyWord(w, -splitPos, hyphenId) with { Total = baseCost + w.Total };
                    words[prefixCount + k] = kw;
                    cached[prefixCount + k] = new CachedWord(kw, baseCost + w.Total, w.Lid, w.Rid, w.Last, w.Content, w.IsEnglish, w.Flags);
                }
                _last = new CachedReading(raw, optKey, memory, memoryVer, userVer, cForK, cached, prev.BeforeContent);
                return new KeyReading(words, baseCost + ways[0].Cost);
            }

            var (fullWays, _, followsBefore) = WaysWithBefore(raw, options, memory, 1, borrowed ? scratch : null);
            var path = fullWays[0].Words;
            int first = FirstTypedWord(path, before);
            var resultWords = new KeyWord[path.Count - first];
            bool cacheable = options.Mode == DetectionMode.Auto && options.EnglishBias == 0 && options.LoneNBias == 0;
            var cachedFull = cacheable ? new CachedWord[resultWords.Length] : null;
            for (int k = 0; k < resultWords.Length; k++)
            {
                var w = (KeyNode)path[first + k];
                var kw = ToKeyWord(w, before, hyphenId);
                resultWords[k] = kw;
                if (cachedFull is not null) cachedFull[k] = new CachedWord(kw, w.Total, w.Lid, w.Rid, w.Last, w.Content, w.IsEnglish, w.Flags);
            }
            if (cachedFull is not null)
                _last = new CachedReading(raw, optKey, memory, memoryVer, userVer, cForK, cachedFull, followsBefore.Content);
            return new KeyReading(resultWords, fullWays[0].Cost);
        }
        finally
        {
            if (borrowed) scratch.Release();
        }
    }

    /// <summary>What the cheapest way to read the keys costs, for keys that nobody typed: the reading of the typed ones stays cached.</summary>
    internal int CostOf(string raw, IDetectionMemory? memory)
    {
        var scratch = t_scratch ??= new KeyLatticeScratch();
        bool borrowed = !scratch.InUse;
        if (borrowed) scratch.InUse = true;
        try
        {
            return Ways(raw, null, memory, 1, borrowed ? scratch : null).Ways[0].Cost;
        }
        finally
        {
            if (borrowed) scratch.Release();
        }
    }

    /// <summary>What readings cost, for keys that are all Japanese: much faster than <see cref="CostOf"/>.</summary>
    internal ReadingCosts ReadingCosts() => new(_converter.Dictionary, _words.Extra);

    internal int UserWordsVersion => _words.Extra?.Version ?? 0;

    /// <summary>英単語と単独の n のコストを変えて、同じ打鍵列の区切りをまとめて求める。</summary>
    public KeyReading[] ReadWordsBatch(string raw, DetectionOptions baseOptions, ReadOnlySpan<(int EnglishBias, int LoneNBias)> leans, IDetectionMemory? memory = null)
    {
        ArgumentNullException.ThrowIfNull(baseOptions);
        if (leans.Length == 0) return [];
        var results = new KeyReading[leans.Length];
        if (raw.Length == 0)
        {
            for (int i = 0; i < results.Length; i++) results[i] = new KeyReading([], 0);
            return results;
        }
        string text = baseOptions.TextBefore;
        int at = baseOptions.Mode == DetectionMode.Auto ? LastTyped(text) : text.Length;
        int before = text.Length - at;
        string keysRaw = before == 0 ? raw : text[at..] + raw;
        // FileName は英単語のコストをファイル名に転用するので、ピリオドを含むときは個別に組み立てる。
        if (baseOptions.Mode == DetectionMode.Auto && leans.Length >= 2 && !keysRaw.Contains('.'))
        {
            var scratch = t_scratch ??= new KeyLatticeScratch();
            bool borrowed = !scratch.InUse;
            if (borrowed) scratch.InUse = true;
            try
            {
                int hyphenId = _words.Connections.IdOf(KeyPos.EnglishHyphen);
                var followsBefore = _converter.After(text[..at]);
                var zeroOptions = WithLeans(baseOptions, 0, 0);
                var lat = KeyLattice.Build(_words, keysRaw, before, followsBefore.IsNothing, zeroOptions, memory, borrowed ? scratch : null);
                bool hasEng = false, hasLoneN = false;
                // In Auto mode only uncommitted keys enter Japanese spelling or receive an English bias.
                for (int pos = before; pos < lat.Reading.Length && !(hasEng && hasLoneN); pos++)
                {
                    var nodes = lat.BeginAt[pos];
                    for (int j = 0; j < nodes.Count; j++)
                    {
                        var kn = (KeyNode)nodes[j];
                        hasEng |= kn.Kind == SpanKind.English;
                        hasLoneN |= kn.LoneNCount != 0;
                        if (hasEng && hasLoneN) break;
                    }
                }
                int appliedEnglishBias = 0, appliedLoneNBias = 0;
                for (int i = 0; i < leans.Length; i++)
                {
                    int engBias = hasEng ? leans[i].EnglishBias : 0;
                    int loneNBias = hasLoneN ? leans[i].LoneNBias : 0;
                    int dup = -1;
                    for (int prev = 0; prev < i; prev++)
                    {
                        if (hasEng && leans[prev].EnglishBias != engBias || hasLoneN && leans[prev].LoneNBias != loneNBias) continue;
                        dup = prev;
                        break;
                    }
                    if (dup >= 0)
                    {
                        results[i] = results[dup];
                        continue;
                    }
                    int englishDelta = engBias - appliedEnglishBias;
                    int loneNDelta = loneNBias - appliedLoneNBias;
                    if (englishDelta != 0 || loneNDelta != 0)
                    {
                        for (int pos = before; pos < lat.Reading.Length; pos++)
                        {
                            var nodes = lat.BeginAt[pos];
                            for (int j = 0; j < nodes.Count; j++)
                            {
                                var kn = (KeyNode)nodes[j];
                                if (kn.Kind == SpanKind.English) kn.Cost += englishDelta;
                                if (kn.LoneNCount != 0 && loneNDelta != 0) AdjustLoneN(kn, loneNDelta);
                            }
                        }
                        appliedEnglishBias = engBias;
                        appliedLoneNBias = loneNBias;
                    }
                    var ways = _converter.Search(lat, followsBefore, 1);
                    var path = ways[0].Words;
                    int first = FirstTypedWord(path, before);
                    var resultWords = new KeyWord[path.Count - first];
                    for (int k = 0; k < resultWords.Length; k++)
                        resultWords[k] = ToKeyWord((KeyNode)path[first + k], before, hyphenId);
                    results[i] = new KeyReading(resultWords, ways[0].Cost);
                }
            }
            finally
            {
                if (borrowed) scratch.Release();
            }
            return results;
        }
        for (int i = 0; i < leans.Length; i++)
            results[i] = ReadWords(raw, WithLeans(baseOptions, leans[i].EnglishBias, leans[i].LoneNBias), memory);
        return results;
    }

    private void AdjustLoneN(KeyNode node, int delta)
    {
        int change = delta * node.LoneNCount;
        node.Cost += change;
        // 文頭の優遇は綴りのコストがちょうど 0 のときだけ。単独の n の加減で 0 になる場合もある。
        if (node.OpeningSpellingCost is not int old) return;
        int current = old + change;
        node.OpeningSpellingCost = current;
        if (old == 0 || current == 0)
            node.Cost += _words.Connections.AtStart(node.Lid, current == 0) - _words.Connections.AtStart(node.Lid, old == 0);
    }

    private static DetectionOptions WithLeans(DetectionOptions baseOptions, int englishBias, int loneNBias) => new()
    {
        Mode = baseOptions.Mode,
        AtSignVerbatim = baseOptions.AtSignVerbatim,
        CommandPrefixVerbatim = baseOptions.CommandPrefixVerbatim,
        TextBefore = baseOptions.TextBefore,
        BeforeEnglish = baseOptions.BeforeEnglish,
        EnglishBias = englishBias,
        LoneNBias = loneNBias,
    };

    private KeyWord ToKeyWord(KeyNode w, int offset, int hyphenId)
    {
        IReadOnlyList<int> loneNs;
        if (w.LoneNs.Count == 0) loneNs = [];
        else
        {
            var shifted = new int[w.LoneNs.Count];
            for (int m = 0; m < shifted.Length; m++) shifted[m] = w.LoneNs[m] - offset;
            loneNs = shifted;
        }
        string? reading = null;
        for (int m = 0; m < w.Reading.Length; m++)
            if (char.IsAsciiLetter(w.Reading[m])) { reading = w.Reading; break; }
        return new KeyWord(w.Begin - offset, w.End - offset, w.Kind, w.Surface, w.Cost)
        {
            LoneNs = loneNs,
            Reading = reading,
            IsHyphen = w.Lid == hyphenId,
            IsLaughter = w.Kind == SpanKind.English && w.Lid == _words.Laugh,
            Total = w.Total,
        };
    }

    private static (int Index, int Pos) FindSplit(CachedReading prev, string raw, string fullRaw, int before, int tailWindow, DetectionOptions options)
    {
        int common = raw.AsSpan().CommonPrefixLength(prev.Raw);
        int maxPos = common - tailWindow;
        if (maxPos <= 0) return (-1, 0);
        for (int i = prev.Words.Length - 2; i >= 0; i--)
        {
            var w = prev.Words[i].Word;
            if (w.End > maxPos || w.End <= 0) continue;
            var next = prev.Words[i + 1].Word;
            if (!((w.Kind == SpanKind.Japanese && next.Kind == SpanKind.Japanese) || w.Kind == SpanKind.Space)) continue;
            int fullPos = before + w.End;
            if (CrossesLongToken(fullRaw, before, fullPos, options)) continue;
            return (i, w.End);
        }
        return (-1, 0);
    }

    /// <summary>True when a space-delimited verbatim/domain/filename token starting before <paramref name="fullPos"/> extends past it.</summary>
    private static bool CrossesLongToken(string fullRaw, int before, int fullPos, DetectionOptions options)
    {
        if (fullPos <= before || fullRaw[fullPos - 1] == ' ') return false;
        int wordStart = fullRaw.LastIndexOf(' ', fullPos - 1) + 1;
        if (wordStart >= before)
        {
            if (VerbatimWords.EndOf(fullRaw, wordStart, fullRaw.Length, options) > fullPos) return true;
            if (VerbatimWords.RomajiDomain(fullRaw, wordStart, fullRaw.Length) is { End: var domainEnd } && domainEnd > fullPos) return true;
        }
        // An all-ASCII-letter filename (verylongfilename.txt) starting at wordStart (or at `before`) can also span across fullPos.
        int nameStart = Math.Max(wordStart, before);
        int dot = nameStart;
        while (dot < fullRaw.Length && char.IsAsciiLetter(fullRaw[dot])) dot++;
        if (dot >= fullPos && dot + 1 < fullRaw.Length && fullRaw[dot] == '.') return true;
        return false;
    }

    private static List<uint> CollectContent(CachedReading prev, int splitIdx)
    {
        var list = new List<uint>(3);
        for (int i = splitIdx; i >= 0 && list.Count < 3; i--)
            if (prev.Words[i].Content != 0) list.Add(prev.Words[i].Content);
        for (int i = prev.BeforeContent.Count - 1; i >= 0 && list.Count < 3; i--)
            if (prev.BeforeContent[i] != 0) list.Add(prev.BeforeContent[i]);
        list.Reverse();
        return list;
    }

    /// <summary>The cheapest ways to read the keys together with the ASCII text right before them (there is no → no; GitHub no →
    /// GitHub の), and how long that is.</summary>
    private (List<KanaKanjiConverter.FoundPath> Ways, int Before) Ways(string raw, DetectionOptions? options, IDetectionMemory? memory, int count, KeyLatticeScratch? scratch = null)
    {
        var (ways, before, _) = WaysWithBefore(raw, options, memory, count, scratch);
        return (ways, before);
    }

    private (List<KanaKanjiConverter.FoundPath> Ways, int Before, TextBefore Follows) WaysWithBefore(string raw, DetectionOptions? options, IDetectionMemory? memory, int count, KeyLatticeScratch? scratch = null)
    {
        options ??= new DetectionOptions();
        string text = options.TextBefore;
        int at = options.Mode == DetectionMode.Auto ? LastTyped(text) : text.Length, before = text.Length - at;
        var follows = _converter.After(text[..at]);
        var keys = KeyLattice.Build(_words, text[at..] + raw, before, follows.IsNothing, options, memory, scratch);
        return (_converter.Search(keys, follows, count), before, follows);
    }

    /// <summary>Where the ASCII text at the end of <paramref name="text"/> begins, or the last words of it.</summary>
    private static int LastTyped(string text)
    {
        const int Reach = 40;
        int at = text.Length;
        while (at > 0 && text[at - 1] is >= ' ' and <= '~') at--;
        if (text.Length - at <= Reach) return at;
        int space = text.IndexOf(' ', text.Length - Reach);
        return space < 0 ? text.Length : space + 1;
    }

    /// <summary>The cheapest ways to read the keys: what each costs, and its words with what each stands for and costs alone
    /// (DevTools explain).</summary>
    public IEnumerable<string> Explain(string raw, DetectionOptions? options = null, int count = 1)
    {
        var (ways, before) = Ways(raw, options, null, count);
        var keys = options?.TextBefore[^before..] + raw;
        return ways.Select(way => $"{way.Cost}: {string.Join("  ", way.Words.Cast<KeyNode>().Select(w => $"{keys[w.Begin..w.End]}:{w.Kind.ToString()[0]} {w.Surface} {w.Cost}"))}");
    }
}
