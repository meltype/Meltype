// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
using System.Runtime.CompilerServices;
using MeltCore.Lexicon;
using MeltCore.Text;

namespace MeltCore.Conversion;

/// <summary>The words of the user's dictionary.</summary>
public interface IUserWords
{
    /// <summary>Words to add for a reading.</summary>
    IEnumerable<ExtraWord> ExtraWords(string reading);

    /// <summary>The user does not want this word of the dictionary.</summary>
    bool IsUnwanted(ReadOnlySpan<char> reading, string surface);

    /// <summary>True when <see cref="IsUnwanted"/> can ever return true.</summary>
    bool HasUnwanted => true;

    /// <summary>The user registered a word under these letters, as they are typed (mtg).</summary>
    bool IsRegistered(ReadOnlySpan<char> letters);

    /// <summary>Longest reading length any extra word can have (bounds the lattice search).</summary>
    int MaxExtraReadingLength { get; }

    /// <summary>Monotonically incremented whenever the user dictionary contents change.</summary>
    int Version => 0;
}

public readonly record struct ExtraWord(string Surface, int Lid, int Rid, int Cost);

/// <summary>The kana-kanji converter: builds a word lattice over the reading from the system dictionary, finds the best path
/// by word costs, costs between parts of speech and what sentences say about the words (<see cref="WordWeights"/>), groups the
/// words into bunsetsu with the segmenter rules, and lists N-best candidates for a bunsetsu with an A* search over the
/// same lattice.</summary>
public sealed partial class KanaKanjiConverter
{
    private const int MaxWordLength = 24;
    private const int UnknownCost = 12000;
    private readonly SystemDictionary _dict;
    private readonly WordWeights _weights;
    private Dictionary<ulong, int>? _more;
    private readonly int _nounId;
    private readonly int _numberId, _kanjiNumberId;
    private readonly int _symbolId;
    private readonly int _commaId;
    private readonly int _openId;
    private readonly int _closeId;
    private readonly int _alphabetId;

    /// <summary><paramref name="cues"/> is a file like dictionaries/special/contexts.txt, for what the user adds to it.</summary>
    public KanaKanjiConverter(SystemDictionary dict, string? cues = null) : this(dict, dict.Weights)
    {
        if (!File.Exists(cues)) return;
        _more = [];
        foreach (var (word, cue) in WordWeights.ReadCues(cues)) _more[WordWeights.Near(word, cue)] = 2 * WordWeights.Cue; // also over what the sentences say of the two
    }

    /// <summary>With other weights than those of the dictionary.</summary>
    internal KanaKanjiConverter(SystemDictionary dict, WordWeights weights)
    {
        (_dict, _weights, English) = (dict, weights, EnglishConnections.For(dict));
        var pos = dict.Pos;
        int F(string p, int fallback) { int id = pos.FindFirst(p); return id < 0 ? fallback : id; }
        _nounId = F("名詞,一般", 1);
        _numberId = F("名詞,数", _nounId);
        _kanjiNumberId = F("名詞,数,漢数字", _numberId);
        _symbolId = F("記号,一般", _nounId);
        _commaId = F("記号,読点,*,*,*,*,、", _symbolId);
        _openId = F("記号,括弧開", _symbolId);
        _closeId = F("記号,括弧閉", _symbolId);
        _alphabetId = F("記号,アルファベット", _symbolId);
    }

    /// <summary>The same converter with <paramref name="more"/> added to the weights.</summary>
    internal KanaKanjiConverter With(Dictionary<ulong, int> more)
    {
        var other = (KanaKanjiConverter)MemberwiseClone();
        other._more = more;
        return other;
    }

    private int Weight(ulong key) => _more is null ? _weights[key] : _weights[key] + _more.GetValueOrDefault(key);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Weight(in WordWeights.Reader weights, ulong key) =>
        _more is null ? weights.Get(key) : weights.Get(key) + _more.GetValueOrDefault(key);

    public SystemDictionary Dictionary => _dict;
    internal EnglishConnections English { get; }

    internal class Node
    {
        private string? _surface = "";
        private SystemDictionary? _lazyDict;
        private UInt24 _lazySurface;
        private string? _lazyReading;
        private int _lazyStart;
        private int _lazyLen;

        public int Begin;
        public int End;
        // N-best writes alpha in BeginAt order and reads it in EndAt order.
        public int EndIndex;
        internal virtual bool IsSurfaceMaterialized => _surface is not null;

        public virtual string Surface
        {
            get => _surface ??= MaterializeSurface();
            set { _surface = value; _lazyDict = null; _lazyReading = null; }
        }
        /// <summary>The other way to write a word with a number: 25 for 二十五, 8日 for 八日.</summary>
        public string? InDigits;
        public int Lid;
        public int Rid;
        public int Cost;
        public WordSource Source;
        public WordFlags Flags;
        /// <summary>The reading of a word with <see cref="WordFlags.OtherReading"/>: the weights know it as a word of its own.</summary>
        public string? OtherReading;
        // Viterbi
        public int Total = int.MaxValue;
        public Node? Prev;
        // Search
        public int EntryIndex = -1;
        public int Rest;
        public uint Word;
        public uint Content;
        /// <summary>The 回 of 三回: the weights see the two words that 3回 has, and Word is the number.</summary>
        public uint Counter;
        /// <summary>The word that the next one comes right after.</summary>
        public uint Last => Counter != 0 ? Counter : Word;
        /// <summary>An English word: what comes right after one (版, ファイル) holds for all of them. Particles do after any noun, and what
        /// the weights had to say against those (側 is no が) would speak against the English word too.</summary>
        public bool IsEnglish;
        /// <summary>An auxiliary verb (the いる of 飼っている): weighed with the words before it, but nothing to those after it.</summary>
        public bool Leans;
        /// <summary>What the word is weighed as with those near it, or 0.</summary>
        public uint Near => Content != 0 ? Content : Leans ? Word : 0;

        public void SetLazySurface(SystemDictionary dict, UInt24 surface, string reading, int start, int length)
        {
            _surface = null;
            _lazyDict = dict;
            _lazySurface = surface;
            _lazyReading = reading;
            _lazyStart = start;
            _lazyLen = length;
        }

        private string MaterializeSurface()
        {
            var dict = _lazyDict!;
            var reading = _lazyReading!;
            var surface = dict.Surface(_lazySurface, reading.AsSpan(_lazyStart, _lazyLen));
            _lazyDict = null;
            _lazyReading = null;
            return surface;
        }

        public virtual void Reset()
        {
            _surface = ""; _lazyDict = null; _lazySurface = default; _lazyReading = null; _lazyStart = 0; _lazyLen = 0;
            Begin = 0; End = 0; EndIndex = 0; InDigits = null; Lid = 0; Rid = 0; Cost = 0;
            Source = WordSource.Dictionary; Flags = WordFlags.None; OtherReading = null;
            Total = int.MaxValue; Prev = null; EntryIndex = -1; Rest = 0;
            Word = 0; Content = 0; Counter = 0; IsEnglish = false; Leans = false;
        }

        public Node Clone()
        {
            var copy = (Node)MemberwiseClone();
            copy.Prev = null;
            return copy;
        }

        public Node From(WordSource source)
        {
            var copy = (Node)MemberwiseClone();
            copy.Source = source;
            return copy;
        }
    }

    internal sealed class Lattice
    {
        public required string Reading;
        /// <summary>A number was typed in digits: the others are wanted so too (2泊3日).</summary>
        public bool InDigits;
        /// <summary>Subsequent searches must reset the totals left by earlier runs.</summary>
        public bool NeedsReset;
        public required List<Node>[] BeginAt;
        public required List<Node>[] EndAt;
        /// <summary>The left side of what comes after the reading: 0 when that is nothing.</summary>
        public int Follows;
        /// <summary>What it costs to put a word after another when one has a part of speech that the dictionary does not (numbered
        /// after its own).</summary>
        public required Func<int, int, int> Connect;
    }

    private int Connect(Lattice lat, int right, int left) =>
        right < _dict.Pos.Count && left < _dict.Pos.Count ? _dict.Connection(right, left) : lat.Connect(right, left);

    /// <summary>In dictionary cost units (500 for a factor of e), for a word with nothing to join: a suffix or a particle that starts a
    /// sentence (側に for 川に, が茶 for ガチャ) or a prefix that ends the input (店が悪 for 店が開く). The connection table alone lets
    /// them win, against a rare word by 2000 (で + フォーカス for デフォーカス).
    /// Half of it where people do type so: an auxiliary verb at the start (な気がする, だし, but not な鳥 for 名取), a particle alone (から),
    /// and a stem at the end, of which more may follow (飲ん, but not 抱い for 偉大).</summary>
    private const int LooseCost = 2500;

    /// <summary>The same for a word that ends in っ only before another (思っ, 引っ, 一 in 一個, 決 in 決する), when nothing follows: with
    /// った the t would still wait for its vowel. People do end with 重っ, 痛っ and よっ.</summary>
    private const int CutCost = 5800;

    private int Loose(Node word, string reading, bool starts, bool ends)
    {
        var pos = _dict.Pos;
        bool prefix = ends && pos.Kind(word.Rid) == PosKind.Prefix, stem = ends && pos.IsStem(word.Rid);
        if (ends && reading[^1] == 'っ' && (prefix || stem || word.Surface[^1] is not ('っ' or 'ッ'))) return CutCost;
        bool particle = pos.Kind(word.Lid) == PosKind.Particle && word.End - word.Begin == reading.Length;
        if (prefix || starts && pos.NeedsWordBefore(word.Lid) && !particle) return LooseCost;
        return stem || starts && (particle || pos.Kind(word.Lid) == PosKind.AuxVerb) ? LooseCost / 2 : 0;
    }

    /// <summary>In dictionary cost units, for a number in kana and for each of its digits, which is one of ten: 二十 costs 2461.</summary>
    private const int NumberCost = 1350, DigitCost = 1150;

    internal Lattice Build(string reading, IUserWords? user, TextBefore before) =>
        BuildSlice(reading, user, startsAtSentenceStart: before.IsNothing, endsAtSentenceEnd: true, inDigits: reading.AsSpan().IndexOfAnyInRange('0', '9') >= 0, scratch: null);

    private Lattice BuildSlice(string reading, IUserWords? user, bool startsAtSentenceStart, bool endsAtSentenceEnd, bool inDigits, LatticeScratch? scratch)
    {
        int n = reading.Length;
        List<Node>[] begin;
        List<Node>[] end;
        if (scratch is not null)
        {
            scratch.Prepare(n);
            begin = scratch.Begin;
            end = scratch.End;
        }
        else
        {
            begin = new List<Node>[n + 1];
            end = new List<Node>[n + 1];
            for (int i = 0; i <= n; i++)
            {
                begin[i] = [];
                end[i] = [];
            }
        }
        int maxLen = Math.Max(MaxWordLength, user?.MaxExtraReadingLength ?? 0);
        bool hasUnwanted = user is not null && user.HasUnwanted;
        for (int i = 0; i < n; i++)
        {
            int limit = Math.Min(n, i + maxLen);
            bool hasOneChar = false;
            var readings = _dict.Readings.All;
            for (int j = i + 1; j <= limit; j++)
            {
                var sub = reading.AsSpan(i, j - i);
                readings = _dict.Readings.GoingOnWith(readings, j - 1 - i, AsListed(reading[j - 1]), out int firstLength);
                int ri = firstLength == sub.Length ? readings.First : -1;
                string? subStr = null;
                if (ri >= 0)
                {
                    var (s, e) = _dict.EntryRange(ri);
                    bool cacheable = !sub.ContainsAnyInRange('A', 'Z') && !sub.Contains('＝');
                    bool endsWithTsu = endsAtSentenceEnd && j == n && reading[^1] == 'っ';
                    for (int k = s; k < e; k++)
                    {
                        var (lid, rid, cost, flags, written) = _dict.LoadEntry(k);
                        if ((flags & WordFlags.Symbol) != 0) continue;
                        if ((flags & WordFlags.Misspelled) != 0) continue;
                        bool isNum = _dict.Pos.Kind(lid) == PosKind.Number || (flags & WordFlags.InDigits) != 0;
                        string? surface = null;
                        if (hasUnwanted)
                        {
                            surface = _dict.Surface(written, sub);
                            if (user!.IsUnwanted(sub, surface)) continue;
                        }
                        else if (isNum || endsWithTsu)
                        {
                            surface = _dict.Surface(written, sub);
                        }
                        var digits = isNum ? NumberNotation.KanjiToDigits(surface!) : null;
                        string? otherReading = null;
                        if ((flags & WordFlags.OtherReading) != 0) otherReading = subStr ??= sub.ToString();
                        var word = scratch is not null ? scratch.Rent() : new Node();
                        word.Begin = i; word.End = j; word.InDigits = digits; word.Lid = lid; word.Rid = rid;
                        word.Cost = cost; word.Flags = flags; word.OtherReading = otherReading;
                        if (cacheable) word.EntryIndex = k;
                        if (surface is not null) word.Surface = surface;
                        else word.SetLazySurface(_dict, written, reading, i, j - i);
                        bool starts = i == 0 && startsAtSentenceStart, ends = j == n && endsAtSentenceEnd;
                        if (starts || ends) word.Cost += Loose(word, reading, starts, ends);
                        Add(begin, end, word);
                        if (j == i + 1) hasOneChar = true;
                    }
                }
                bool extraPossible = user is not null && j - i <= user.MaxExtraReadingLength;
                if (extraPossible)
                {
                    subStr ??= sub.ToString();
                    foreach (var w in user!.ExtraWords(subStr))
                    {
                        var word = scratch is not null ? scratch.Rent() : new Node();
                        word.Begin = i; word.End = j; word.Surface = w.Surface; word.Lid = w.Lid; word.Rid = w.Rid;
                        word.Cost = w.Cost; word.Source = WordSource.UserDictionary;
                        Add(begin, end, word);
                        if (j == i + 1) hasOneChar = true;
                    }
                }
                // no reading starts with this: longer ones cannot match either
                if (readings.First >= readings.End && !extraPossible) break;
            }
            foreach (var (stop, kanji, digits, length) in SpokenNumbers.At(reading, i))
            {
                if (stop > limit) continue;
                var word = scratch is not null ? scratch.Rent() : new Node();
                word.Begin = i; word.End = stop; word.Surface = kanji; word.InDigits = digits;
                word.Lid = _kanjiNumberId; word.Rid = _kanjiNumberId; word.Cost = NumberCost + DigitCost * length;
                Add(begin, end, word);
            }
            AddOthers(begin, end, reading, i, hasOneChar, scratch);
        }
        return new Lattice { Reading = reading, InDigits = inDigits, BeginAt = begin, EndAt = end, Connect = English.Connect };
    }

    /// <summary>What the dictionary has for a character of a reading: small letters (iggそがいやく) and = (み=ご).</summary>
    private static char AsListed(char c) => c == '＝' ? '=' : char.ToLowerInvariant(c);

    /// <summary>The words at <paramref name="i"/> that no dictionary lists: digits and Latin letters in a row, and any other character
    /// that is no word by itself.</summary>
    private void AddOthers(List<Node>[] begin, List<Node>[] end, string reading, int i, bool hasOneChar, LatticeScratch? scratch = null)
    {
        int n = reading.Length;
        // runs of digits / ASCII form one node
        char c = reading[i];
        if (Kana.IsAsciiDigit(c) || c is >= '０' and <= '９')
        {
            int j = i;
            while (j < n && (Kana.IsAsciiDigit(reading[j]) || reading[j] is >= '０' and <= '９' or '.' or ',')) j++;
            var word = scratch is not null ? scratch.Rent() : new Node();
            word.Begin = i; word.End = j; word.Surface = reading[i..j]; word.Lid = _numberId; word.Rid = _numberId; word.Cost = 1500;
            Add(begin, end, word);
            hasOneChar |= j == i + 1;
        }
        else if (c < 0x80 && char.IsAsciiLetter(c))
        {
            int j = i;
            while (j < n && char.IsAsciiLetterOrDigit(reading[j])) j++;
            var word = scratch is not null ? scratch.Rent() : new Node();
            word.Begin = i; word.End = j; word.Surface = reading[i..j]; word.Lid = _alphabetId; word.Rid = _alphabetId; word.Cost = 2000;
            Add(begin, end, word);
            hasOneChar |= j == i + 1;
        }
        else if (c == '.')
        {
            int j = i;
            while (j < n && reading[j] == '.') j++;
            int id = _dict.Pos.SentenceEnd(reading.AsSpan(i, j - i));
            var word = scratch is not null ? scratch.Rent() : new Node();
            word.Begin = i; word.End = j; word.Surface = reading[i..j]; word.Lid = id; word.Rid = id; word.Cost = 500;
            Add(begin, end, word);
        }
        if (!hasOneChar)
        {
            var (id, cost) = SymbolPos(c);
            var word = scratch is not null ? scratch.Rent() : new Node();
            word.Begin = i; word.End = i + 1; word.Surface = c.ToString(); word.Lid = id; word.Rid = id; word.Cost = cost;
            Add(begin, end, word);
        }
    }

    private (int Id, int Cost) SymbolPos(char c) => c switch
    {
        '。' or '．' or '.' or '！' or '？' or '!' or '?' => (_dict.Pos.SentenceEnd([c]), 500),
        '、' or '，' or ',' => (_commaId, 500),
        '「' or '『' or '（' or '(' or '［' or '[' or '【' or '｛' or '{' or '〈' or '《' => (_openId, 500),
        '」' or '』' or '）' or ')' or '］' or ']' or '】' or '｝' or '}' or '〉' or '》' => (_closeId, 500),
        _ when Kana.IsHiragana(c) || Kana.IsKatakana(c) => (_nounId, UnknownCost),
        _ when char.IsLetterOrDigit(c) => (_nounId, UnknownCost / 2),
        _ => (_symbolId, 2000),
    };

    private static void Add(List<Node>[] begin, List<Node>[] end, Node node)
    {
        begin[node.Begin].Add(node);
        node.EndIndex = end[node.End].Count;
        end[node.End].Add(node);
    }

    /// <summary>Thread-local reusable flat stamp-indexed scratch arrays for Viterbi and CostOfRest (avoids Dictionary hashing and per-call allocations).</summary>
    private sealed class SearchScratch(int posCount)
    {
        public int Stamp;
        public int[] RidStamp = [];
        public Node[] RidNode = [];
        public int[] RidCost = [];
        public int[] ActiveIds = [];
        public readonly ConnectionTable.Batch Batch = new();
        public int[] LidStamp = [];
        public int[] LidTotal = [];
        public Node?[] LidPrev = [];
        public Hypothesis[] Beam = [];
        public int[] BeamCount = [];
        public int[] BeamConnections = new int[16 * BeamWidth];
        // Reused per Viterbi call; callers walk Prev chains synchronously before any subsequent Viterbi on this thread.
        public readonly Node StartNode = new();

        public void EnsurePosCapacity(int id)
        {
            if ((uint)id < (uint)RidStamp.Length) return;
            ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)id, (uint)UInt24.MaxValue, nameof(id));
            int size = Math.Max(id + 64, posCount + 64);
            Array.Resize(ref RidStamp, size);
            Array.Resize(ref RidNode, size);
            Array.Resize(ref RidCost, size);
            Array.Resize(ref ActiveIds, size);
            Array.Resize(ref LidStamp, size);
            Array.Resize(ref LidTotal, size);
            Array.Resize(ref LidPrev, size);
        }

        public void NextStamp()
        {
            if (++Stamp == int.MaxValue)
            {
                Array.Clear(RidStamp);
                Array.Clear(LidStamp);
                Stamp = 1;
            }
        }

        public void EnsureBeam(int places)
        {
            int needed = places * BeamWidth;
            if (Beam.Length < needed) Beam = new Hypothesis[Math.Max(needed, Beam.Length * 2)];
            if (BeamCount.Length < places) BeamCount = new int[Math.Max(places, BeamCount.Length * 2)];
        }
    }

    // A single long conversion should not size the thread's pools for its lifetime.
    private const int MaxRetainedNodes = 1024;

    /// <summary>Thread-local reusable lattice lists and nodes for <see cref="BuildSlice"/> when nodes do not escape.</summary>
    internal sealed class LatticeScratch
    {
        public bool InUse;
        public List<Node>[] Begin = [];
        public List<Node>[] End = [];
        public Node[] Pool = [];
        public int UsedNodes;
        private int MaxUsedLength;

        public void Prepare(int length)
        {
            int slots = length + 1;
            if (Begin.Length < slots)
            {
                int old = Begin.Length;
                int next = Math.Max(slots, old == 0 ? 64 : old * 2);
                Array.Resize(ref Begin, next);
                Array.Resize(ref End, next);
                for (int i = old; i < next; i++) (Begin[i], End[i]) = ([], []);
            }
            // 解放までに短い区間を組み立て直しても、長い区間の末尾まで参照を消す。
            MaxUsedLength = Math.Max(MaxUsedLength, slots);
        }

        public Node Rent()
        {
            if (UsedNodes >= Pool.Length)
                Array.Resize(ref Pool, Pool.Length == 0 ? 256 : Pool.Length * 2);
            var node = Pool[UsedNodes] ??= new Node();
            UsedNodes++;
            return node;
        }

        public void Release()
        {
            for (int i = 0; i < MaxUsedLength; i++) { Begin[i].Clear(); End[i].Clear(); }
            for (int i = 0; i < UsedNodes; i++) Pool[i].Reset();
            UsedNodes = 0;
            MaxUsedLength = 0;
            InUse = false;
            if (Pool.Length > MaxRetainedNodes) Array.Resize(ref Pool, MaxRetainedNodes);
            if (Begin.Length > MaxRetainedNodes) t_latticeScratch = null;
        }
    }

    private readonly record struct PathEntry(Node Node, int Prev);

    /// <summary>Thread-local reusable flat buffers for A* <see cref="NBest"/>.</summary>
    private sealed class NBestScratch : IDisposable
    {
        internal struct HeapItem
        {
            public int F, PathIdx, G;
        }

        // 長文の探索で広がった配列を各スレッドに残さないよう、経路プールの初期容量の 4 倍まで保持する。
        private const int MaxRetainedPaths = 2048;
        private const int MaxRetainedFlatNodes = 8192;
        private int MaxUsedPaths;
        private bool _inUse;
        private int _flatCount;
        private Node[] FlatNodes = [];
        private (int Offset, int Count, int Cost)[] FlatPaths = [];
        public int Count { get; private set; }
        public int[] EndOffsets = [];
        public int[] Alpha = [];
        public PathEntry[] PathPool = [];
        private HeapItem[] _heap = [];
        private int _heapCount;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Push(int pathIdx, int g, int f)
        {
            int idx = _heapCount++;
            if (idx == _heap.Length) Array.Resize(ref _heap, _heap.Length == 0 ? 128 : _heap.Length * 2);
            var heap = _heap;
            // Match PriorityQueue tie order: equal priorities never move above their parent.
            while (idx > 0)
            {
                int parent = (idx - 1) >> 2;
                if (heap[parent].F <= f) break;
                heap[idx] = heap[parent];
                idx = parent;
            }
            heap[idx] = new HeapItem { F = f, PathIdx = pathIdx, G = g };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Pop(out HeapItem item)
        {
            int count = _heapCount;
            if (count == 0) { item = default; return false; }
            var heap = _heap;
            item = heap[0];
            count--;
            _heapCount = count;
            if (count == 0) return true;
            var last = heap[count];
            int f = last.F;
            int idx = 0;
            while (true)
            {
                int c0 = (idx << 2) + 1;
                if (c0 >= count) break;
                int bestChild = c0;
                int bestF = heap[c0].F;
                int cEnd = Math.Min(c0 + 4, count);
                for (int c = c0 + 1; c < cEnd; c++)
                {
                    if (heap[c].F < bestF) { bestF = heap[c].F; bestChild = c; }
                }
                if (f <= bestF) break;
                heap[idx] = heap[bestChild];
                idx = bestChild;
            }
            heap[idx] = last;
            return true;
        }

        public static NBestScratch Borrow()
        {
            var scratch = t_nbestScratch ??= new NBestScratch();
            if (scratch._inUse) return new NBestScratch();
            scratch._inUse = true;
            return scratch;
        }

        public void AddResult(int path, int cost)
        {
            int offset = _flatCount;
            for (int i = path; i >= 0; i = PathPool[i].Prev)
            {
                if (_flatCount == FlatNodes.Length)
                    Array.Resize(ref FlatNodes, Math.Max(128, FlatNodes.Length * 2));
                FlatNodes[_flatCount++] = PathPool[i].Node;
            }
            if (Count == FlatPaths.Length)
                Array.Resize(ref FlatPaths, Math.Max(64, FlatPaths.Length * 2));
            FlatPaths[Count++] = (offset, _flatCount - offset, cost);
        }

        public ReadOnlySpan<Node> Words(int index)
        {
            var path = FlatPaths[index];
            return FlatNodes.AsSpan(path.Offset, path.Count);
        }

        public int Cost(int index) => FlatPaths[index].Cost;

        public void EnsureOffsets(int length)
        {
            if (EndOffsets.Length < length) EndOffsets = new int[Math.Max(length, EndOffsets.Length == 0 ? 64 : EndOffsets.Length * 2)];
        }

        public void EnsureAlpha(int length)
        {
            if (Alpha.Length < length) Alpha = new int[Math.Max(length, Alpha.Length == 0 ? 256 : Alpha.Length * 2)];
        }

        public int AddPath(Node node, int prev)
        {
            if (MaxUsedPaths >= PathPool.Length)
                Array.Resize(ref PathPool, PathPool.Length == 0 ? 512 : PathPool.Length * 2);
            int idx = MaxUsedPaths++;
            PathPool[idx] = new PathEntry(node, prev);
            return idx;
        }

        public void Dispose()
        {
            // Heap items contain only integers. Reset the live range without touching unused slots.
            _heapCount = 0;
            Array.Clear(PathPool, 0, MaxUsedPaths);
            Array.Clear(FlatNodes, 0, _flatCount);
            MaxUsedPaths = _flatCount = Count = 0;
            _inUse = false;
            if (this == t_nbestScratch && (PathPool.Length > MaxRetainedPaths || Alpha.Length > MaxRetainedPaths
                || EndOffsets.Length > MaxRetainedPaths || FlatNodes.Length > MaxRetainedFlatNodes
                || FlatPaths.Length > MaxRetainedPaths || _heap.Length > MaxRetainedPaths))
                t_nbestScratch = null;
        }
    }

    // Unpooled nodes in the beam can point back to their dictionary through lazy surfaces.
    [ThreadStatic]
    private static ConditionalWeakTable<SystemDictionary, SearchScratch>? t_scratch;

    [ThreadStatic]
    private static LatticeScratch? t_latticeScratch;

    private static LatticeScratch? BorrowLattice()
    {
        var scratch = t_latticeScratch ??= new LatticeScratch();
        if (scratch.InUse) return null;
        scratch.InUse = true;
        return scratch;
    }

    [ThreadStatic]
    private static NBestScratch? t_nbestScratch;

    private SearchScratch Scratch => (t_scratch ??= new()).GetValue(_dict, static dict => new SearchScratch(dict.Pos.Count));

    /// <summary>Forward Viterbi from <paramref name="from"/> to <paramref name="to"/>; returns the best path's last node.</summary>
    internal Node? Viterbi(Lattice lat, int from, int to, int leftRid, int rightLid)
    {
        if (lat.NeedsReset)
        {
            for (int i = from; i <= to; i++)
                foreach (var nd in lat.BeginAt[i]) { nd.Total = int.MaxValue; nd.Prev = null; }
        }
        lat.NeedsReset = true;
        // the words are thousands and their parts of speech a few dozen: only the cheapest word of each counts
        var scratch = Scratch;
        int posCount = _dict.Pos.Count;
        scratch.EnsurePosCapacity(Math.Max(Math.Max(leftRid, rightLid), posCount));
        var startNode = scratch.StartNode;
        startNode.Reset();
        startNode.Begin = from;
        startNode.End = from;
        startNode.Rid = leftRid;
        startNode.Total = 0;
        for (int i = from; i <= to; i++)
        {
            scratch.NextStamp();
            int stamp = scratch.Stamp;
            int activeRids = 0;
            if (i == from)
            {
                scratch.EnsurePosCapacity(leftRid);
                scratch.RidStamp[leftRid] = stamp;
                scratch.RidNode[leftRid] = startNode;
                scratch.RidCost[leftRid] = 0;
                scratch.ActiveIds[activeRids++] = leftRid;
            }
            else
            {
                var ends = lat.EndAt[i];
                for (int e = 0; e < ends.Count; e++)
                {
                    var node = ends[e];
                    if (node.Begin < from || node.Total == int.MaxValue) continue;
                    int rid = node.Rid;
                    scratch.EnsurePosCapacity(rid);
                    if (scratch.RidStamp[rid] != stamp)
                    {
                        scratch.RidStamp[rid] = stamp;
                        scratch.RidNode[rid] = node;
                        scratch.RidCost[rid] = node.Total;
                        scratch.ActiveIds[activeRids++] = rid;
                    }
                    else if (node.Total < scratch.RidCost[rid])
                    {
                        scratch.RidNode[rid] = node;
                        scratch.RidCost[rid] = node.Total;
                    }
                }
            }
            if (activeRids == 0) continue;
            scratch.Batch.PrepareRows(_dict.Connections, scratch.ActiveIds.AsSpan(0, activeRids), scratch.RidCost);
            if (i == to) return Best(rightLid).Prev;
            var begins = lat.BeginAt[i];
            for (int b = 0; b < begins.Count; b++)
            {
                var node = begins[b];
                if (node.End > to) continue;
                int lid = node.Lid;
                scratch.EnsurePosCapacity(lid);
                int bestTotal;
                Node? bestPrev;
                if (scratch.LidStamp[lid] != stamp)
                {
                    (bestTotal, bestPrev) = Best(lid);
                    scratch.LidStamp[lid] = stamp;
                    scratch.LidTotal[lid] = bestTotal;
                    scratch.LidPrev[lid] = bestPrev;
                }
                else
                {
                    bestTotal = scratch.LidTotal[lid];
                    bestPrev = scratch.LidPrev[lid];
                }
                if (bestTotal != int.MaxValue) (node.Total, node.Prev) = (bestTotal + node.Cost, bestPrev);
            }

            (int Total, Node? Prev) Best(int lid)
            {
                var (total, rid) = scratch.Batch.BestForColumn(_dict.Connections, lid, lat.Connect);
                return (total, rid >= 0 ? scratch.RidNode[rid] : null);
            }
        }
        return null;
    }

    /// <summary>Computes pruning costs without retaining predecessors for the beam search.</summary>
    internal int ViterbiCost(Lattice lat, int from, int to, int leftRid, int rightLid)
    {
        if (lat.NeedsReset)
            for (int i = from; i <= to; i++)
                foreach (var node in lat.BeginAt[i]) node.Total = int.MaxValue;
        lat.NeedsReset = true;

        var scratch = Scratch;
        scratch.EnsurePosCapacity(Math.Max(Math.Max(leftRid, rightLid), _dict.Pos.Count + 64));
        var ridStamp = scratch.RidStamp;
        var ridCost = scratch.RidCost;
        var activeIds = scratch.ActiveIds;
        var lidStamp = scratch.LidStamp;
        var lidTotal = scratch.LidTotal;
        for (int i = from; i <= to; i++)
        {
            scratch.NextStamp();
            int stamp = scratch.Stamp;
            int activeRids = 0;
            if (i == from)
            {
                ridCost[leftRid] = 0;
                activeIds[activeRids++] = leftRid;
            }
            else
            {
                var ends = lat.EndAt[i];
                for (int e = 0; e < ends.Count; e++)
                {
                    var node = ends[e];
                    if (node.Begin < from || node.Total == int.MaxValue) continue;
                    int rid = node.Rid;
                    if ((uint)rid >= (uint)ridStamp.Length)
                    {
                        scratch.EnsurePosCapacity(rid);
                        ridStamp = scratch.RidStamp; ridCost = scratch.RidCost; activeIds = scratch.ActiveIds;
                        lidStamp = scratch.LidStamp; lidTotal = scratch.LidTotal;
                    }
                    if (ridStamp[rid] != stamp)
                    {
                        ridStamp[rid] = stamp;
                        ridCost[rid] = node.Total;
                        activeIds[activeRids++] = rid;
                    }
                    else if (node.Total < ridCost[rid]) ridCost[rid] = node.Total;
                }
            }
            if (activeRids == 0) continue;
            scratch.Batch.PrepareRows(_dict.Connections, activeIds.AsSpan(0, activeRids), ridCost);
            if (i == to) return scratch.Batch.BestCostForColumn(_dict.Connections, rightLid, lat.Connect);
            var begins = lat.BeginAt[i];
            for (int b = 0; b < begins.Count; b++)
            {
                var node = begins[b];
                if (node.End > to) continue;
                int lid = node.Lid;
                if ((uint)lid >= (uint)lidStamp.Length)
                {
                    scratch.EnsurePosCapacity(lid);
                    ridStamp = scratch.RidStamp; ridCost = scratch.RidCost; activeIds = scratch.ActiveIds;
                    lidStamp = scratch.LidStamp; lidTotal = scratch.LidTotal;
                }
                if (lidStamp[lid] != stamp)
                {
                    lidTotal[lid] = scratch.Batch.BestCostForColumn(_dict.Connections, lid, lat.Connect);
                    lidStamp[lid] = stamp;
                }
                int best = lidTotal[lid];
                if (best != int.MaxValue) node.Total = best + node.Cost;
            }
        }
        return int.MaxValue;
    }

    internal readonly record struct ClauseChoice(string Surface, List<Node> Words, int Cost);

    internal readonly record struct ClauseSlot(int Start, int End, string Reading, TextBefore Follows, int RightLid, List<Node> After, bool Protected, List<ClauseChoice> Choices);

    internal readonly record struct ConversionPlan(Lattice Lattice, List<Node> BestPath, List<ClauseSlot> Clauses, bool HasUnknown);

    /// <summary>Builds the lattice, finds the best path, and collects per-clause competing candidates for hybrid Zenzai scoring.</summary>
    internal ConversionPlan Plan(string reading, IUserWords? user, TextBefore before, int ambiguityMargin, int maxChoices = 4)
    {
        var lat = Build(reading, user, before);
        var ways = Search(lat, before, 1);
        if (ways.Count == 0) return new ConversionPlan(lat, [], [], HasUnknown: true);
        var path = ways[0].Words;
        path.ForEach(Identify);
        bool hasUnknown = HasUnknownOrFragmented(path);
        if (hasUnknown) return new ConversionPlan(lat, path, [], HasUnknown: true);

        bool isWord = IsOneWord(lat, path);
        var spans = new List<(int Start, int End, int Lid, int Rid)>();
        for (int i = 0; i < path.Count; i++)
        {
            var nd = path[i];
            if (i == 0 || !isWord && _dict.IsBoundary(path[i - 1].Rid, nd.Lid)) spans.Add((nd.Begin, nd.End, nd.Lid, nd.Rid));
            else spans[^1] = (spans[^1].Start, nd.End, spans[^1].Lid, nd.Rid);
        }

        var clauses = new List<ClauseSlot>(spans.Count);
        for (int s = 0; s < spans.Count; s++)
        {
            var (start, endPos, _, _) = spans[s];
            int rightLid = s == spans.Count - 1 ? 0 : spans[s + 1].Lid;
            var words = path.Where(p => p.Begin >= start && p.End <= endPos).ToList();
            var follows = s == 0 ? before : Following([.. path.TakeWhile(p => p.End <= start)], before.Content);
            var after = path.Where(p => p.Begin >= endPos).Take(WordsAfter).ToList();
            bool isProtected = words.Exists(w => w.Source == WordSource.UserDictionary || (w.Flags & WordFlags.Meltype) != 0);
            var bestSurface = TextOf(words, lat.InDigits, follows.Last, after.FirstOrDefault());
            var choices = new List<ClauseChoice>();
            if (!isProtected)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var nbest = NBest(lat, start, endPos, follows.Last.Rid, rightLid, maxChoices * 4)
                    .Select(p => (p.Words, Surface: TextOf(p.Words, lat.InDigits, follows.Last, after.FirstOrDefault()), Cost: p.Cost + Weigh(p.Words, after, follows)))
                    .OrderBy(p => p.Cost)
                    .ToList();
                int bestCost = nbest.FirstOrDefault(p => p.Surface == bestSurface).Cost;
                if (!nbest.Exists(p => p.Surface == bestSurface))
                    bestCost = nbest.Count > 0 ? nbest[0].Cost : 0;
                // Keep bestSurface first, then close competitors within ambiguityMargin
                var bestMatch = nbest.FirstOrDefault(p => p.Surface == bestSurface);
                choices.Add(new ClauseChoice(bestSurface, bestMatch.Words ?? words, bestCost));
                seen.Add(bestSurface);
                foreach (var p in nbest)
                {
                    if (choices.Count >= maxChoices) break;
                    if (p.Cost - bestCost > ambiguityMargin) continue;
                    if (seen.Add(p.Surface))
                        choices.Add(new ClauseChoice(p.Surface, p.Words, p.Cost));
                }
            }
            else
            {
                choices.Add(new ClauseChoice(bestSurface, words, 0));
            }
            clauses.Add(new ClauseSlot(start, endPos, reading[start..endPos], follows, rightLid, after, isProtected, choices));
        }
        return new ConversionPlan(lat, path, clauses, HasUnknown: false);
    }

    private bool HasUnknownOrFragmented(List<Node> words)
    {
        int shortRun = 0;
        for (int i = 0; i < words.Count; i++)
        {
            var w = words[i];
            if (w.Cost >= UnknownCost) return true;
            var kind = _dict.Pos.Kind(w.Lid);
            bool isSingleKanaContent = w.End - w.Begin == 1 && kind is not (PosKind.Particle or PosKind.AuxVerb or PosKind.Symbol or PosKind.Number or PosKind.BosEos);
            // 1 文字の平仮名・カタカナ単独語が高コストで挟まっている場合 (基地+げ+解放 など) は辞書未登録語の可能性が高い
            if (isSingleKanaContent && w.Cost >= 5500 && w.Surface.Length == 1 && Kana.IsHiragana(w.Surface[0])) return true;
            if (isSingleKanaContent)
            {
                if (++shortRun >= 3) return true;
            }
            else
            {
                shortRun = 0;
            }
        }
        return false;
    }

    /// <summary>Whether words that together are one of the dictionary (地位 and 側 for ちいかわ) stay in one bunsetsu, which then has that word
    /// among its candidates.</summary>
    private bool IsOneWord(Lattice lat, List<Node> path)
    {
        var startNodes = lat.BeginAt[0];
        bool isWord = false;
        for (int i = 0; i < startNodes.Count; i++)
            if (startNodes[i].End == lat.Reading.Length) { isWord = true; break; }
        if (!isWord) return false;
        for (int i = 0; i < path.Count; i++)
            if (_dict.Pos.Kind(path[i].Lid) is PosKind.Particle or PosKind.AuxVerb) return false;
        return true;
    }

    /// <summary>Converts the whole reading. <paramref name="written"/> is what a model wrote for the reading or its beginning.</summary>
    internal List<Segment> Convert(string reading, IUserWords? user, int candidateLimit, TextBefore before, WrittenSentence? written = null)
    {
        if (reading.Length == 0) return [];
        var scratch = BorrowLattice();
        List<Node> path;
        bool inDigits;
        bool isWord;
        try
        {
            inDigits = reading.AsSpan().IndexOfAnyInRange('0', '9') >= 0;
            var lat = BuildSlice(reading, user, startsAtSentenceStart: before.IsNothing, endsAtSentenceEnd: true, inDigits, scratch);
            path = Search(lat, before, 1)[0].Words;
            if (written is not null) path = TakeOver(written, path, lat);
            for (int i = 0; i < path.Count; i++) Identify(path[i]);
            isWord = IsOneWord(lat, path);
            // Detach winning nodes before releasing the pool because candidate closures capture follows/after.
            if (scratch is not null)
                for (int i = 0; i < path.Count; i++) path[i] = path[i].Clone();
        }
        finally
        {
            scratch?.Release();
        }
        return BuildSegments(reading, user, candidateLimit, before, inDigits, isWord, path);
    }

    /// <summary>The bunsetsu of <paramref name="path"/>, a way through <paramref name="lat"/> (not a pooled one: the candidates keep its nodes).</summary>
    internal List<Segment> BuildSegments(string reading, IUserWords? user, int candidateLimit, TextBefore before, Lattice lat, List<Node> path)
    {
        for (int i = 0; i < path.Count; i++) Identify(path[i]);
        return BuildSegments(reading, user, candidateLimit, before, lat.InDigits, IsOneWord(lat, path), path);
    }

    private List<Segment> BuildSegments(string reading, IUserWords? user, int candidateLimit, TextBefore before, bool inDigits, bool isWord, List<Node> path)
    {
        var segments = new List<Segment>();
        // group into bunsetsu
        var spans = new List<(int Start, int End, int Lid, int Rid)>();
        for (int i = 0; i < path.Count; i++)
        {
            var nd = path[i];
            if (i == 0 || !isWord && _dict.IsBoundary(path[i - 1].Rid, nd.Lid)) spans.Add((nd.Begin, nd.End, nd.Lid, nd.Rid));
            else spans[^1] = (spans[^1].Start, nd.End, spans[^1].Lid, nd.Rid);
        }
        for (int s = 0; s < spans.Count; s++)
        {
            var (start, endPos, lid, rid) = spans[s];
            int rightLid = s == spans.Count - 1 ? 0 : spans[s + 1].Lid;
            var words = new List<Node>();
            var source = WordSource.Dictionary;
            for (int i = 0; i < path.Count; i++)
            {
                var p = path[i];
                if (p.Begin >= start && p.End <= endPos)
                {
                    words.Add(p);
                    if (p.Source != WordSource.Dictionary) source = p.Source;
                }
            }
            TextBefore follows;
            if (s == 0) follows = before;
            else
            {
                var prefix = new List<Node>();
                for (int i = 0; i < path.Count && path[i].End <= start; i++) prefix.Add(path[i]);
                follows = Following(prefix, before.Content);
            }
            var after = new List<Node>(WordsAfter);
            for (int i = 0; i < path.Count && after.Count < WordsAfter; i++)
                if (path[i].Begin >= endPos) after.Add(path[i]);
            var best = new Candidate(TextOf(words, inDigits, follows.Last, after.Count > 0 ? after[0] : null), 0, source);
            var clauseReading = reading[start..endPos];
            bool startsAtStart = start == 0 && before.IsNothing;
            bool endsAtEnd = endPos == reading.Length;
            // the lattice is not kept for the candidates: only this clause's slice is rebuilt on demand
            segments.Add(new Segment(clauseReading, best, () =>
            {
                var candScratch = BorrowLattice();
                try
                {
                    return Candidates(BuildSlice(clauseReading, user, startsAtStart, endsAtEnd, inDigits, candScratch), user, 0, clauseReading.Length, follows, rightLid, candidateLimit, best, after);
                }
                finally
                {
                    candScratch?.Release();
                }
            }));
        }
        return segments;
    }

    private const int JunkSplitMargin = 5000;
    private const int MinCandidates = 5;
    /// <summary>In dictionary cost units, 500 for a factor of e: about 1/50 as likely as the best.</summary>
    private const int UnlikelyMargin = 2000;
    /// <summary>かっこ and やじるし have dozens of symbols; the words after them must stay on the first page.</summary>
    private const int MaxEarly = 3;

    /// <summary>The candidates of a bunsetsu are weighed with the words after it, as far as one of them can be near it.</summary>
    private const int WordsAfter = 4;

    private readonly record struct CandidatePath(string Surface, int Cost, int OrigIdx, bool NotBest, bool HasInDigits);

    /// <param name="best">What the search found with the real neighbours: it comes first.</param>
    private List<Candidate> Candidates(Lattice lat, IUserWords? user, int start, int end, TextBefore before, int rightLid, int limit, Candidate best, List<Node> after)
    {
        var result = new List<Candidate>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var reading = lat.Reading[start..end];
        Node? afterFirst = after.Count > 0 ? after[0] : null;
        using var nbest = NBestScratch.Borrow();
        NBestFlat(lat, start, end, before.Last.Rid, rightLid, limit * 3, nbest);
        Span<AfterWeight> memo = after.Count == 0 ? default : stackalloc AfterWeight[16];
        memo.Clear();
        var paths = new List<CandidatePath>(nbest.Count);
        int bestCost = nbest.Count == 0 ? 0 : int.MaxValue;
        ReadOnlySpan<Node> bestWords = default;
        for (int i = 0; i < nbest.Count; i++)
        {
            var words = nbest.Words(i);
            bool hasInDigits = false;
            for (int w = 0; w < words.Length; w++)
                if (words[w].InDigits is not null) { hasInDigits = true; break; }
            string surface = TextOf(words, lat.InDigits, before.Last, afterFirst);
            int cost = nbest.Cost(i) + Weigh(words, after, before, memo);
            if (cost < bestCost) bestCost = cost;
            bool notBest = !string.Equals(surface, best.Surface, StringComparison.Ordinal);
            if (!notBest && bestWords.IsEmpty) bestWords = words;
            paths.Add(new CandidatePath(surface, cost, i, notBest, hasInDigits));
        }
        paths.Sort(static (a, b) =>
        {
            int cmp = a.NotBest.CompareTo(b.NotBest);
            if (cmp != 0) return cmp;
            cmp = a.Cost.CompareTo(b.Cost);
            return cmp != 0 ? cmp : a.OrigIdx.CompareTo(b.OrigIdx);
        });
        for (int i = 0; i < paths.Count; i++)
        {
            var p = paths[i];
            var words = nbest.Words(p.OrigIdx);
            var source = WordSource.Dictionary;
            for (int w = 0; w < words.Length; w++)
                if (words[w].Source == WordSource.UserDictionary) { source = WordSource.UserDictionary; break; }
            // splits far costlier than the best (胃う, 位雨 for いう) are noise: they push real words, emoji and
            // keigo off the first pages. A few candidates are always kept.
            if (words.Length >= 2 && p.Cost - bestCost > JunkSplitMargin && result.Count >= MinCandidates && source == WordSource.Dictionary) continue;
            // 二十五 and 25
            if (seen.Add(p.Surface)) result.Add(new Candidate(p.Surface, p.Cost, source));
            if (p.HasInDigits)
            {
                var alt = TextOf(words, !lat.InDigits, before.Last, afterFirst);
                if (seen.Add(alt)) result.Add(new Candidate(alt, p.Cost, source));
            }
            if (result.Count >= limit) break;
        }
        if (seen.Add(best.Surface)) result.Insert(0, best);
        else result[0] = result[0] with { Source = best.Source };
        int ri = FindReading(reading);
        bool hasUnwanted = user is not null && user.HasUnwanted;
        if (ri >= 0)
        {
            // What is written down for exactly this reading (Σ, ℃, a name of a domain dictionary) comes before the
            // spellings that are much less likely than the best (四熊, しグマ for しぐま); emoji go after the words.
            int unlikely = result.FindIndex(Math.Min(1, result.Count), c => c.Cost - bestCost > UnlikelyMargin);
            int early = unlikely < 0 ? 0 : MaxEarly;
            var (s, e) = _dict.EntryRange(ri);
            for (int k = s; k < e; k++)
            {
                var word = _dict.LoadEntry(k);
                if ((word.Flags & (WordFlags.Symbol | WordFlags.Misspelled | WordFlags.Meltype)) == 0) continue;
                var surface = _dict.Surface(word.Surface, reading);
                if (hasUnwanted && user!.IsUnwanted(reading, surface)) continue;
                bool isNew = seen.Add(surface);
                if (early > 0 && (word.Flags & (WordFlags.Emoji | WordFlags.Misspelled)) == 0)
                {
                    int at = isNew ? result.Count : result.FindIndex(c => c.Surface == surface);
                    if (at < unlikely) continue; // likely enough by itself
                    var c = isNew ? new Candidate(surface, word.Cost, WordSource.Dictionary) : result[at];
                    if (!isNew) result.RemoveAt(at);
                    result.Insert(unlikely++, c);
                    early--;
                }
                else if (isNew) result.Add(new Candidate(surface, word.Cost, WordSource.Dictionary));
            }
            // and every other word of this reading, however unlikely: 妖狐 for ようこ is on none of the paths
            for (int k = s; k < e; k++)
                if (_dict.Surface(k, reading) is var surface && (!hasUnwanted || !user!.IsUnwanted(reading, surface)) && seen.Add(surface)) result.Add(new Candidate(surface, _dict.Cost(k), WordSource.Dictionary));
        }
        // When a bunsetsu is a content word followed by particles (まいくらを, べーたを, かちで),
        // also surface Symbol/Misspelled/Meltype entries for the head word with the trailing particles kept.
        if (bestWords.Length >= 2)
        {
            int contentEnd = bestWords[0].End;
            bool allParticles = contentEnd > start && contentEnd < end;
            if (allParticles)
                for (int i = 1; i < bestWords.Length; i++)
                    if (_dict.Pos.Kind(bestWords[i].Lid) != PosKind.Particle) { allParticles = false; break; }
            if (allParticles)
            {
                var head = lat.Reading.AsSpan(start, contentEnd - start);
                string tail;
                if (bestWords.Length == 2) tail = bestWords[1].Surface;
                else
                {
                    int tailLen = 0;
                    for (int i = 1; i < bestWords.Length; i++) tailLen += bestWords[i].Surface.Length;
                    tail = string.Create(tailLen, bestWords, static (dst, list) =>
                    {
                        int pos = 0;
                        for (int i = 1; i < list.Length; i++)
                        {
                            var s = list[i].Surface;
                            s.CopyTo(dst[pos..]);
                            pos += s.Length;
                        }
                    });
                }
                int hri = FindReading(head);
                if (hri >= 0)
                {
                    var (hs, he) = _dict.EntryRange(hri);
                    for (int k = hs; k < he; k++)
                    {
                        var (_, _, cost, flags, written) = _dict.LoadEntry(k);
                        if ((flags & (WordFlags.Symbol | WordFlags.Misspelled | WordFlags.Meltype)) == 0 || (flags & WordFlags.Emoji) != 0) continue;
                        var headSurface = _dict.Surface(written, head);
                        if (hasUnwanted && user!.IsUnwanted(head, headSurface)) continue;
                        var combined = headSurface + tail;
                        if (seen.Add(combined)) result.Add(new Candidate(combined, cost, WordSource.Dictionary));
                    }
                }
            }
        }
        // hiragana, katakana and half-width katakana go last, as in other IMEs
        var hira = Kana.ToHiragana(reading);
        if (seen.Add(hira)) result.Add(new Candidate(hira, UnknownCost, WordSource.Dictionary));
        var kata = Kana.ToKatakana(reading);
        if (seen.Add(kata)) result.Add(new Candidate(kata, UnknownCost, WordSource.Dictionary));
        var halfKata = Kana.ToHalfWidthKatakana(reading);
        if (seen.Add(halfKata)) result.Add(new Candidate(halfKata, UnknownCost, WordSource.Dictionary));
        return result;
    }

    private int FindReading(ReadOnlySpan<char> reading)
    {
        Span<char> buf = reading.Length <= 128 ? stackalloc char[reading.Length] : new char[reading.Length];
        for (int i = 0; i < reading.Length; i++) buf[i] = AsListed(reading[i]);
        return _dict.Readings.Find(buf);
    }

    // Only the forward bound can merge equal parts of speech. A* needs each predecessor.
    private void ComputeAlpha(Lattice lat, int start, int end, int leftRid, int[] offsets, int[] alpha)
    {
        foreach (var node in lat.BeginAt[start])
        {
            if (node.End > end) continue;
            int first = Connect(lat, leftRid, node.Lid);
            if (first != int.MaxValue) alpha[offsets[node.End - start] + node.EndIndex] = first + node.Cost;
        }

        var scratch = Scratch;
        scratch.EnsurePosCapacity(_dict.Pos.Count);
        for (int pos = start + 1; pos < end; pos++)
        {
            scratch.NextStamp();
            int stamp = scratch.Stamp;
            int count = 0;
            var prevs = lat.EndAt[pos];
            int offset = offsets[pos - start];
            bool mayWrap = false;
            for (int k = 0; k < prevs.Count; k++)
            {
                int cost = alpha[offset + k];
                if (cost == int.MaxValue) continue;
                int rid = prevs[k].Rid;
                mayWrap |= cost < int.MinValue - short.MinValue || cost > int.MaxValue - short.MaxValue;
                if (scratch.RidStamp[rid] != stamp)
                {
                    scratch.RidStamp[rid] = stamp;
                    scratch.ActiveIds[count++] = rid;
                    scratch.RidCost[rid] = cost;
                }
                else if (cost < scratch.RidCost[rid]) scratch.RidCost[rid] = cost;
            }
            if (count == 0) continue;
            if (!mayWrap) scratch.Batch.PrepareRows(_dict.Connections, scratch.ActiveIds.AsSpan(0, count), scratch.RidCost);
            foreach (var node in lat.BeginAt[pos])
            {
                if (node.End > end) continue;
                int lid = node.Lid;
                if (scratch.LidStamp[lid] != stamp)
                {
                    int best = int.MaxValue;
                    // Adding a connection can reverse signed order for extreme user costs.
                    if (mayWrap)
                    {
                        var col = _dict.ConnectionColumn(lid);
                        for (int k = 0; k < prevs.Count; k++)
                            if (alpha[offset + k] != int.MaxValue)
                                best = Math.Min(best, alpha[offset + k] + col[prevs[k].Rid]);
                    }
                    else
                    {
                        best = scratch.Batch.BestCostForColumn(_dict.Connections, lid, lat.Connect);
                    }
                    scratch.LidStamp[lid] = stamp;
                    scratch.LidTotal[lid] = best;
                }
                int total = scratch.LidTotal[lid];
                if (total != int.MaxValue) alpha[offsets[node.End - start] + node.EndIndex] = total + node.Cost;
            }
        }
    }

    internal List<(int Cost, List<Node> Words)> NBest(Lattice lat, int start, int end, int leftRid, int rightLid, int maxPaths)
    {
        using var scratch = NBestScratch.Borrow();
        NBestFlat(lat, start, end, leftRid, rightLid, maxPaths, scratch);
        var results = new List<(int Cost, List<Node> Words)>(scratch.Count);
        for (int i = 0; i < scratch.Count; i++) results.Add((scratch.Cost(i), [.. scratch.Words(i)]));
        return results;
    }

    /// <summary>A* N-best over the sub-lattice [start, end).</summary>
    private void NBestFlat(Lattice lat, int start, int end, int leftRid, int rightLid, int maxPaths, NBestScratch scratch)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxPaths);
        if (maxPaths == 0 || start >= end) return;
        int spanLen = end - start + 1;
        scratch.EnsureOffsets(spanLen + 1);
        var offsets = scratch.EndOffsets;
        int totalEnd = 0;
        offsets[0] = 0;
        for (int i = 0; i < spanLen; i++)
        {
            totalEnd += lat.EndAt[start + i].Count;
            offsets[i + 1] = totalEnd;
        }
        scratch.EnsureAlpha(totalEnd);
        var alpha = scratch.Alpha;
        // 区間の先頭から到達できないノードは加算と経路の復元から除く。
        alpha.AsSpan(0, totalEnd).Fill(int.MaxValue);

        ComputeAlpha(lat, start, end, leftRid, offsets, alpha);

        var endList = lat.EndAt[end];
        int endOff = offsets[end - start];
        for (int e = 0; e < endList.Count; e++)
        {
            var node = endList[e];
            if (node.Begin < start) continue;
            int a = alpha[endOff + e];
            if (a == int.MaxValue) continue;
            int g = _dict.Connection(node.Rid, rightLid);
            int idx = scratch.AddPath(node, -1);
            scratch.Push(idx, g, a + g);
        }

        int pops = 0;
        while (pops++ < 4000 && scratch.Count < maxPaths && scratch.Pop(out var item))
        {
            var entry = scratch.PathPool[item.PathIdx];
            var node = entry.Node;
            if (node.Begin == start)
            {
                scratch.AddResult(item.PathIdx, item.F);
                continue;
            }
            int g2 = item.G + node.Cost;
            int pPos = node.Begin;
            var prevs = lat.EndAt[pPos];
            int pOff = offsets[pPos - start];
            var col = _dict.ConnectionColumn(node.Lid);
            int lastRid = -1, lastConn = 0;
            for (int k = 0; k < prevs.Count; k++)
            {
                var p = prevs[k];
                if (p.Begin < start) continue;
                int ap = alpha[pOff + k];
                if (ap == int.MaxValue) continue;
                int rid = p.Rid;
                if (rid != lastRid || rid < 0)
                {
                    lastConn = col[rid];
                    lastRid = rid;
                }
                int gp = g2 + lastConn;
                int idx = scratch.AddPath(p, item.PathIdx);
                scratch.Push(idx, gp, ap + gp);
            }
        }
    }
}
