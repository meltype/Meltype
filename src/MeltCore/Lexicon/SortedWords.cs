// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
using System.Runtime.InteropServices;

namespace MeltCore.Lexicon;

/// <summary>Words in the order of their characters, where they lie in the mapped dictionary. A character is one byte, its place in the
/// alphabet of the words.</summary>
internal sealed unsafe class SortedWords
{
    private const int CacheSize = 2048;
    [StructLayout(LayoutKind.Sequential)]
    private struct Transition
    {
        public long Id;
        public int First;
        public int End;
        public int Shared;
        public ushort Letter;
        public ushort FirstLengthPlusOne;
        public int ResFirst;
        public int ResEnd;
    }
    [ThreadStatic] private static Transition[]? t_transitions;
    private static long s_nextId;
    private readonly long _id = Interlocked.Increment(ref s_nextId);

    private readonly FrontCoded _words;
    private readonly char* _alphabet;
    private readonly int _letters;
    // Fast O(1) lookup tables for ASCII (0..127), Hiragana (0x3040..0x309F), and first-character ranges
    private readonly short[] _asciiMap;
    private readonly short[] _hiraganaMap;
    private readonly (int First, int End)[] _firstChar;
    private readonly ushort[] _firstCharLen;

    /// <param name="alphabet">Every character of the words in ascending order.</param>
    public SortedWords(ReadOnlySpan<int> blocks, ReadOnlySpan<char> alphabet, ReadOnlySpan<byte> bytes)
    {
        if (alphabet.Length > byte.MaxValue + 1) throw new InvalidDataException("corrupt alphabet");
        _words = new FrontCoded(blocks, bytes);
        fixed (char* a = alphabet) _alphabet = a;
        _letters = alphabet.Length;
        _asciiMap = new short[128];
        Array.Fill(_asciiMap, (short)-1);
        _hiraganaMap = new short[96];
        Array.Fill(_hiraganaMap, (short)-1);
        for (int i = 0; i < alphabet.Length; i++)
        {
            char c = alphabet[i];
            if (c < 128) _asciiMap[c] = (short)i;
            else if (c is >= '\u3040' and <= '\u309F') _hiraganaMap[c - '\u3040'] = (short)i;
        }
        // Precompute the range for each first character once at load so position starts skip top-level block searches
        _firstChar = new (int First, int End)[alphabet.Length];
        _firstCharLen = new ushort[alphabet.Length];
        int start = 0;
        for (int i = 0; i < alphabet.Length; i++)
        {
            int end = _words.After((start, _words.Count), 0, i);
            _firstChar[i] = (start, end);
            if (start < end) _firstCharLen[i] = (ushort)_words.Length(start);
            start = end;
        }
    }

    public int Count => _words.Count;

    public (int First, int End) All => (0, Count);

    public int Length(int index) => _words.Length(index);

    public FrontCoded.LengthEnumerator EnumerateLengths((int First, int End) range) => _words.EnumerateLengths(range);

    /// <summary>Decodes the word at <paramref name="index"/> into <paramref name="destination"/> and returns its length.</summary>
    internal int Read(int index, Span<char> destination)
    {
        if (destination.Length < FrontCoded.Longest)
            throw new ArgumentException($"Destination span must be at least {FrontCoded.Longest} chars.", nameof(destination));
        Span<byte> word = stackalloc byte[FrontCoded.Longest];
        int length = _words.Read(index, word);
        var alphabet = new ReadOnlySpan<char>(_alphabet, _letters);
        for (int i = 0; i < length; i++)
        {
            if (word[i] >= alphabet.Length) throw new InvalidDataException("corrupt letter");
            destination[i] = alphabet[word[i]];
        }
        return length;
    }

    public string this[int index]
    {
        get
        {
            Span<char> text = stackalloc char[FrontCoded.Longest];
            int length = Read(index, text);
            return text[..length].ToString();
        }
    }

    /// <summary>The place of the word, or -1.</summary>
    public int Find(ReadOnlySpan<char> word)
    {
        var range = StartingWith(word, out int length);
        return length == word.Length ? range.First : -1;
    }

    /// <summary>The words that begin with <paramref name="start"/>; the first of them may be it.</summary>
    public (int First, int End) StartingWith(ReadOnlySpan<char> start) => StartingWith(start, out _);

    private (int First, int End) StartingWith(ReadOnlySpan<char> start, out int firstLength)
    {
        var range = All;
        firstLength = start.IsEmpty && Count > 0 ? Length(0) : -1;
        for (int i = 0; i < start.Length && range.First < range.End; i++)
            range = GoingOnWith(range, i, start[i], out firstLength);
        return range;
    }

    /// <summary>Those of <paramref name="range"/>, words that share their first <paramref name="shared"/> characters, that go on
    /// with <paramref name="next"/>.</summary>
    public (int First, int End) GoingOnWith((int First, int End) range, int shared, char next) =>
        GoingOnWith(range, shared, next, out _);

    public (int First, int End) GoingOnWith((int First, int End) range, int shared, char next, out int firstLength)
    {
        firstLength = -1;
        if (range.First >= range.End) return (range.First, range.First);
        int letter = next < 128 ? _asciiMap[next]
            : next is >= '\u3040' and <= '\u309F' ? _hiraganaMap[next - '\u3040']
            : new ReadOnlySpan<char>(_alphabet, _letters).BinarySearch(next);
        if (letter < 0) return (range.First, range.First);
        if (shared == 0 && range.First == 0 && range.End == _words.Count)
        {
            var first = _firstChar[letter];
            if (first.First < first.End) firstLength = _firstCharLen[letter];
            return first;
        }
        // Both Readings and English.Words share this cache per thread, so tag entries by table id instead of clearing on switch.
        int hash = ((range.First * 397 ^ range.End) * 397 ^ shared) * 397 ^ letter ^ (int)_id;
        var cache = t_transitions ??= new Transition[CacheSize];
        ref var hit = ref cache[hash & (CacheSize - 1)];
        if (hit.Id == _id && hit.First == range.First && hit.End == range.End && hit.Shared == shared && hit.Letter == letter)
        {
            firstLength = hit.FirstLengthPlusOne - 1;
            return (hit.ResFirst, hit.ResEnd);
        }
        var result = _words.EqualRange(range, shared, letter, out firstLength);
        hit = new Transition
        {
            Id = _id,
            First = range.First,
            End = range.End,
            Shared = shared,
            Letter = (ushort)letter,
            FirstLengthPlusOne = (ushort)(firstLength + 1),
            ResFirst = result.First,
            ResEnd = result.End,
        };
        return result;
    }

    /// <param name="words">Distinct words in ordinal order.</param>
    public static (byte[] Blocks, byte[] Alphabet, byte[] Bytes) Pack(IReadOnlyList<string> words)
    {
        char[] alphabet = [.. words.SelectMany(w => w).Distinct().Order()];
        if (alphabet.Length > byte.MaxValue + 1) throw new InvalidDataException($"{alphabet.Length} different characters in the words, more than a byte can tell apart");
        var (blocks, bytes) = FrontCoded.Pack(words.Select(w => w.Select(c => (byte)alphabet.AsSpan().BinarySearch(c)).ToArray()));
        return (blocks, [.. MemoryMarshal.AsBytes(alphabet.AsSpan())], bytes);
    }
}
