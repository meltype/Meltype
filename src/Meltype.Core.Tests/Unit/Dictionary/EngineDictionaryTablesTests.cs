// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Immutable;
using System.Runtime.InteropServices;
using MeltCore.Lexicon;
using Section = MeltCore.Lexicon.SystemDictionary.Section;

namespace Meltype.Tests;

/// <summary>同梱の辞書 (meltype.dic) の詰めた表から、詰める前の内容が読めること。</summary>
public static class EngineDictionaryTablesTests
{
    // 前の語と重なる長さ・ブロックの境目 (16 語)・15 バイトを超える残りを通る語
    private static readonly ImmutableArray<string> s_words = [.. Enumerable.Range(0, 700)
        .Select(i => string.Concat(Enumerable.Range(0, i % 9 + 1).Select(k => "あいうかがきーnA"[(i * 7 + k * k * (i % 5 + 1)) % 9])) + (i % 50 == 0 ? new string('ん', i / 3) : ""))
        .Distinct().Order(StringComparer.Ordinal)];

    [Fact]
    public static void SortedWords_FindsEveryWordAndPrefix()
    {
        var (blocks, alphabet, bytes) = SortedWords.Pack(s_words);
        using var pinned = new Pinned(blocks, alphabet, bytes);
        var words = new SortedWords(Cast<int>(blocks), Cast<char>(alphabet), bytes);
        Assert.Equal(s_words, Enumerable.Range(0, words.Count).Select(i => words[i]));
        foreach (var (i, word) in s_words.Index())
        {
            Assert.Equal(i, words.Find(word));
            Assert.Equal(word.Length, words.Length(i));
            for (var length = 1; length <= word.Length; length++)
            {
                var start = word[..length];
                var expected = s_words.Index().Where(w => w.Item.StartsWith(start, StringComparison.Ordinal)).Select(w => w.Index).ToList();
                Assert.Equal((expected[0], expected[^1] + 1), words.StartingWith(start));
            }
        }
        foreach (var absent in (string[])["", "ぬ", "あぬ", "漢", s_words[^1] + "あ"]) Assert.Equal(-1, words.Find(absent));
    }

    [Fact]
    public static void WrittenForms_KeepWordsWithMoreCharactersThanAByteCanName()
    {
        // 256 字を超えると、珍しい字が 2 バイトになる
        string[] written = [.. Enumerable.Range(0, 3000).Select(i => $"{(char)('一' + i)}{(char)('ア' + i % 40)}{(char)('一' + i * 7 % 3000)}").Append("GitHub").Append("🍣").Order(StringComparer.Ordinal)];
        var (blocks, alphabet, bytes) = WrittenForms.Pack(written);
        using var pinned = new Pinned(blocks, alphabet, bytes);
        var forms = new WrittenForms(Cast<int>(blocks), Cast<char>(alphabet), bytes);
        foreach (var (i, word) in written.Index())
        {
            Assert.Equal(word, forms[i]);
            Assert.Equal(i, forms.Find(word));
        }
        Assert.Equal(-1, forms.Find("Git"));
    }

    [Fact]
    public static void PackedStarts_KeepStartsAndFindThePiece()
    {
        int[] starts = [.. Enumerable.Range(0, 1000).Select(i => i * i / 10 + i)];
        var bytes = PackedStarts.Pack(starts);
        using var pinned = new Pinned(bytes);
        var packed = new PackedStarts(bytes, starts.Length - 1, starts[^1]);
        Assert.Equal(starts, Enumerable.Range(0, starts.Length).Select(i => packed[i]));
        Assert.All(Enumerable.Range(0, packed.Count), i => Assert.Equal((i, i), (packed.PieceAt(starts[i]), packed.PieceAt(starts[i + 1] - 1))));
    }

    [Theory]
    [InlineData(64)]
    [InlineData(130)]
    public static void ConnectionTable_KeepsEveryCost(int count)
    {
        short[] costs = [.. Enumerable.Range(0, count * count).Select(i => (short)(i * 31 % 11 < 8 ? i / count * 10 : i % 7919 - 3000))];
        var bytes = ConnectionTable.Pack(costs, count);
        using var pinned = new Pinned(bytes);
        var table = new ConnectionTable(bytes, count);
        for (var i = 0; i < costs.Length; i++) Assert.Equal(costs[i], table[i / count, i % count]);
    }

    [Fact]
    public static void WordWeights_ReadTheSameFromTheirBytes()
    {
        var own = new WordWeights(5000);
        for (var i = 0; i < 5000; i++) own[Key(i)] = i % 2001 - 1000;
        var bytes = own.Bytes.ToArray();
        using var pinned = new Pinned(bytes);
        WordWeights read;
        unsafe
        {
            read = new WordWeights((byte*)Marshal.UnsafeAddrOfPinnedArrayElement(bytes, 0), bytes.Length);
        }
        for (var i = 0; i < 5000; i++) Assert.Equal(i % 2001 - 1000, read[Key(i)]);
        // 無い組は 0 (同じ語が後ろに来る組・逆の順の組も取り違えない)
        for (var i = 5000; i < 100_000; i++) Assert.Equal(0, read[Key(i)]);

        static ulong Key(int i) => WordWeights.Next((uint)i / 50, (uint)i % 50 + 1);
    }

    [Fact]
    public static void ConnectionTable_RejectsInconsistentRanksAndPadding()
    {
        Assert.Throws<InvalidDataException>(() => new ConnectionTable([], int.MaxValue));
        const int Count = 65, Words = Count * 2;
        var costs = new short[Count * Count];
        costs[0] = costs[64] = 1;
        var bytes = ConnectionTable.Pack(costs, Count);
        using var pinned = new Pinned(bytes);
        var first = MemoryMarshal.Cast<byte, int>(bytes.AsSpan(Words * sizeof(ulong), (Count + 1) * sizeof(int)));
        var before = MemoryMarshal.Cast<byte, ushort>(bytes.AsSpan(Words * sizeof(ulong) + (Count + 1) * sizeof(int) + Count * sizeof(short)));
        before[1] = ushort.MaxValue;
        Reject();
        before[1] = 0;
        Reject();
        before[1] = 1;
        first[0] = 1;
        Reject();
        first[0] = 0;
        first[1] = 1;
        Reject();
        first[1] = 2;
        first[Count] = -1;
        Reject();
        first[Count] = 2;
        bytes[8] = 2; // 立っているビットの数は同じだが、最後の列を超えた位置にある。
        Reject();

        void Reject() => Assert.Throws<InvalidDataException>(() => new ConnectionTable(bytes, Count));
    }

    [Fact]
    public static void PackedStarts_RejectsInvalidIntermediateStartsAndSizeOverflow()
    {
        var bytes = PackedStarts.Pack([0, 1, 2, 3]);
        using var pinned = new Pinned(bytes);
        MemoryMarshal.Cast<byte, ushort>(bytes)[3] = 4;
        var packed = new PackedStarts(bytes, 3, 3);
        Assert.Throws<InvalidDataException>(() => packed[1]);
        Assert.Throws<InvalidDataException>(() => packed.PieceAt(0));
        Assert.Throws<InvalidDataException>(() => packed.PieceAt(3));
        Assert.Throws<InvalidDataException>(() => new PackedStarts(bytes, 3, 4));
        var blocks = PackedStarts.Pack(new int[258]);
        using var pinnedBlocks = new Pinned(blocks);
        MemoryMarshal.Cast<byte, int>(blocks)[1] = -1;
        MemoryMarshal.Cast<byte, ushort>(blocks)[^1] = 1;
        var negative = new PackedStarts(blocks, 257, 0);
        Assert.Throws<InvalidDataException>(() => negative[256]);
        MemoryMarshal.Cast<byte, int>(blocks)[1] = int.MaxValue;
        Assert.Throws<InvalidDataException>(() => new PackedStarts(blocks, 257, int.MaxValue));
        // 宣言された大きさは 2^32 + 6 バイト。
        Assert.Throws<InvalidDataException>(() => new PackedStarts(new byte[6], 2_130_836_488, 0));
    }

    [Fact]
    public static unsafe void WordWeights_RejectsTablesWithoutAProbeTerminator()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WordWeights(-2));
        var own = new WordWeights(0);
        Assert.Throws<InvalidOperationException>(() => own[1] = 1);
        Assert.Equal(0, own[2]);
        var bytes = own.Bytes.ToArray();
        using var pinned = new Pinned(bytes);
        var slots = (byte*)Marshal.UnsafeAddrOfPinnedArrayElement(bytes, 0);
        bytes[0] = 1;
        Assert.Equal(0, new WordWeights(slots, bytes.Length)[2]);
        bytes[^1] = 1;
        Assert.Throws<InvalidDataException>(() => new WordWeights(slots, bytes.Length));
    }

    [Fact]
    public static void Dictionary_ReadsFourByteAlignedTables()
    {
        var data = DictionaryBytes();
        using var dictionary = SystemDictionary.Load(data);
        Assert.Equal(0, dictionary.Connection(0, 0));
        Assert.Equal("犬", Assert.Single(dictionary.Lookup("いぬ")).Surface);
        Assert.Equal("いぬ", Assert.Single(dictionary.WrittenAs("犬")).Reading);
        Assert.Equal("犬", Assert.Single(dictionary.LookupSpelling("dog")).Surface);
        Assert.Equal("犬", dictionary.JapaneseFor(0));
    }

    [Fact]
    public static void Dictionary_RejectsBrokenEntryReferences()
    {
        Reject(Section.Entries, b => b[..^1]);
        RejectOnRead(Section.Entries, Table<RawEntry>([new() { Class = 1 }]), d => _ = d.Lookup("いぬ").Single());
        RejectOnRead(Section.Entries, Table<RawEntry>([new() { Surface = new UInt24(1) }]), d => _ = d.Lookup("いぬ").Single());
        Reject(Section.Classes, _ => Table<RawClass>([new(0, 1, WordFlags.None)]));
        Reject(Section.Classes, _ => Table<RawClass>([new(1, 0, WordFlags.None)]));
        RejectOnRead(Section.Entries, Table<RawEntry>([new() { Surface = new UInt24(1) }]), d => d.WrittenAs("犬"));
        RejectOnRead(Section.BySurface, Table<UInt24>([new(1)]), d => d.WrittenAs("犬"));
        RejectOnRead(Section.BySurface, Table<UInt24>([default, default, new(1)]), d => d.WrittenAs("犬"));
        Reject(Section.EntryStarts, _ => PackedStarts.Pack([0, 0]));
    }

    [Fact]
    public static void Dictionary_RejectsDecreasingEntryRangeOnAccess()
    {
        var data = DictionaryBytes(tables =>
        {
            (tables[Section.ReadingBlocks], tables[Section.ReadingAlphabet], tables[Section.Readings]) = SortedWords.Pack(["いぬ", "ねこ", "ひと"]);
            tables[Section.Entries] = Table<RawEntry>([default, default, default]);
            tables[Section.EntryStarts] = PackedStarts.Pack([0, 3, 2, 3]);
        });
        using var dictionary = SystemDictionary.Load(data);
        Assert.Throws<InvalidDataException>(() => dictionary.EntryRange(1));
    }

    [Fact]
    public static void Dictionary_RejectsOutOfRangeBoundaryIndices()
    {
        using var dictionary = SystemDictionary.Load(DictionaryBytes());
        Assert.False(dictionary.IsBoundary(0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => dictionary.IsBoundary(-1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => dictionary.IsBoundary(0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => dictionary.IsBoundary(1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => dictionary.IsBoundary(0, 1));
    }

    [Fact]
    public static void Dictionary_RejectsInvalidSpellings()
    {
        Reject(Section.Spellings, b => b[..^1]);
        Reject(Section.Spellings, b => b[..^sizeof(int)]);
        Reject(Section.Spellings, _ => Table<int>([-1, 0, 0]));
        Reject(Section.Spellings, _ => Table<int>([4, 0, 0]));
        Reject(Section.Spellings, _ => Table<int>([0, 1, 0]));
        Reject(Section.SpellingChars, b => b[..^2]);
        var data = DictionaryBytes();
        MemoryMarshal.Cast<byte, int>(data)[3] = int.MaxValue;
        Assert.Throws<InvalidDataException>(() => SystemDictionary.Load(data));
    }

    [Fact]
    public static void Dictionary_RejectsInvalidEnglishReferences()
    {
        Reject(Section.EnglishRows, _ => []);
        RejectOnRead(Section.EnglishRows, Table<int>([-1]), d => d.JapaneseFor(0));
        RejectOnRead(Section.EnglishRows, Table<int>([1]), d => d.WrittenEnglish(0));
        RejectMeaning(new() { FirstMeaning = int.MaxValue, MeaningCount = 1 });
        RejectMeaning(new() { FirstMeaning = -1 });
        RejectMeaning(new() { MeaningCount = 1 });
        foreach (int invalid in (int[])[-2, 1])
        {
            RejectOnRead(Section.English, Table<RawEnglish>([new() { Written = invalid }]), d => d.WrittenEnglish(0));
            RejectOnRead(Section.English, Table<RawEnglish>([new() { Japanese = invalid }]), d => d.JapaneseFor(0));
        }
        Reject(Section.EnglishLetters, b => b[..^1]);

        static void RejectMeaning(RawEnglish row) =>
            RejectOnRead(Section.English, Table<RawEnglish>([row]), d => d.English.Meanings(EnglishWords.IsEnglish));
    }

    [Fact]
    public static void Dictionary_RejectsBrokenWordBlocksAndAlphabetReferences()
    {
        Reject(Section.ReadingBlocks, _ => Table<int>([1, 1]));
        Reject(Section.Readings, _ => [0x11, 0]);
        Reject(Section.Readings, _ => [0x0f]);
        Reject(Section.Readings, b => b[..^1]);
        Reject(Section.ReadingBlocks, _ => Table<int>([-1, 1]));
        Reject(Section.SurfaceBlocks, _ => Table<int>([3, 1]));
        RejectOnRead(Section.Readings, [1, 2], d => _ = d.Readings[0]);
        RejectOnRead(Section.EnglishWords, [1, 3], d => _ = d.English.Words[0]);
        RejectOnRead(Section.Surfaces, [1, 1], d => d.WrittenAs("犬"));
        RejectOnRead(Section.Surfaces, [], d => d.Surface(0, "いぬ"));
        RejectOnRead(Section.Surfaces, [0x0f], d => d.Surface(0, "いぬ"));
        RejectOnRead(Section.Surfaces, [2, 0], d => d.Surface(0, "いぬ"));
        RejectOnRead(Section.Surfaces, [0x11, 0], d => d.Surface(0, "いぬ"));
        RejectOnRead(Section.Surfaces, [1, 0, 0], d => d.Surface(0, "いぬ"));
    }

    [Fact]
    public static void WrittenForms_RejectsBrokenTwoByteLettersOnAccess()
    {
        var (blocks, _, _) = WrittenForms.Pack(["犬"]);
        var alphabet = new byte[257 * sizeof(char)];
        RejectLetter([1, 255]);
        RejectLetter([2, 255, 2]);

        void RejectLetter(byte[] bytes)
        {
            using var pinned = new Pinned(blocks, alphabet, bytes);
            var forms = new WrittenForms(Cast<int>(blocks), Cast<char>(alphabet), bytes);
            Assert.Throws<InvalidDataException>(() => forms[0]);
        }
    }

    [Fact]
    public static void FrontCoded_RejectsWordsThatCrossBlockBoundaries()
    {
        var blocks = Table<int>([0, 16, 17]);
        var bytes = new byte[17];
        bytes[15] = 1;
        bytes[16] = 0x10;
        using var pinned = new Pinned(blocks, bytes);
        var words = new FrontCoded(Cast<int>(blocks), bytes);
        Assert.Throws<InvalidDataException>(() => words.Length(15));
        Assert.Throws<InvalidDataException>(() => words.Length(16));
    }

    [Fact]
    public static void FrontCoded_RejectsPrefixesThatExceedThePreviousWordOrBuffer()
    {
        var (blocks, alphabet, _) = SortedWords.Pack(["a", "aa"]);
        RejectPrefix([1, 0, 0x20]);
        RejectPrefix([1, 0, 0x1f, byte.MaxValue, .. new byte[FrontCoded.Longest]]);

        void RejectPrefix(byte[] bytes)
        {
            using var pinned = new Pinned(blocks, alphabet, bytes);
            Assert.Throws<InvalidDataException>(() => new SortedWords(Cast<int>(blocks), Cast<char>(alphabet), bytes));
            var words = new FrontCoded(Cast<int>(blocks), bytes);
            Assert.Throws<InvalidDataException>(() => words.Read(1, new byte[FrontCoded.Longest]));
            Assert.Throws<InvalidDataException>(() => words.Length(1));
            Assert.Throws<InvalidDataException>(() => words.EnumerateLengths((1, 2)).MoveNext(out _, out _));
            Assert.Throws<InvalidDataException>(() => words.After((0, 2), 0, 0));
            Assert.Throws<InvalidDataException>(() => words.EqualRange((0, 2), 0, 0));
        }
    }

    private static void RejectOnRead(Section section, byte[] bytes, Action<SystemDictionary> read)
    {
        using var dictionary = SystemDictionary.Load(DictionaryBytes(tables => tables[section] = bytes));
        Assert.Throws<InvalidDataException>(() => read(dictionary));
    }

    private static void Reject(Section section, Func<byte[], byte[]> corrupt)
    {
        var data = DictionaryBytes(tables => tables[section] = corrupt(tables[section]));
        Assert.Throws<InvalidDataException>(() => SystemDictionary.Load(data));
    }

    private static byte[] Table<T>(ReadOnlySpan<T> values) where T : struct => MemoryMarshal.AsBytes(values).ToArray();

    private static byte[] DictionaryBytes(Action<Dictionary<Section, byte[]>>? corrupt = null)
    {
        var tables = new Dictionary<Section, byte[]>
        {
            [Section.PosOffsets] = Table<int>([0, 1]),
            [Section.PosChars] = Table<char>("名"),
            [Section.Connection] = ConnectionTable.Pack([0], 1),
            [Section.Boundary] = [0],
            [Section.EntryStarts] = PackedStarts.Pack([0, 1]),
            [Section.Entries] = Table<RawEntry>([default]),
            [Section.Classes] = Table<RawClass>([default]),
            [Section.Spellings] = Table<int>([0, 0, 0]),
            [Section.SpellingChars] = Table<char>("\u0003dog"),
            [Section.BySurface] = Table<UInt24>([default]),
            [Section.Weights] = new WordWeights(0).Bytes.ToArray(),
            [Section.EnglishRows] = Table<int>([0]),
            [Section.English] = Table<RawEnglish>([new() { Written = -1, Japanese = 0 }]),
            [Section.EnglishLetters] = new byte[LetterCosts.Size * sizeof(short)],
        };
        (tables[Section.ReadingBlocks], tables[Section.ReadingAlphabet], tables[Section.Readings]) = SortedWords.Pack(["いぬ"]);
        (tables[Section.SurfaceBlocks], tables[Section.SurfaceAlphabet], tables[Section.Surfaces]) = WrittenForms.Pack(["犬"]);
        (tables[Section.EnglishBlocks], tables[Section.EnglishAlphabet], tables[Section.EnglishWords]) = SortedWords.Pack(["dog"]);
        corrupt?.Invoke(tables);
        var offset = 16 + SystemDictionary.SectionCount * 8;
        var data = new byte[offset + tables.Values.Sum(b => (b.Length + 3) & ~3)];
        "MLTDIC08"u8.CopyTo(data);
        var header = MemoryMarshal.Cast<byte, int>(data);
        header[2] = header[3] = 1;
        for (int i = 0; i < SystemDictionary.SectionCount; i++)
        {
            var bytes = tables.GetValueOrDefault((Section)i) ?? [];
            header[4 + i * 2] = offset;
            header[5 + i * 2] = bytes.Length;
            bytes.CopyTo(data, offset);
            offset += (bytes.Length + 3) & ~3;
        }
        return data;
    }

    private static ReadOnlySpan<T> Cast<T>(byte[] bytes) where T : struct => MemoryMarshal.Cast<byte, T>(bytes);

    // 表は、置いた場所を動かない前提で指す
    private sealed class Pinned(params byte[][] arrays) : IDisposable
    {
        private readonly GCHandle[] _handles = [.. arrays.Select(a => GCHandle.Alloc(a, GCHandleType.Pinned))];

        public void Dispose()
        {
            foreach (var handle in _handles) handle.Free();
        }
    }
}
