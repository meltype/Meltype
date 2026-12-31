// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Meltype.Engine.Lexicon;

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

    [Fact]
    public static void ConnectionTable_KeepsEveryCost()
    {
        const int Count = 130;
        short[] costs = [.. Enumerable.Range(0, Count * Count).Select(i => (short)(i * 31 % 11 < 8 ? i / Count * 10 : i % 7919 - 3000))];
        var bytes = ConnectionTable.Pack(costs, Count);
        using var pinned = new Pinned(bytes);
        var table = new ConnectionTable(bytes, Count);
        for (var i = 0; i < costs.Length; i++) Assert.Equal(costs[i], table[i / Count, i % Count]);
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
