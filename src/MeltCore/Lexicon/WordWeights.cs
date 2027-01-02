// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace MeltCore.Lexicon;

/// <summary>What sentences say about words, in dictionary cost units (500 for a factor of e, negative is more likely): of a word
/// by itself, of two words in a row, and of two words near each other (汗 and かく). Learned by meltype-devtools train.
/// An open addressing table that is read where it lies in the mapped dictionary: one conversion asks for thousands of
/// pairs, and most are not in it.</summary>
public sealed unsafe class WordWeights
{
    // A slot holds 32 bits of the mixed key and the weight; all 0 is an empty slot. The slot is chosen by the other bits, so practically
    // no key passes for another.
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Slot
    {
        public uint Key;
        public short Weight;
    }

    private const int CacheSize = 4096;
    private const int CacheMask = CacheSize - 1;
    [StructLayout(LayoutKind.Sequential)]
    private struct CachedWeight
    {
        public ulong Key;
        public short Weight;
        public byte Valid;
    }
    internal static int CacheEntrySize => sizeof(CachedWeight);
    [ThreadStatic] private static CachedWeight[]? t_cache;
    [ThreadStatic] private static long t_cacheId;
    private static long s_nextId;
    private readonly long _id;

    private const int BloomWords = 1 << 18; // 2 MiB shared across all sessions
    private const int BloomMask = BloomWords - 1;
    private ulong[]? _bloom;

    private readonly Slot* _slots;
    private readonly int _count;
    private readonly Slot[]? _own;
    private int _free;

    /// <summary>An empty table for up to <paramref name="capacity"/> weights.</summary>
    public WordWeights(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        // 80% full: most pairs are not in the table, and are looked for up to the next empty slot
        _count = checked(capacity * 5 / 4 + 2);
        _own = GC.AllocateArray<Slot>(_count, pinned: true);
        _slots = (Slot*)Marshal.UnsafeAddrOfPinnedArrayElement(_own, 0);
        _free = capacity;
    }

    /// <summary>The table that <see cref="Bytes"/> gave, which must stay where it is.</summary>
    internal WordWeights(byte* slots, int length)
    {
        _count = length / sizeof(Slot);
        if (_count < 2 || length % sizeof(Slot) != 0) throw new InvalidDataException("corrupt weight table");
        _slots = (Slot*)slots;
        _id = Interlocked.Increment(ref s_nextId);
        // A miss in Find stops only at an empty slot.
        for (int i = 0; i < _count; i++) if (IsEmpty(_slots[i])) return;
        throw new InvalidDataException("corrupt weight table");
    }

    internal ReadOnlySpan<byte> Bytes => new(_slots, sizeof(Slot) * _count);

    /// <summary>The number of a word (FNV-1a), never 0, which stands for no word. The highest bit is not set: those numbers are of
    /// English words (<see cref="EnglishWords.Content"/>).</summary>
    public static uint Id(ReadOnlySpan<char> word, char kind = '\0')
    {
        uint h = 2166136261;
        if (kind != '\0') h = (h ^ kind) * 16777619;
        foreach (char c in word) h = (h ^ c) * 16777619;
        return Math.Max(1, h & int.MaxValue);
    }

    internal static uint IdWithReading(ReadOnlySpan<char> stem, ReadOnlySpan<char> readingOfStem, char kind = '\0')
    {
        uint h = 2166136261;
        if (kind != '\0') h = (h ^ kind) * 16777619;
        foreach (char c in stem) h = (h ^ c) * 16777619;
        h = (h ^ '〈') * 16777619;
        foreach (char c in readingOfStem) h = (h ^ c) * 16777619;
        h = (h ^ '〉') * 16777619;
        return Math.Max(1, h & int.MaxValue);
    }

    /// <summary>The key of two words near each other, whichever comes first.</summary>
    public static ulong Near(uint a, uint b) => a < b ? Next(a, b) : Next(b, a);

    /// <summary>The key of a word right after another, or of the word by itself after 0.</summary>
    public static ulong Next(uint before, uint word) => (ulong)before << 32 | word;

    /// <summary>In cost units: a word that a cue calls for wins over most of the words that sound the same.</summary>
    public const int Cue = -1500;

    /// <summary>The pairs of a file of cues. A line is a reading, a word, a colon and the words near which the reading is that
    /// word (あつい 暑い : 夏 気温).</summary>
    public static IEnumerable<(uint Word, uint Cue)> ReadCues(string path) =>
        ReadCueEntries(path).Select(e => (e.Word, e.Cue));

    internal static IEnumerable<(string Reading, string Surface, string CueText, uint Word, uint Cue)> ReadCueEntries(string path)
    {
        foreach (var line in File.ReadLines(path))
        {
            if (line.StartsWith('#') || line.Split(" : ") is not [var head, var cues] || head.Split(' ') is not [var reading, var word]) continue;
            foreach (var cue in cues.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                yield return (reading, word, cue, Id(Stem(word)), Id(cue));
                var stem = Stem(cue);
                if (stem.Length < cue.Length) yield return (reading, word, stem.ToString(), Id(Stem(word)), Id(stem));
            }
        }

        // 暑 for 暑い, サビ for サビで: the stem of a verb/adjective or a katakana word before a particle
        static ReadOnlySpan<char> Stem(string word)
        {
            var span = word.AsSpan();
            int last = Math.Max(span.LastIndexOfAnyInRange('一', '龯'), span.LastIndexOfAnyInRange('ァ', 'ヶ'));
            return span[..(last >= 0 ? last + 1 : word.Length)];
        }
    }

    public int this[ulong key]
    {
        get => GetReader().Get(key);
        set
        {
            if (_own is null) throw new InvalidOperationException("the weights in a dictionary file cannot be changed");
            ulong mixed = Mixed(key);
            Slot* slot = Find(mixed);
            if (IsEmpty(*slot))
            {
                if (_free <= 0) throw new InvalidOperationException("the weight table is full");
                _free--;
            }
            *slot = new Slot { Key = (uint)mixed, Weight = (short)Math.Clamp(value, short.MinValue, short.MaxValue) };
        }
    }

    // Only the low 32 bits are stored. All three probes must use those same bits.
    private static ulong BloomBits(uint key) =>
        (1UL << (int)(key >> 18)) | (1UL << (int)(key >> 24)) | (1UL << (int)((key >> 18) + (key >> 26)));

    private ulong[] GetBloom() => Volatile.Read(ref _bloom) ?? BuildBloom();

    private ulong[] BuildBloom()
    {
        var bloom = new ulong[BloomWords];
        for (int i = 0; i < _count; i++)
        {
            Slot s = _slots[i];
            if (IsEmpty(s)) continue;
            bloom[s.Key & BloomMask] |= BloomBits(s.Key);
        }
        return Interlocked.CompareExchange(ref _bloom, bloom, null) ?? bloom;
    }

    private static bool IsEmpty(Slot slot) => slot.Key == 0 && slot.Weight == 0;

    // every bit depends on all of the key (the end of SplitMix64), and no two keys give the same
    private static ulong Mixed(ulong key)
    {
        key = (key ^ key >> 30) * 0xBF58476D1CE4E5B9;
        key = (key ^ key >> 27) * 0x94D049BB133111EB;
        return key ^ key >> 31;
    }

    internal readonly ref struct Reader
    {
        private readonly WordWeights _owner;
        private readonly CachedWeight[]? _cache;
        private readonly ulong[]? _bloom;

        internal Reader(WordWeights owner)
        {
            _owner = owner;
            if (owner._own is not null) return;
            // A nested lookup can switch dictionaries while this reader is still in use.
            if (t_cache is null || t_cacheId != owner._id)
            {
                t_cache = new CachedWeight[CacheSize];
                t_cacheId = owner._id;
            }
            _cache = t_cache;
            _bloom = owner.GetBloom();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Get(ulong key)
        {
            ulong mixed = Mixed(key);
            if (_cache is null) return _owner.Find(mixed)->Weight;
            ref var entry = ref _cache[(int)mixed & CacheMask];
            if (entry.Valid != 0 && entry.Key == key) return entry.Weight;
            uint low = (uint)mixed;
            ulong mask = BloomBits(low);
            short weight = (_bloom![low & BloomMask] & mask) != mask ? (short)0 : _owner.Find(mixed)->Weight;
            entry = new CachedWeight { Key = key, Weight = weight, Valid = 1 };
            return weight;
        }
    }

    internal Reader GetReader() => new(this);

    // the slot of the key, or the empty one where it belongs
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Slot* Find(ulong mixed)
    {
        int i = (int)((mixed >> 32) * (uint)_count >> 32);
        Slot* slots = _slots, p = slots + i, end = slots + _count;
        // Both constructors guarantee an empty slot before the probe can wrap twice.
        while (p->Key != (uint)mixed && !IsEmpty(*p))
            if (++p == end) p = slots;
        return p;
    }
}
