// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
using System.Buffers;
using MeltCore.Conversion;
using MeltCore.Lexicon;
using MeltCore.Romaji;
using MeltCore.Text;
using static MeltCore.Conversion.KanaKanjiConverter;

namespace MeltCore.Detection;

/// <summary>A word of either language at some typed keys.</summary>
internal sealed class KeyNode : Node
{
    public SpanKind Kind;
    // Most words are discarded before their written form is needed.
    public SystemDictionary? Dictionary;
    public UInt24 Written;
    public int ReadingIndex = -1;
    public int DictionaryCost;
    public string Reading = "";
    /// <summary>The keys n of it that are ん alone (<see cref="LangSpan.LoneNs"/>).</summary>
    public IReadOnlyList<int> LoneNs = [];

    // 未完の読みには打鍵位置を返さないが、探索のコストには単独の n が含まれる。
    public int LoneNCount;
    public int? OpeningSpellingCost;

    private string? _surface;

    internal override bool IsSurfaceMaterialized => _surface is not null;

    public override string Surface
    {
        get
        {
            if (_surface is not null) return _surface;
            if (Dictionary is null) return _surface = "";
            if (ReadingIndex >= 0)
            {
                Span<char> buf = stackalloc char[FrontCoded.Longest];
                int len = Dictionary.Readings.Read(ReadingIndex, buf);
                return _surface = Dictionary.Surface(Written, buf[..len]);
            }
            return _surface = Dictionary.Surface(Written, Reading);
        }
        set => _surface = value;
    }

    /// <summary>Resets all fields when reusing a pooled <see cref="KeyNode"/>.</summary>
    public override void Reset()
    {
        base.Reset();
        Kind = SpanKind.Japanese;
        Dictionary = null; Written = default; ReadingIndex = -1; DictionaryCost = 0; Reading = "";
        LoneNs = []; LoneNCount = 0; OpeningSpellingCost = null; _surface = null;
    }
}

/// <summary>Thread-local reusable buffers for <see cref="KeyLattice"/> so keystroke detection allocates near-zero GC garbage.</summary>
internal sealed class KeyLatticeScratch
{
    private const int MaxRetainedNodes = 1024;
    public bool InUse;
    public List<Node>[] Begin = [];
    public List<Node>[] End = [];
    public (bool Known, RomajiUnit? Unit)[] Units = [];
    public char[] KanaBuf = new char[64];
    public KeyNode[] Pool = [];
    public int UsedNodes;
    public int UsedLength;

    public void Prepare(int rawLength)
    {
        int slots = rawLength + 1;
        if (Begin.Length < slots)
        {
            int old = Begin.Length;
            int next = Math.Max(slots, old == 0 ? 64 : old * 2);
            Array.Resize(ref Begin, next);
            Array.Resize(ref End, next);
            for (int i = old; i < next; i++) (Begin[i], End[i]) = ([], []);
        }
        if (Units.Length < rawLength) Units = new (bool, RomajiUnit?)[Math.Max(rawLength, Units.Length == 0 ? 64 : Units.Length * 2)];
        Array.Clear(Units, 0, rawLength);
        UsedNodes = 0;
        UsedLength = slots;
    }

    public KeyNode Rent()
    {
        if (UsedNodes >= Pool.Length)
            Array.Resize(ref Pool, Pool.Length == 0 ? 256 : Pool.Length * 2);
        var node = Pool[UsedNodes] ??= new KeyNode();
        UsedNodes++;
        return node;
    }

    public void Release()
    {
        for (int i = 0; i < UsedLength; i++) { Begin[i].Clear(); End[i].Clear(); }
        for (int i = 0; i < UsedNodes; i++) Pool[i].Reset();
        if (Pool.Length > MaxRetainedNodes) Array.Resize(ref Pool, MaxRetainedNodes);
        if (Begin.Length > MaxRetainedNodes)
        {
            Begin = [];
            End = [];
            Units = [];
        }
        UsedNodes = 0;
        UsedLength = 0;
        InUse = false;
    }
}

/// <summary>What the words of typed keys are taken from.</summary>
internal sealed record KeyVocabulary(SystemDictionary Dictionary, LanguageLexicon Lexicon, RomajiConverter Romaji,
    KeyConnections Connections, IUserWords? Extra)
{
    public int Noun { get; } = Dictionary.Pos.FindFirst("名詞,一般");
    public int Number { get; } = Dictionary.Pos.FindFirst("名詞,数");
    public int Counter { get; } = Dictionary.Pos.FindFirst("名詞,接尾,助数詞");
    public int Symbol { get; } = Dictionary.Pos.FindFirst("記号,一般");
    public int Comma { get; } = Dictionary.Pos.FindFirst("記号,読点,*,*,*,*,、");
    public int Laugh { get; } = Dictionary.Pos.SentenceEnd("!");
    public int Open { get; } = Dictionary.Pos.FindFirst("記号,括弧開");
    public int Close { get; } = Dictionary.Pos.FindFirst("記号,括弧閉");
}

/// <summary>Lays out every word of either language that typed keys can be. All costs are in the units of the dictionary (500 for a
/// factor of e); those here were fitted to sentences typed with and without English words in them (docs/DEVELOPMENT.md).</summary>
internal ref struct KeyLattice
{
    /// <summary>What an English word that is in no list costs more than its letters, and one that begins with a capital. The names of
    /// files and domains are often in no list.</summary>
    private const int Unknown = 3800, UnknownName = 2800, UnknownFileName = 1000;
    /// <summary>Evidence for a technical word in Latin letters.</summary>
    private const int TechnicalWordBonus = 1800;
    /// <summary>What a file name ends in without the name (拡張子は.json), more than its word: right after a predicate the period ends
    /// the sentence instead (できました。jsonも).</summary>
    private const int EndingAlone = 1850;
    /// <summary>Letters and digits in one word (k8s), and each of them; a number with one letter after it (4o, iPhone16e).</summary>
    private const int Alphanumeric = 2900, AlphanumericCharacter = 3200, Model = 6500;
    /// <summary>A word in capitals, however long; a single one (Tシャツ).</summary>
    private const int Acronym = 6000, OneCapital = 3300;
    /// <summary>A known word that begins with a capital, one with capitals inside where the lists have none, and a word whose
    /// internal capitals match its canonical proper-noun spelling (iPhone, GitHub, TypeScript).</summary>
    private const int Capitalized = 600, MixedCase = 3300, MixedCaseMatch = 2500;
    /// <summary>A Japanese name in Latin letters (Takahashi), more than the name in Japanese.</summary>
    private const int LatinName = 2000;
    /// <summary>What a word of no list costs more when its last letters can be the first of a kana (midium): that is how most keys look on
    /// the way to the next kana (arigat).</summary>
    private const int MaybeUnfinished = 2000;
    /// <summary>One small letter as a word, and w for laughing.</summary>
    private const int OneLetter = 6100, Laugh = 500;
    /// <summary>How much less a listed English word costs that is all there is: Japanese goes on more often, and few of the words that people
    /// convert one by one are also English.</summary>
    private const int Alone = 550;
    /// <summary>What a word of no list costs more than its letters in English text.</summary>
    private const int UnknownInEnglishText = 2400;
    /// <summary>How much less it costs that a text begins with English than that English begins inside of it. One word is no text yet.</summary>
    private const int TextAtStart = 2100;
    /// <summary>A word in -ing whose g is left out (rockin').</summary>
    private const int FormOfSpeech = 1000;
    /// <summary>A unit after a number; a name with symbols (C#).</summary>
    private const int Unit = 4700, SymbolName = 1000;
    /// <summary>A domain whose name is in no list, and each of its letters, which are any (youtu.be).</summary>
    private const int DomainName = 11000, DomainLetter = 1000;
    /// <summary>A capital that cuts a word in capitals, or that is inside Japanese.</summary>
    private const int StrayCapital = 10000;
    /// <summary>Keys that few use for Japanese: cy for ちゃ, x and l for small kana, v, and n' where n is ん by itself (don't).</summary>
    private const int CForT = 3000, SmallKana = 1600, V = 800, NeedlessApostrophe = 4000;
    /// <summary>c for か し く せ こ (cake, ice) is a habit of a few people, who then type all of them so. The cost is that of being one of
    /// them, which the c of the text share.</summary>
    private const int CForK = 5000;
    /// <summary>One n for ん before な or や, where the table wants two: about one in four types so.</summary>
    private const int LoneN = 700;
    /// <summary>ん typed xn: about one in five hundred types so. For nothing, xno would be ん and お, and for less than this, xnotoru ん and 劣る (#3117).</summary>
    private const int SpelledN = 3100;
    /// <summary>A symbol that is spelled with letters (zl → →, z. → …).</summary>
    private const int SpelledSymbol = 4000;
    /// <summary>A Japanese word that is in no list (ぶっぢずむ), and each kana of it. うぇ and すぁ are two.</summary>
    private const int UnknownJapanese = 3900, UnknownKana = 2300;
    /// <summary>The first letters of a kana at the end (kak), and a word that goes on, English (meetin) or Japanese (testsur, ぶっ飛ん), more than
    /// one that is complete. The keys are read the same while typing and after the last one: what is shown is what is committed.</summary>
    private const int UnfinishedKana = 4500, UnfinishedWord = 500, UnfinishedReading = 4000;
    /// <summary>A word that the user chose to have in English or in Japanese: every thousandth word of theirs or so. In English it also
    /// costs that much less than the Japanese noun.</summary>
    private const int ChosenEnglish = 3500, ChosenJapanese = 3000, ThanTheNoun = 1000;
    /// <summary>- as a sign and not as ー, and at the beginning of a word before letters (ls -la); ー that begins the text.</summary>
    private const int Hyphen = 3800, OptionHyphen = 2000, LongVowelAtStart = 5500;

    /// <summary>The longest words looked for, in letters and in kana.</summary>
    private const int LongestWord = 40, LongestReading = 24;

    /// <summary>Words that cost this much more than the cheapest of their reading are left out.</summary>
    private const int Dearer = 6000;
    /// <summary>Bound prefixes of length >= 4 that combine with another English word without a hyphen (protopedia, Kilohearts, Omnisphere).</summary>
    private static readonly HashSet<string> s_compoundPrefixes = new(StringComparer.Ordinal)
    {
        "kilo", "milli", "centi", "deci", "mega", "giga", "tera", "nano", "pico",
        "omni", "multi", "poly", "mono", "micro", "macro",
        "hyper", "ultra", "infra", "inter", "intra", "trans",
        "tele", "electro", "neuro", "cyber", "astro", "aero", "hydro", "thermo",
        "pseudo", "quasi", "semi", "proto", "spectra",
    };

    private static readonly int s_longestCompoundPrefix = s_compoundPrefixes.Max(prefix => prefix.Length);

    /// <summary>A 1-kana ichidan verb stem (出, い, ね) at the very end of input is unfinished, not a standalone clause-final word.</summary>
    private const int UnfinishedShortStem = 2500;

    /// <summary>A word that the weights know nothing about.</summary>
    private const uint NoWord = 1;

    private readonly KeyVocabulary _words;
    private readonly string _raw, _lower;
    /// <summary>Where the keys of the composition begin: those before it are typed already.</summary>
    private readonly int _typed;
    /// <summary>The keys begin a sentence.</summary>
    private readonly bool _isStart;
    private readonly DetectionOptions _options;
    private readonly IDetectionMemory? _memory;
    private readonly KeyLatticeScratch? _scratch;
    private readonly List<Node>[] _begin, _end;
    /// <summary>The kana that begins at each key, once asked for.</summary>
    private readonly (bool Known, RomajiUnit? Unit)[] _units;
    private char[] _kanaBuf;
    private int _romajiStart, _romajiEnd;
    /// <summary>Start index in <see cref="_raw"/> when building an incremental suffix slice, or 0 for the full input.</summary>
    private readonly int _offset;
    /// <summary>What each c for か し く せ こ costs in this text.</summary>
    private readonly int _cForK;
    // Pre-scanned character presence flags mirroring VerbatimWords.IsVerbatim, Alphanumerics, Domain/FileName, and RomajiSymbols triggers.
    private readonly bool _hasDot, _hasDigit, _hasVerbatimSpecial, _hasRomajiSymbolChar;

    private KeyLattice(KeyVocabulary words, string raw, int typed, bool isStart, DetectionOptions options, IDetectionMemory? memory, KeyLatticeScratch? scratch, int start, int? cForKOverride)
    {
        (_words, _raw, _lower, _typed, _isStart, _options, _memory, _scratch, _offset) = (words, raw, LowerAsciiOrInvariant(raw), typed, isStart, options, memory, scratch, start);
        int length = raw.Length - start;
        bool hasDot = false, hasDigit = false, hasVerbatimSpecial = false, hasRomajiSymbolChar = false;
        for (int i = 0; i < raw.Length; i++)
        {
            char ch = raw[i];
            if (ch == '.')
            {
                hasDot = true;
                hasVerbatimSpecial = true;
                hasRomajiSymbolChar = true;
            }
            else if ((uint)(ch - '0') <= '9' - '0')
            {
                hasDigit = true;
                hasRomajiSymbolChar = true;
            }
            else if (ch is '$' or '/' or '@' or ':' or '_' or '\\')
            {
                hasVerbatimSpecial = true;
                hasRomajiSymbolChar = true;
            }
            else if (!char.IsAsciiLetter(ch) && ch != '\'')
            {
                hasRomajiSymbolChar = true;
            }
        }
        (_hasDot, _hasDigit, _hasVerbatimSpecial, _hasRomajiSymbolChar) = (hasDot, hasDigit, hasVerbatimSpecial, hasRomajiSymbolChar);
        if (scratch is not null)
        {
            scratch.Prepare(length);
            (_begin, _end, _units, _kanaBuf) = (scratch.Begin, scratch.End, scratch.Units, scratch.KanaBuf);
        }
        else
        {
            (_begin, _end) = (new List<Node>[length + 1], new List<Node>[length + 1]);
            _units = new (bool, RomajiUnit?)[length];
            _kanaBuf = new char[LongestReading + 32];
            for (int i = 0; i <= length; i++) (_begin[i], _end[i]) = ([], []);
        }
        // who types ka, ku or ko does not have the habit
        _cForK = cForKOverride ?? ComputeCForK(_lower);
        for (int i = start; i < raw.Length; i++)
            if (i == start || _end[i - start].Count > 0) WordsAt(i);
    }

    private static string LowerAsciiOrInvariant(string raw)
    {
        var span = raw.AsSpan();
        return !span.ContainsAnyExceptInRange('\0', '\x7F') && !span.ContainsAnyInRange('A', 'Z')
            ? raw
            : raw.ToLowerInvariant();
    }

    internal static int ComputeCForK(ReadOnlySpan<char> text)
    {
        int cCount = 0;
        for (int k = 0; k < text.Length - 1; k++)
        {
            char rawA = text[k];
            char rawB = text[k + 1];
            char a = rawA < 0x80 ? (uint)(rawA - 'A') <= 'Z' - 'A' ? (char)(rawA | 0x20) : rawA : char.ToLowerInvariant(rawA);
            char b = rawB < 0x80 ? (uint)(rawB - 'A') <= 'Z' - 'A' ? (char)(rawB | 0x20) : rawB : char.ToLowerInvariant(rawB);
            if (a == 'k' && b is 'a' or 'u' or 'o') return CForK;
            if (a == 'c' && b is 'a' or 'i' or 'u' or 'e' or 'o') cCount++;
        }
        return CForK / Math.Max(1, cCount);
    }

    private KeyNode Rent() => _scratch is not null ? _scratch.Rent() : new KeyNode();

    /// <param name="typed">Where the keys of the composition begin in <paramref name="raw"/>: what is before them is typed already,
    /// and is only there to tell what goes on.</param>
    /// <param name="isStart">All of it begins a sentence.</param>
    public static Lattice Build(KeyVocabulary words, string raw, int typed, bool isStart, DetectionOptions options, IDetectionMemory? memory, KeyLatticeScratch? scratch = null, int start = 0, int? cForKOverride = null)
    {
        var keys = new KeyLattice(words, raw, typed, isStart, options, memory, scratch, start, cForKOverride);
        return new Lattice { Reading = start == 0 ? raw : raw[start..], BeginAt = keys._begin, EndAt = keys._end, Connect = words.Connections.CostFunc, Follows = options.BeforeEnglish ? words.Connections.IdOf(KeyPos.EnglishAfter) : 0 };
    }

    private char PrevChar(int i) => i > 0 ? _raw[i - 1] : '\0';

    private void Add(int start, int end, SpanKind kind, int pos, int cost, string surface = "", uint word = NoWord, uint content = 0)
    {
        var node = Rent();
        node.Begin = start; node.End = end; node.Kind = kind; node.Lid = pos; node.Rid = pos;
        node.Cost = cost; node.Surface = surface; node.Word = word; node.Content = content;
        node.IsEnglish = kind == SpanKind.English && word != NoWord;
        Add(node);
    }

    private void Add(int start, int end, SpanKind kind, KeyPos pos, int cost) => Add(start, end, kind, _words.Connections.IdOf(pos), cost);

    private void Add(KeyNode node)
    {
        if (node.Kind == SpanKind.English && node.Begin >= _typed) node.Cost += _options.EnglishBias;
        node.Begin -= _offset;
        node.End -= _offset;
        _begin[node.Begin].Add(node);
        _end[node.End].Add(node);
    }

    private void WordsAt(int i)
    {
        bool typed = i < _typed;
        int limit = typed ? _typed : _raw.Length;
        if (_options.Mode == DetectionMode.JapaneseOnly)
        {
            AllJapanese(i, limit);
            return;
        }
        char c = _raw[i];
        bool beginsJapanese = false;
        if (c == ' ')
        {
            Add(i, i + 1, SpanKind.Space, KeyPos.SpaceAfterEnglish, 0);
            Add(i, i + 1, SpanKind.Space, KeyPos.SpaceInEnglishText, 0);
            Add(i, i + 1, SpanKind.Space, KeyPos.SpaceAfterJapanese, 0);
        }
        else if (_hasVerbatimSpecial && VerbatimWords.EndOf(_raw, i, limit, _options) is var end and > 0 && (c != '/' || _options.CommandPrefixVerbatim || !IsAllKana(i, end)))
        {
            Add(i, end, SpanKind.Verbatim, KeyPos.English, 0);
        }
        else
        {
            if (Kana.IsKana(c) || Kana.IsKanji(c)) Add(i, EndOfKanaOrKanji(i, limit), SpanKind.Japanese, _words.Noun, 0);
            else if (char.IsAsciiDigit(c)) Number(i, limit);
            else if (!char.IsAsciiLetter(c)) Sign(i, limit);
            else if (_options.Mode != DetectionMode.Auto) Letters(i, limit);
            else
            {
                if (_hasDigit) Alphanumerics(i, limit);
                if (!typed)
                {
                    if (_hasRomajiSymbolChar) RomajiSymbols(i, limit);
                    beginsJapanese = JapaneseWords(i, limit);
                }
            }
            if (_options.Mode != DetectionMode.Auto) return;
            EnglishWords(i, limit, beginsJapanese);
            if (_hasDot)
            {
                Domain(i, limit);
                FileName(i, limit);
            }
        }
    }

    /// <summary>A domain that is romaji too (youtu.be): the end of one sentence and the next cost less when they are natural
    /// (すごく。もえ).</summary>
    private void Domain(int i, int limit)
    {
        if (VerbatimWords.RomajiDomain(_raw, i, limit) is not (var name, var end)) return;
        var word = _lower.AsSpan(name);
        Add(i, end, SpanKind.Verbatim, KeyPos.English, _words.Lexicon.Word(word, _words.Lexicon.Listed.Find(word), beforeHyphen: false).Cost ?? DomainName + DomainLetter * word.Length);
    }

    /// <summary>A word and what a file name or a domain ends in (memo.txt, konofairuha|main.py, memo.txt|nikaku). A typed word begins
    /// with such a name also when it is a Japanese one (kakeibo.csv), and all of it is one when the letters are any (tabelog.com).</summary>
    private void FileName(int i, int limit)
    {
        int dot = EndOfAsciiLetters(i, limit);
        // .NET in kore.NETde is a name by itself
        if (dot == i || dot + 1 >= limit || _raw[dot] != '.' || char.IsAsciiLetterLower(_raw[dot - 1]) && char.IsAsciiLetterUpper(_raw[dot + 1])) return;
        bool begins = i == _typed || VerbatimWords.IsWordStart(_raw, i);
        var nodes = _begin[i - _offset];
        int englishCost = int.MaxValue;
        bool hasParticleOrAux = false;
        for (int k = 0; k < nodes.Count; k++)
        {
            var n = (KeyNode)nodes[k];
            if (n.End != dot - _offset) continue;
            if (n.Kind == SpanKind.English && n.Cost < englishCost) englishCost = n.Cost;
            if (!begins && n.Dictionary is not null && _words.Dictionary.Pos.Kind(n.Lid) is PosKind.Particle or PosKind.AuxVerb) hasParticleOrAux = true;
        }
        // ha in kakutyousiha.json is no name
        if (!begins && (dot - i < 2 || hasParticleOrAux)) return;
        int? name = englishCost == int.MaxValue ? null : englishCost;
        // hai.pdfwookuru is no hai.pdf
        if (begins && Cheapest(i, dot, k => k is PosKind.Noun or PosKind.Interjection) is { Kind: PosKind.Noun } noun) name = Math.Min(name ?? int.MaxValue, noun.Cost);
        foreach (int end in VerbatimWords.EndsOfName(_raw, dot, limit))
        {
            bool goesOn = end < limit && char.IsAsciiLetter(_raw[end]);
            // test.sonoato, kyouha.hare: the next word
            if (goesOn && IsKanaTo(dot + 1, end, limit)) continue;
            int? cost = begins && !goesOn ? Math.Min(name ?? int.MaxValue, UnknownFileName + Spelling(i, dot)) : name;
            if (cost is { } c) AddFileName(i, end, begins, c);
        }
        // the other endings only make a name of an English word: those that are kana too, and what is in no list and no kana (Meltype.gcno)
        int stop = EndOfAsciiLetters(dot + 1, limit);
        if (englishCost == int.MaxValue) return;
        if (VerbatimWords.IsKanaEnding(_raw.AsSpan(dot + 1, stop - dot - 1))) AddFileName(i, stop, begins, englishCost);
        else if (!IsKanaTo(dot + 1, stop, limit)) AddFileName(i, stop, begins, englishCost + Spelling(dot + 1, stop));
    }

    private void AddFileName(int i, int end, bool begins, int cost)
    {
        var node = Rent();
        node.Begin = i; node.End = end; node.Kind = SpanKind.Verbatim;
        node.Lid = _words.Connections.IdOf(begins ? KeyPos.English : KeyPos.FileName);
        node.Rid = _words.Connections.IdOf(KeyPos.English);
        node.Cost = cost; node.Word = NoWord;
        Add(node);
    }

    /// <summary>The keys from <paramref name="start"/> are kana at least up to <paramref name="end"/>.</summary>
    private bool IsKanaTo(int start, int end, int limit)
    {
        while (start < end && UnitAt(start, limit) is { IsKana: true } unit) start = unit.RawEnd;
        return start >= end;
    }

    /// <summary>All letters among the keys are kana.</summary>
    private bool IsAllKana(int start, int end)
    {
        for (int at = start; at < end; at++)
        {
            int stop = EndOfAsciiLetters(at, end);
            if (!IsKanaTo(at, stop, end)) return false;
            at = stop;
        }
        return true;
    }

    /// <summary>What the letters cost as those of a word that is in no list.</summary>
    private int Spelling(int start, int end)
    {
        int state = LetterCosts.Start, cost = 0;
        for (int i = start; i < end; i++) cost += _words.Lexicon.Letters.Next(ref state, _lower[i]);
        return cost + _words.Lexicon.Letters.End(state);
    }

    private int EndOfAsciiLetters(int i, int limit)
    {
        while (i < limit && char.IsAsciiLetter(_raw[i])) i++;
        return i;
    }

    private int EndOfChar(int i, int limit, char target)
    {
        while (i < limit && _raw[i] == target) i++;
        return i;
    }

    private int EndOfRomajiKeys(int i, int limit)
    {
        if (!_hasRomajiSymbolChar) return limit;
        // The typed boundary can cut the same run at different places.
        if (i < _romajiStart || i >= _romajiEnd)
        {
            _romajiStart = i;
            while (i < _raw.Length && IsRomajiKey(_raw[i])) i++;
            _romajiEnd = i;
        }
        return Math.Min(_romajiEnd, limit);
    }

    private int EndOfKanaOrKanji(int i, int limit)
    {
        while (i < limit && (Kana.IsKana(_raw[i]) || Kana.IsKanji(_raw[i]))) i++;
        return i;
    }

    private int EndOfLetterOrHyphenOrApostrophe(int i, int limit)
    {
        while (i < limit && (char.IsAsciiLetter(_raw[i]) || _raw[i] is '-' or '\'')) i++;
        return i;
    }

    /// <summary>The words do not decide the language: letters stay as typed from a capital on.</summary>
    private void Letters(int i, int limit)
    {
        int end = EndOfLetterOrHyphenOrApostrophe(i, limit);
        if (char.IsAsciiLetterUpper(_raw[i]))
        {
            Add(i, end, SpanKind.English, KeyPos.English, 0);
            return;
        }
        AllJapanese(i, end);
        RomajiSymbols(i, limit);
    }

    /// <summary>Only Japanese words, and the keys that are no romaji one by one.</summary>
    private void AllJapanese(int i, int limit)
    {
        JapaneseWords(i, limit);
        if (_begin[i - _offset].Count == 0) Add(i, i + 1, SpanKind.Japanese, _words.Noun, UnknownJapanese + UnknownKana);
    }

    // ---------------------------------------------------------------- digits and symbols

    private void Number(int i, int limit)
    {
        int j = i;
        while (j < limit && (char.IsAsciiDigit(_raw[j]) || _raw[j] is '.' or ',' or ':' && j + 1 < limit && char.IsAsciiDigit(_raw[j + 1]))) j++;
        Add(i, j, SpanKind.Literal, _words.Number, 1500);
        if (_options.Mode == DetectionMode.Auto && j < limit && char.IsAsciiLetter(_raw[j]))
        {
            var node = Rent();
            node.Begin = i; node.End = j + 1; node.Kind = SpanKind.English;
            node.Lid = _words.Connections.IdOf(j + 1 == _raw.Length ? KeyPos.LastModel : KeyPos.Model);
            node.Rid = _words.Connections.IdOf(KeyPos.English);
            node.Cost = Model; node.Word = NoWord;
            Add(node);
        }
    }

    private void Sign(int i, int limit)
    {
        // an escape in text ("\n" in kaigyouha\ndesu): the backslash and one letter stay as typed
        if (_raw[i] == '\\' && i + 1 < limit && char.IsAsciiLetter(_raw[i + 1])) Add(i, i + 2, SpanKind.Verbatim, KeyPos.English, 0);
        bool typed = i < _typed;
        if (!typed && RomajiSymbols(i, limit)) return;
        // -- is one sign (--help), and so is ...
        int end = _raw[i] is '-' or '.' ? EndOfChar(i, limit, _raw[i]) : i + 1;
        var (pos, cost) = _raw[i] switch
        {
            // no text begins with 。
            '.' or '!' or '?' => (_words.Dictionary.Pos.SentenceEnd(_raw.AsSpan(i, end - i)), 500 + (i == 0 && _isStart && _raw[i] == '.' && end == 1 ? KeyConnections.LooseAffix : 0)),
            ',' => (_words.Comma, 500),
            '(' or '[' or '{' or '"' => (_words.Open, 500),
            ')' or ']' or '}' => (_words.Close, 500),
            '-' => (_words.Symbol, Hyphen),
            _ => (_words.Symbol, 2000),
        };
        Add(i, end, SpanKind.Literal, pos, cost);
        // English text goes on after it (Well, it depends.)
        if (_raw[i] is ',' or '.' or '!' or '?' or ':' or ';' && end < limit && _raw[end] == ' ') Add(i, end, SpanKind.Literal, KeyPos.SpaceInEnglishText, 500);
        // the ending of a file name by itself (.json); one that is kana too (.me) is the next sentence where there was one
        if (_raw[i] == '.')
            foreach (int stop in VerbatimWords.EndsOfName(_raw, i, limit))
                if (i == 0 && _isStart || !IsKanaTo(i + 1, stop, limit)) Add(i, stop, SpanKind.English, KeyPos.English, (_words.Lexicon.Word(_lower[(i + 1)..stop]).Cost ?? UnknownFileName + Spelling(i + 1, stop)) + EndingAlone);
        if (_raw[i] != '-') return;
        Add(i, i + 1, SpanKind.English, KeyPos.EnglishHyphen, 0);
        if (PrevChar(i) is var prev && (prev != '\0' ? prev == ' ' : _isStart))
        {
            var node = Rent();
            node.Begin = i; node.End = end; node.Kind = SpanKind.Literal;
            node.Lid = _words.Symbol; node.Rid = _words.Connections.IdOf(KeyPos.EnglishHyphen);
            node.Cost = OptionHyphen; node.Word = NoWord;
            Add(node);
        }
        // next to a digit it is no long vowel (10-20, -5)
        if (!typed && !(PrevChar(i) is var p && char.IsAsciiDigit(p) || i + 1 < limit && char.IsAsciiDigit(_raw[i + 1]))) JapaneseWords(i, limit);
    }

    /// <summary>Spellings of the romaji table with a symbol in them (z. is …, z/ is ・, and the user's own such as ; for っ). The long
    /// vowel, ~ and the apostrophe of n' are read elsewhere.</summary>
    private bool RomajiSymbols(int i, int limit)
    {
        if (!_hasRomajiSymbolChar) return false;
        int maxLen = Math.Min(_words.Romaji.Table.MaxInputLength, limit - i);
        if (_lower.AsSpan(i, maxLen).IndexOfAnyExcept(s_letters) < 0) return false;
        bool any = false;
        for (int length = maxLen; length >= 1; length--)
        {
            var spelling = _lower.AsSpan(i, length);
            if (spelling is "-" or "~" || spelling.IndexOfAnyExcept(s_letters) < 0 || !_words.Romaji.Table.Contains(spelling)) continue;
            Add(i, i + length, SpanKind.Japanese, _words.Symbol, spelling.IndexOfAnyInRange('a', 'z') < 0 ? 500 : SpelledSymbol);
            any = true;
        }
        return any;
    }

    private static readonly SearchValues<char> s_letters = SearchValues.Create("abcdefghijklmnopqrstuvwxyz'");

    // ---------------------------------------------------------------- English

    /// <summary>A word of letters and digits (k8s, i18n, gpt4o) ends at most two letters after a digit: more are the next word
    /// (k8sde → k8s + で).</summary>
    private void Alphanumerics(int i, int limit)
    {
        if (PrevChar(i) is var prev && char.IsAsciiLetterOrDigit(prev)) return;
        int digit = EndOfAsciiLetters(i, limit);
        for (int j = digit, letters = 3; j < limit && char.IsAsciiLetterOrDigit(_raw[j]); j++)
        {
            letters = char.IsAsciiDigit(_raw[j]) ? 0 : letters + 1;
            if (letters <= 2) Add(i, j + 1, SpanKind.English, KeyPos.English, Alphanumeric + AlphanumericCharacter * (j + 1 - i));
        }
    }

    /// <param name="beginsJapanese">A reading of the dictionary begins with the keys from here to the end.</param>
    private void EnglishWords(int i, int limit, bool beginsJapanese)
    {
        // from the first digit or symbol on only names with symbols (C#, .NET)
        bool all = char.IsAsciiLetter(_raw[i]);
        var lexicon = _words.Lexicon;
        var listed = lexicon.Listed.All;
        var mixed = _words.Dictionary.Readings.All;
        var letters = lexicon.Letters;
        char prev = PrevChar(i);
        bool typed = i < _typed, afterNumber = char.IsAsciiDigit(prev);
        // English text does not begin in the middle of letters
        bool text = prev == '\0' || !char.IsAsciiLetter(prev), afterHyphen = prev == '-';
        // up to where the letters are whole kana, how unusual they are, what they cost as the letters of a word, and how many are capitals
        int kana = i, unusual = 0, state = LetterCosts.Start, spelling = 0, capitals = 0;
        uint hWord = unchecked((2166136261u ^ 'n') * 16777619u), hContent = 2166136261u;
        var table = _words.Romaji.Table;
        bool denseDfa = table.HasDenseDfa;
        int prevKana = i, romajiState = 0;
        for (int j = i + 1; j <= Math.Min(limit, i + LongestWord); j++)
        {
            char c = _lower[j - 1];
            hWord = (hWord ^ c) * 16777619u;
            hContent = (hContent ^ c) * 16777619u;
            int firstLength = -1;
            if (listed.First < listed.End) listed = lexicon.Listed.GoingOnWith(listed, j - 1 - i, c, out firstLength);
            if (!typed && mixed.First < mixed.End) mixed = _words.Dictionary.Readings.GoingOnWith(mixed, j - 1 - i, c);
            int index = firstLength == j - i ? listed.First : -1;
            var marks = index < 0 ? EnglishMarks.None : lexicon.Marks(index);
            if ((marks & EnglishMarks.Symbols) != 0) Add(i, j, SpanKind.English, KeyPos.English, SymbolName);
            all &= char.IsAsciiLetter(c) || c == '\'';
            if (!all)
            {
                if (listed.First >= listed.End) return;
                prevKana = -1;
                continue;
            }
            if (c == '\'')
            {
                // the g of swinging left out
                if (_lower.AsSpan(i, j - 1 - i).EndsWith("in") && lexicon.Word(_lower[i..(j - 1)] + "g") is { Cost: not null } full) Add(i, j, SpanKind.English, KeyPos.English, full.Cost.Value + FormOfSpeech);
                prevKana = -1;
                continue;
            }
            spelling += letters.Next(ref state, c);
            // what is typed already is whole words
            if (typed && EndOfChar(j, limit, '\'') is var next && next < limit && char.IsAsciiLetter(_raw[next])) { prevKana = -1; continue; }
            if (char.IsAsciiLetterUpper(_raw[j - 1])) capitals++;
            for (; UnitAt(kana, limit) is { IsKana: true } unit && unit.RawEnd <= j; kana = unit.RawEnd) unusual += Unusual(kana, unit.RawEnd);

            var word = _lower.AsSpan(i, j - i);
            // what is typed already is English
            Kanas asKana;
            if (typed)
            {
                asKana = Kanas.None;
            }
            else if (!denseDfa)
            {
                asKana = KanasOf(kana, j);
            }
            else
            {
                if (prevKana != kana)
                {
                    prevKana = kana;
                    romajiState = 0;
                    for (int p = kana; p < j - 1 && romajiState >= 0; p++) romajiState = table.StepPrefix(romajiState, _lower[p]);
                }
                int len = j - kana;
                if (len == 0)
                {
                    asKana = Kanas.Whole;
                }
                else
                {
                    romajiState = table.StepPrefix(romajiState, c);
                    if (len == 1 && c == 'n') asKana = Kanas.Whole;
                    else if (romajiState < 0) asKana = Kanas.None;
                    else if (j == _raw.Length) asKana = table.IsPrefixState(romajiState) ? Kanas.Unfinished : Kanas.None;
                    else asKana = table.TryGetCompleteState(romajiState) ? Kanas.Whole : Kanas.None;
                }
            }
            bool isKana = asKana != Kanas.None;
            var chosen = _memory?.Lookup(word) ?? (lexicon.IsOwn(word) || _words.Extra?.IsRegistered(word) == true ? SpanKind.English : null);
            if (chosen == SpanKind.Japanese)
            {
                Add(i, j, SpanKind.Japanese, _words.Noun, ChosenJapanese, _words.Romaji.ToKana(word), word: 0);
                continue;
            }
            if (afterNumber && (marks & EnglishMarks.Unit) != 0) Add(i, j, SpanKind.English, _words.Counter, Unit);
            // the first key of a kana is no word by itself (wakatta, moki, kwo), except x: few spell kana with it, and の follows it (xnoatai)
            bool beginsKana = !typed && capitals == 0 && j < _raw.Length && _lower[j] is 'a' or 'i' or 'u' or 'e' or 'o';
            if (j == i + 1 && (beginsKana || !typed && capitals == 0 && c != 'x' && UnitAt(i, limit) is { IsKana: true } whole && whole.RawEnd > j)) continue;
            if (capitals == 0 && !beginsKana && word.IndexOfAnyExcept('w') < 0) Add(i, j, SpanKind.English, _words.Laugh, Laugh);
            bool mixedReading = !typed && j < limit && j - i >= 2 && mixed.First < mixed.End && j - i < LongestReading;
            bool compound = j < limit && char.IsAsciiLetter(_raw[j]) && word.Length >= 4
                && ((marks & EnglishMarks.Prefix) != 0 || word.Length <= s_longestCompoundPrefix && s_compoundPrefixes.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word))
                && (capitals == 0 || capitals == 1 && char.IsAsciiLetterUpper(_raw[i]) || capitals == j - i);
            bool unfinished = j == _raw.Length;
            // A lone letter and an unfinished word can have a cost even without a listing.
            if (index < 0 && chosen is null && capitals == 0 && asKana == Kanas.Whole && unusual == 0
                && j > i + 1 && !unfinished && !mixedReading && !compound) continue;
            var known = lexicon.Word(word, index, beforeHyphen: j < limit && _raw[j] == '-');
            // the last word may go on (meetin)
            if (unfinished && i == 0 && _isStart && index >= 0) known = known with { Cost = known.Cost - Alone };
            if (unfinished && !(isKana && beginsJapanese)) known = known.OrCheaper(lexicon.Cheapest(listed).Plus(UnfinishedWord));
            int unknown = spelling + (unfinished ? 0 : letters.End(state));
            int cost = EnglishCost(i, j, index, word, known.Cost, unknown, asKana, unusual > 0, capitals) ?? int.MaxValue;
            // Spelled ん (xn) before a/u/e (maxnano = まんあの, boxnaka = ぼんあか) competes with x-ending English + na-row;
            // keep x-ending English + ni and no (maxnishitara, fixnisuru, uxnohanasi) untouched: に and の follow English words all the time.
            if (cost != int.MaxValue && !typed && capitals == 0 && word[^1] == 'x' && j + 1 < limit && _lower[j] == 'n' && _lower[j + 1] is 'a' or 'u' or 'e')
                cost += SpelledN + 3500;
            if (cost != int.MaxValue && capitals == 0 && (marks & EnglishMarks.BeforeSuru) != 0 && IsSuruForm(j, limit, word))
                cost -= TechnicalWordBonus;
            // A technical term after another English word is unlikely to begin a Japanese particle (Docker node).
            if (cost != int.MaxValue && capitals == 0 && (marks & EnglishMarks.BeforeSuru) != 0 && i > 0 && _raw[i - 1] == ' ')
            {
                int start = i - 1;
                while (start > 0 && char.IsAsciiLetter(_raw[start - 1])) start--;
                if (i - 1 - start >= 3 && lexicon.Listed.Find(_lower.AsSpan(start, i - 1 - start)) >= 0) cost -= TechnicalWordBonus;
            }
            bool needsIds = cost != int.MaxValue || chosen == SpanKind.English || compound || known.InText is not null;
            if (!needsIds && !mixedReading) continue;
            var (id, content) = needsIds ? _words.Dictionary.English.IdsFast(index, hWord, hContent) : default;
            if (chosen == SpanKind.English)
            {
                // when nothing else is typed, the choice decides, also over particles (node, site)
                cost = Math.Min(cost, i == _typed && j == _raw.Length ? 0 : ChosenEnglish);
                if (isKana && Cheapest(i, j, k => k is PosKind.Noun or PosKind.ProperNoun) is { } japanese)
                    (cost, id, content) = (Math.Min(cost, japanese.Cost - ThanTheNoun), WordWeights.Id(japanese.Surface, 'n'), WordWeights.Id(japanese.Surface));
            }
            if (cost != int.MaxValue) Add(i, j, SpanKind.English, _words.Connections.IdOf(KeyPos.English), cost, "", id, content);
            // Dictionary entries whose reading starts with ASCII letters followed by kana (Windowsアプリ: windowsあぷり, iOSアプリ: iosあぷり)
            if (mixedReading)
            {
                int prefixLen = j - i;
                EnsureKanaCapacity(prefixLen);
                var prefix = _lower.AsSpan(i, prefixLen);
                prefix.CopyTo(_kanaBuf);
                bool hasAscii = prefix.ContainsAnyInRange('a', 'z');
                Spell(i, j, limit, prefixLen, mixed, 0, [], hasAscii);
            }
            // A bound prefix (proto, kilo, mega, omni) before another ASCII letter joins only an English word (protopedia, Kilohearts)
            if (compound)
            {
                int prefixCost = 4500 + (capitals == 1 ? Capitalized : 0);
                var node = Rent();
                node.Begin = i; node.End = j; node.Kind = SpanKind.English;
                node.Lid = _words.Connections.IdOf(KeyPos.English); node.Rid = _words.Connections.IdOf(KeyPos.EnglishPrefix);
                node.Cost = prefixCost; node.Word = id; node.Content = content; node.IsEnglish = true;
                Add(node);
            }
            if (cost == int.MaxValue && known.InText is null) continue;
            // it begins with A, not a: a alone is あ
            if (!text || i == 0 && j == 1 && capitals == 0) continue;
            cost = Math.Min(cost, known.InText ?? UnknownInEnglishText + unknown) - (i == 0 && _isStart && (j < _raw.Length ? !char.IsAsciiLetterOrDigit(_raw[j]) : _options.BeforeEnglish) ? TextAtStart : 0);
            Add(i, j, SpanKind.English, _words.Connections.IdOf(KeyPos.EnglishText), cost, "", id, content);
            if (afterHyphen)
            {
                var node = Rent();
                node.Begin = i; node.End = j; node.Kind = SpanKind.English;
                node.Lid = _words.Connections.IdOf(KeyPos.Hyphened); node.Rid = _words.Connections.IdOf(KeyPos.English);
                node.Cost = cost; node.Word = id; node.Content = content; node.IsEnglish = true;
                Add(node);
            }
        }
    }

    private enum Kanas { None, Whole, Unfinished }

    private bool IsSuruForm(int at, int limit, ReadOnlySpan<char> word)
    {
        if (at >= limit || UnitAt(at, limit) is not { IsKana: true } first || first.RawEnd >= limit ||
            UnitAt(first.RawEnd, limit) is not { IsKana: true } second) return false;
        if ((first.Text, second.Text) is not (("す", "る" or "れ") or ("し", "た" or "て" or "ま" or "な" or "よ" or "と" or "ろ") or ("さ", "れ") or ("せ", "ず"))) return false;
        // 焦らして is a Japanese verb, even though Jira + して is also possible.
        var dict = _words.Dictionary;
        Span<char> kana = stackalloc char[FrontCoded.Longest + 1];
        int length = _words.Romaji.ToKana(word, kana);
        if (length > FrontCoded.Longest) return true;
        // ので and ごと can precede する as Japanese grammatical words.
        int whole = dict.Readings.Find(kana[..length]);
        if (whole >= 0)
        {
            var (a, b) = dict.EntryRange(whole);
            for (int i = a; i < b; i++)
            {
                int lid = dict.Lid(i);
                if (dict.Cost(i) <= 1000 && (dict.Pos.Kind(lid) is PosKind.Particle or PosKind.Suffix || dict.Pos.IsNonIndependentNoun(lid))) return false;
            }
        }
        kana[length] = first.Text[0];
        int index = dict.Readings.Find(kana[..(length + 1)]);
        if (index < 0) return true;
        var (start, end) = dict.EntryRange(index);
        for (int i = start; i < end; i++)
            if (dict.Pos.Kind(dict.Lid(i)) == PosKind.Verb) return false;
        return true;
    }

    /// <summary>Whether the letters are kana when those from <paramref name="start"/> to <paramref name="end"/> are left after the last whole
    /// one: none are, or a last n, or at the end of the keys the first of a kana that is still to come.</summary>
    private Kanas KanasOf(int start, int end)
    {
        int length = end - start;
        if (length == 0 || length == 1 && _lower[start] == 'n') return Kanas.Whole;
        var table = _words.Romaji.Table;
        if (length > table.MaxInputLength) return Kanas.None;
        var rest = _lower.AsSpan(start, length);
        if (end == _raw.Length) return table.IsPrefix(rest) ? Kanas.Unfinished : Kanas.None;
        return table.TryGet(rest, out var rule) && rule.Remain.Length == 0 ? Kanas.Whole : Kanas.None;
    }

    /// <summary>What it costs that the letters are an English word, or null when nothing says so: small letters of no list that
    /// people type for Japanese.</summary>
    /// <param name="spelling">What the letters cost as those of a word that is in no list.</param>
    /// <param name="japanese">Whether the letters are kana.</param>
    /// <param name="unusual">Few type them for Japanese.</param>
    private int? EnglishCost(int i, int j, int index, ReadOnlySpan<char> lower, int? known, int spelling, Kanas japanese, bool unusual, int capitals)
    {
        int length = j - i, unknown = Unknown + spelling;
        if (length == 1 && capitals == 0) return OneLetter;
        if (capitals == 0) return japanese == Kanas.Whole && !unusual ? known : Math.Min(known ?? int.MaxValue, japanese == Kanas.Unfinished && !unusual ? unknown + MaybeUnfinished : unknown);
        var typed = _raw.AsSpan(i, length);
        if (capitals == length)
        {
            int cost = Math.Min(known ?? int.MaxValue, length == 1 ? OneCapital : Acronym);
            return j < _raw.Length && char.IsAsciiLetterUpper(_raw[j]) ? cost + StrayCapital : cost;
        }
        if (known is not null && typed.SequenceEqual(_words.Lexicon.ProperCase(index, lower)))
            return typed[1..].IndexOfAnyInRange('A', 'Z') >= 0 && !(capitals == length - 1 && capitals > 1 && i > 0 && char.IsAsciiLetter(_raw[i - 1]))
                ? Math.Max(0, known.Value - MixedCaseMatch) : known;
        // one small letter before an acronym (oRPC, iOS)
        if (capitals == length - 1 && capitals > 1 && char.IsAsciiLetterLower(typed[0]) && !(i > 0 && char.IsAsciiLetter(_raw[i - 1])) && !(j < _raw.Length && char.IsAsciiLetterUpper(_raw[j])))
            return Math.Min(known ?? int.MaxValue, Acronym);
        if (capitals > 1 || !char.IsAsciiLetterUpper(typed[0])) return known + MixedCase ?? unknown;
        int word = known + Capitalized ?? UnknownName + spelling;
        return japanese == Kanas.Whole && JapaneseName(i, j) is { } name ? Math.Min(word, name + LatinName) : word;
    }

    /// <summary>What the cheapest Japanese name of a person or a place costs that the letters spell, or null. In names long vowels are left
    /// out (Ryota is りょうた), and one n can be ん before any letter (Junichi).</summary>
    private int? JapaneseName(int start, int end)
    {
        int? best = null;
        SpellName(start, end, _words.Dictionary.Readings.All, 0, -1, ref best);
        return best;
    }

    private void SpellName(int at, int end, (int First, int End) readings, int length, int firstLength, ref int? best)
    {
        if (readings.First >= readings.End) return;
        if (at == end)
        {
            if (firstLength != length) return;
            var dict = _words.Dictionary;
            var (first, last) = dict.EntryRange(readings.First);
            for (int e = first; e < last && (best is null || dict.Cost(e) < best); e++)
                if (dict.Pos.IsProperPersonOrPlace(dict.Lid(e)) && !HasTitle(dict.Surface(e, dict.Readings[readings.First]))) best = dict.Cost(e);
            return;
        }
        if (_lower[at] == 'n')
            SpellName(at + 1, end, FollowedBy(readings, length, "ん", out int nLength), length + 1, nLength, ref best);
        if (UnitAt(at, _raw.Length) is not { IsKana: true } unit || unit.RawEnd > end) return;
        var next = FollowedBy(readings, length, unit.Text, out int nextLength);
        length += unit.Text.Length;
        SpellName(unit.RawEnd, end, next, length, nextLength, ref best);
        if (_lower[unit.RawEnd - 1] is 'o' or 'u')
            SpellName(unit.RawEnd, end, FollowedBy(next, length, "う", out int uLength), length + 1, uLength, ref best);

        // 田中さん is in the dictionary too, but is written Tanakaさん
        static bool HasTitle(string name)
        {
            for (int t = 0; t < s_titles.Length; t++)
                if (name.EndsWith(s_titles[t], StringComparison.Ordinal)) return true;
            return false;
        }
    }

    private static readonly string[] s_titles = ["さん", "ちゃん", "くん", "君"];

    /// <summary>The cheapest Japanese word that the keys can be.</summary>
    private (int Cost, string Surface, PosKind Kind)? Cheapest(int start, int end, Func<PosKind, bool> of)
    {
        var dict = _words.Dictionary;
        var pos = dict.Pos;
        KeyNode? best = null;
        int bestCost = int.MaxValue;
        var nodes = _begin[start - _offset];
        for (int k = 0; k < nodes.Count; k++)
        {
            var n = (KeyNode)nodes[k];
            if (n.End != end - _offset || n.Dictionary is null || !of(pos.Kind(n.Lid))) continue;
            int cost = n.DictionaryCost;
            if (cost < bestCost) (best, bestCost) = (n, cost);
        }
        return best is null ? null : (bestCost, best.Surface, pos.Kind(best.Lid));
    }

    // ---------------------------------------------------------------- Japanese

    private RomajiUnit? UnitAt(int at, int limit)
    {
        if (at >= limit) return null;
        ref var unit = ref _units[at - _offset];
        if (!unit.Known)
        {
            unit = (true, _words.Romaji.UnitAt(_lower.AsSpan(0, EndOfRomajiKeys(at, limit)), at));
            // the user's own table can have another symbol for the same keys
            if (!_options.ZArrows && unit.Unit is { Text: "←" or "↓" or "↑" or "→" }) unit.Unit = null;
        }
        return unit.Unit;
    }

    private static bool IsRomajiKey(char c) => char.IsAsciiLetter(c) || c is '-' or '\'';

    /// <returns>A reading of the dictionary begins with the keys from <paramref name="start"/> to the end.</returns>
    private bool JapaneseWords(int start, int limit)
    {
        int end = EndOfRomajiKeys(start, limit);
        if (UnitAt(start, limit) is not null) return Spell(start, start, end, 0, _words.Dictionary.Readings.All, 0, [], hasAsciiLetter: false);
        if (_lower.AsSpan(start, end - start) is "n") Add(start, end, SpanKind.Japanese, _words.Noun, 3000 + Unusual(start, end), "ん", word: 0);
        else if (end == _raw.Length)
            // with w after another consonant the kana goes on with a small one (ぐぁ), which few words have
            Add(start, end, SpanKind.Japanese, KeyPos.Unfinished, UnfinishedKana + (_lower[start] is 'x' or 'l' || end - start > 1 && _lower[end - 1] == 'w' ? SmallKana : 0) + (char.IsAsciiLetterUpper(_raw[start]) ? StrayCapital : 0));
        return true;
    }

    private void EnsureKanaCapacity(int needed)
    {
        if (needed <= _kanaBuf.Length) return;
        Array.Resize(ref _kanaBuf, Math.Max(needed, _kanaBuf.Length * 2));
        if (_scratch is not null) _scratch.KanaBuf = _kanaBuf;
    }

    /// <summary>Adds the words that begin at <paramref name="start"/> and are longer than <c>_kanaBuf[..kanaLen]</c>, which the keys up
    /// to <paramref name="at"/> spell.</summary>
    /// <param name="readings">The readings of the dictionary that begin with <c>_kanaBuf[..kanaLen]</c>.</param>
    /// <returns>One of them goes on to the last key.</returns>
    private bool Spell(int start, int at, int end, int kanaLen, (int First, int End) readings, int cost, IReadOnlyList<int> loneNs, bool hasAsciiLetter)
    {
        bool begins = false;
        while (kanaLen < LongestReading)
        {
            string more;
            int stop;
            var unitAt = UnitAt(at, end);
            // a reading with letters in it (みとうjr), but not the first key of a sound (the r of jra), which is a small letter (いってQ before wo)
            if (at < end && readings.First < readings.End && !(unitAt is { IsKana: true } sound && sound.RawEnd > at + 1 && !char.IsAsciiLetterUpper(_raw[at])) && _words.Dictionary.Readings.GoingOnWith(readings, kanaLen, _lower[at], out int typedLength) is var typed && typed.First < typed.End)
            {
                // one of letters and symbols alone is no Japanese word (-)
                bool hasKana = false;
                for (int k = 0; k < kanaLen; k++) if (Kana.IsKana(_kanaBuf[k])) { hasKana = true; break; }
                int nextLen = kanaLen + 1;
                EnsureKanaCapacity(nextLen);
                _kanaBuf[kanaLen] = _raw[at];
                bool nextHasAscii = hasAsciiLetter || char.IsAsciiLetter(_raw[at]);
                if (hasKana) Words(start, at + 1, _kanaBuf.AsSpan(0, nextLen), typed, typedLength, cost, loneNs, nextHasAscii);
                begins |= Spell(start, at + 1, end, nextLen, typed, cost, loneNs, nextHasAscii);
            }
            if (unitAt is { } unit)
            {
                if (!unit.IsKana) return begins;
                (more, stop) = (unit.Text, unit.RawEnd);
                if (CanBeLoneN(at, end, unit, _kanaBuf.AsSpan(0, kanaLen)))
                {
                    var n = FollowedBy(readings, kanaLen, "ん", out int nLength);
                    IReadOnlyList<int> with = [.. loneNs, at - _offset];
                    int alone = cost + LoneN + _options.LoneNBias;
                    int loneLen = kanaLen + 1;
                    EnsureKanaCapacity(loneLen);
                    _kanaBuf[kanaLen] = 'ん';
                    Words(start, at + 1, _kanaBuf.AsSpan(0, loneLen), n, nLength, alone, with, hasAsciiLetter);
                    begins |= Spell(start, at + 1, end, loneLen, n, alone, with, hasAsciiLetter);
                }
            }
            // a last n is ん
            else if (kanaLen > 0 && _lower.AsSpan(at, end - at) is "n") (more, stop) = ("ん", end);
            else
            {
                if (end == _raw.Length) Unfinished(start, at, kanaLen, readings, cost, loneNs.Count, hasAsciiLetter);
                return begins || readings.First < readings.End;
            }

            readings = FollowedBy(readings, kanaLen, more, out int firstLength);
            cost += Unusual(at, stop);
            bool first = kanaLen == 0;
            int newLen = kanaLen + more.Length;
            EnsureKanaCapacity(newLen);
            more.AsSpan().CopyTo(_kanaBuf.AsSpan(kanaLen));
            if (!hasAsciiLetter)
            {
                for (int k = 0; k < more.Length; k++)
                    if (char.IsAsciiLetter(more[k])) { hasAsciiLetter = true; break; }
            }
            kanaLen = newLen;
            bool any = Words(start, stop, _kanaBuf.AsSpan(0, kanaLen), readings, firstLength, cost, loneNs, hasAsciiLetter);
            if (first && !Kana.IsKana(more[0])) Add(start, stop, SpanKind.Japanese, _words.Symbol, SpelledSymbol);
            else if (first) UnknownKanaAt(start, stop, more, cost, any);
            if (readings.First >= readings.End && kanaLen >= Math.Max(_words.Lexicon.LongestJapanese, _words.Extra?.MaxExtraReadingLength ?? 0)) return begins;
            at = stop;
        }
        return begins;
    }

    /// <summary>The keys are a kana of a word in no list. None begins with a kana that only goes on with others (ん, っ, ょ), unless nothing
    /// else can be made of it.</summary>
    private void UnknownKanaAt(int start, int stop, string kana, int cost, bool known)
    {
        int unknown = _words.Connections.IdOf(KeyPos.UnknownKana);
        if (!known || !"ぁぃぅぇぉっゃゅょゎんー".Contains(kana[0]))
        {
            var n1 = Rent();
            n1.Begin = start; n1.End = stop; n1.Kind = SpanKind.Japanese; n1.Lid = _words.Noun; n1.Rid = unknown;
            n1.Cost = UnknownJapanese + UnknownKana * kana.Length + cost; n1.Surface = kana;
            Add(n1);
        }
        // A trailing small kana (ぃ in でぃ, ゃ in きゃ) forms one mora with the preceding kana rather than two independent morae
        int unitCost = kana.Length == 1 && "ぁぃぅぇぉゃゅょゎ".Contains(kana[0]) ? UnknownKana / 2 : UnknownKana * kana.Length;
        var n2 = Rent();
        n2.Begin = start; n2.End = stop; n2.Kind = SpanKind.Japanese; n2.Lid = unknown; n2.Rid = unknown;
        n2.Cost = unitCost + cost; n2.Surface = kana; n2.Word = NoWord;
        Add(n2);
    }

    /// <summary>The keys that are a kana each.</summary>
    private static readonly SearchValues<char> s_kanaKeys = SearchValues.Create("aiueon");

    /// <summary>The last word goes on after the last key (testsur|u).</summary>
    /// <param name="at">Where the letters begin that are no kana yet.</param>
    private void Unfinished(int start, int at, int length, (int First, int End) readings, int cost, int loneNCount, bool hasAsciiLetter)
    {
        var dict = _words.Dictionary;
        // small letters that are kana, too, are not letters before the word is whole (ak is あk of 秋, not that of A級)
        if (hasAsciiLetter && _kanaBuf.AsSpan(0, length).ContainsAny(s_kanaKeys)) return;
        // the letters of a word stay as typed (Ap of Aパターン is not あp)
        string reading = hasAsciiLetter ? string.Concat(_kanaBuf.AsSpan(0, length), _raw.AsSpan(at)) : "";
        if (at < _raw.Length)
            foreach (char next in _words.Romaji.Table.Beginnings(_lower.AsSpan(at))) AddLonger(start, cost, loneNCount, dict.Readings.GoingOnWith(readings, length, next), length + 1, reading);
        // more than one kana tells what the word is
        else if (length > 1) AddLonger(start, cost, loneNCount, readings, length, reading, requireLonger: true);
    }

    private void AddLonger(int start, int cost, int loneNCount, (int First, int End) range, int prefixLength, string reading, bool requireLonger = false)
    {
        var dict = _words.Dictionary;
        int best = CheapestUnfinished(dict, range, requireLonger ? prefixLength + 1 : prefixLength, prefixLength);
        if (best < 0) return;
        var word = dict.LoadEntry(best);
        int loose = start == 0 && _isStart ? _words.Connections.AtStart(word.Lid, opens: false) : 0;
        var node = Rent();
        node.Begin = start; node.End = _raw.Length; node.Kind = SpanKind.Japanese;
        node.Lid = word.Lid; node.Rid = _words.Connections.IdOf(KeyPos.Unfinished);
        node.Cost = word.Cost + cost + UnfinishedReading + loose; node.Word = NoWord; node.Reading = reading;
        node.LoneNCount = loneNCount;
        Add(node);
    }

    // A single dictionary per thread keeps 2048 entries within 24 KiB.
    private const int CacheSize = 2048;
    private readonly record struct UnfinishedEntry(int First, int End, int Best);
    [ThreadStatic] private static UnfinishedEntry[]? t_unfinished;
    [ThreadStatic] private static long t_unfinishedDictId;

    internal static int CheapestUnfinished(SystemDictionary dict, (int First, int End) range, int shortest, int prefixLength = 0)
    {
        int first = range.First, end = range.End;
        if (first >= end) return -1;
        // Only the exact prefix can be too short when one more character is required.
        if (shortest > prefixLength + 1)
        {
            int entry = -1, bestCost = int.MaxValue;
            var it = dict.Readings.EnumerateLengths(range);
            while (it.MoveNext(out int i, out int length))
            {
                if (length < shortest) continue;
                int candidate = dict.CheapestEntryInRange(i, i + 1);
                int cost = dict.Cost(candidate);
                if (cost < bestCost) (entry, bestCost) = (candidate, cost);
            }
            return entry;
        }
        if (shortest > prefixLength && dict.Readings.Length(first) < shortest) first++;
        if (end - first < 64) return dict.CheapestEntryInRange(first, end);
        int hash = first * 397 ^ end;
        var cache = t_unfinished;
        if (cache is null || t_unfinishedDictId != dict.Id)
        {
            if (cache is null) t_unfinished = cache = new UnfinishedEntry[CacheSize];
            else Array.Clear(cache);
            t_unfinishedDictId = dict.Id;
        }
        ref var hit = ref cache[hash & (CacheSize - 1)];
        if (hit.First == first && hit.End == end) return hit.Best;
        int best = dict.CheapestEntryInRange(first, end);
        hit = new UnfinishedEntry(first, end, best);
        return best;
    }

    /// <summary>The n at <paramref name="at"/> can be ん, and the next key begin another kana, though the table reads them together:
    /// many type 専用 as senyou and 日本の as nihonno.</summary>
    /// <param name="kana">What the keys before it spell.</param>
    private bool CanBeLoneN(int at, int end, RomajiUnit unit, ReadOnlySpan<char> kana) => (unit.Text, unit.RawEnd - at) switch
    {
        ("にゃ" or "にゅ" or "にょ", 3) => kana.Length > 0 && kana[^1] != 'ん', // こんにゃく
        ("ん", 2) => _lower[at] == 'n' && UnitAt(at + 1, end) is { IsKana: true, Text: [>= 'な' and <= 'の', ..] },
        _ => false,
    };

    private (int First, int End) FollowedBy((int First, int End) readings, int length, string more, out int firstLength)
    {
        firstLength = -1;
        foreach (char c in more)
            if (readings.First < readings.End) readings = _words.Dictionary.Readings.GoingOnWith(readings, length++, c, out firstLength);
        return readings;
    }

    private bool Words(int start, int stop, ReadOnlySpan<char> kana, (int First, int End) readings, int firstLength, int cost, IReadOnlyList<int> loneNs, bool hasAsciiLetter)
    {
        int count = _begin[start - _offset].Count;
        var dict = _words.Dictionary;
        var connections = _words.Connections;
        bool atEnd = stop == _raw.Length;
        // the first of two same consonants is っ, and the word goes on with the second
        int half = _lower[stop - 1] is var c && kana[^1] == 'っ' && stop < _raw.Length && _lower[stop] == c && c != 'u' ? connections.BeforeSameConsonant : 0;
        // 本 is ぽん after 1, 6 and 8, never after 2, 5, 7 and 9; no 1-kana p-row counter (ぴ = 日) follows a digit
        bool isNoCounter = kana[0] is 'ぱ' or 'ぴ' or 'ぷ' or 'ぺ' or 'ぽ' && PrevChar(start) is var pc && (pc is '2' or '5' or '7' or '9' || kana.Length == 1 && char.IsAsciiDigit(pc));
        string? kanaStr = null;
        if (firstLength == kana.Length)
        {
            var pos = dict.Pos;
            bool shortReading = kana.Length == 1;
            bool longVowel = kana[0] == 'ー';
            int readingIndex = readings.First;
            var (first, last) = dict.EntryRange(readingIndex);
            bool cacheable = !kana.ContainsAnyInRange('A', 'Z') && !kana.Contains('＝');
            // Triple identical consonant at start (ttt from tttta⌫) is not a Japanese word; double (cchau) is
            bool tripleConsonantAtStart = start == 0 && _isStart && kana is "っ" && stop - start == 1 && stop + 1 < _raw.Length && _lower[start] == _lower[stop] && _lower[stop] == _lower[stop + 1];
            bool irregularStart = start == 0 && _isStart && (longVowel || tripleConsonantAtStart);
            bool atStart = start == 0 && _isStart && stop < _raw.Length && !irregularStart;
            bool mayOpen = atStart && kana.Length >= 2;
            int limit = first < last ? dict.Cost(first) + Dearer : 0;
            bool needSpecial = irregularStart || atStart || atEnd;
            int longVowelLid = longVowel ? connections.IdOf(KeyPos.LongVowel) : 0;
            for (int e = first; e < last; e++)
            {
                var (lid, rid, entryCost, flags, written) = dict.LoadEntry(e);
                if (entryCost > limit) break;
                if ((flags & (WordFlags.Symbol | WordFlags.Misspelled)) != 0 || isNoCounter && pos.IsCounter(lid)) continue;
                bool canOpen = false;
                int loose = 0;
                if (needSpecial)
                {
                    canOpen = mayOpen && entryCost < 4000;
                    loose = irregularStart ? LongVowelAtStart
                        : atStart ? connections.AtStart(lid, opens: canOpen && cost == 0)
                        : atEnd && start > 0 && pos.Kind(rid) == PosKind.Prefix ? KeyConnections.LooseAffix : 0;
                    if (atEnd)
                    {
                        if (shortReading && pos.IsShortIchidanStem(rid)) loose += UnfinishedShortStem;
                        else if (pos.IsStem(rid)) loose += UnfinishedWord;
                    }
                }
                var node = Rent();
                node.Begin = start; node.End = stop; node.Kind = SpanKind.Japanese;
                node.Lid = lid; node.Rid = rid + half;
                node.Cost = entryCost + cost + loose; node.Dictionary = dict; node.Written = written; node.DictionaryCost = entryCost;
                node.LoneNs = loneNs; node.LoneNCount = loneNs.Count;
                if (canOpen && loneNs.Count != 0) node.OpeningSpellingCost = cost;
                bool needOther = (flags & WordFlags.OtherReading) != 0;
                if (needOther || hasAsciiLetter)
                {
                    kanaStr ??= kana.ToString();
                    node.Reading = kanaStr;
                    if (needOther) node.OtherReading = kanaStr;
                }
                else
                {
                    node.ReadingIndex = readingIndex;
                }
                if (longVowel) (node.Lid, node.Word) = (longVowelLid, NoWord);
                else if (cacheable) node.EntryIndex = e;
                Add(node);
            }
        }
        if (_words.Extra is { } extra && kana.Length <= extra.MaxExtraReadingLength)
        {
            kanaStr ??= kana.ToString();
            foreach (var w in extra.ExtraWords(kanaStr))
            {
                var node = Rent();
                node.Begin = start; node.End = stop; node.Kind = SpanKind.Japanese;
                node.Lid = w.Lid; node.Rid = w.Rid + half; node.Cost = w.Cost + cost;
                node.Surface = w.Surface; node.Source = WordSource.UserDictionary; node.LoneNs = loneNs; node.LoneNCount = loneNs.Count;
                Add(node);
            }
        }
        if (_words.Lexicon.IsJapanese(kana))
        {
            kanaStr ??= kana.ToString();
            var node = Rent();
            node.Begin = start; node.End = stop; node.Kind = SpanKind.Japanese;
            node.Lid = _words.Noun; node.Rid = _words.Noun; node.Cost = ChosenJapanese + cost;
            node.Surface = kanaStr; node.LoneNs = loneNs; node.LoneNCount = loneNs.Count;
            Add(node);
        }
        return _begin[start - _offset].Count > count;
    }

    /// <summary>What it costs that these keys are Japanese though few type it so.</summary>
    private int Unusual(int start, int end)
    {
        int cost = 0;
        for (int i = start; i < end; i++)
        {
            if (char.IsAsciiLetterUpper(_raw[i])) cost += StrayCapital;
            cost += _lower[i] switch
            {
                // not ch, nor the first c of cch
                'c' when i + 1 < _raw.Length => _lower[i + 1] switch { 'a' or 'i' or 'u' or 'e' or 'o' => _cForK, 'y' => CForT, _ => 0 },
                // ディ・ティ are typed dexi/texi; deli/teli is only exempted after a doubled consonant (bureddeli) so English "deli" stays English
                'x' when i >= 2 && i + 1 < _raw.Length && _lower[i - 2] is 't' or 'd' && _lower[i - 1] == 'e' && _lower[i + 1] == 'i' => 0,
                'x' when i + 1 < _raw.Length && _lower[i + 1] == 'n' => SpelledN,
                'l' when i >= 3 && i + 1 < _raw.Length && _lower[i - 3] == _lower[i - 2] && _lower[i - 2] is 't' or 'd' && _lower[i - 1] == 'e' && _lower[i + 1] == 'i' => 0,
                'x' or 'l' => SmallKana,
                'v' => V,
                '\'' when i + 1 < _raw.Length && _lower[i + 1] is not ('a' or 'i' or 'u' or 'e' or 'o' or 'y' or 'n') => NeedlessApostrophe,
                _ => 0,
            };
        }
        return cost;
    }
}
