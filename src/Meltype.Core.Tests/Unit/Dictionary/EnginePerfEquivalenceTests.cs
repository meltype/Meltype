// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using MeltCore.Conversion;
using MeltCore.Detection;
using MeltCore.Lexicon;
using MeltCore.Romaji;
using MeltCore.Text;
using Node = MeltCore.Conversion.KanaKanjiConverter.Node;

namespace Meltype.Tests;

/// <summary>SIMD / ゼロアロケーション最適化がスカラー実装と完全に一致し、プール済みノードが漏れないことの検証。</summary>
public static class EnginePerfEquivalenceTests
{
    // かなの判定・変換と照合する、1 文字ずつ処理する実装。

    private static bool ScalarIsAllHiragana(ReadOnlySpan<char> s)
    {
        if (s.IsEmpty) return false;
        foreach (var c in s) if (!Kana.IsHiragana(c)) return false;
        return true;
    }

    private static bool ScalarIsAllKatakana(ReadOnlySpan<char> s)
    {
        if (s.IsEmpty) return false;
        foreach (var c in s) if (!Kana.IsKatakana(c)) return false;
        return true;
    }

    private static string ScalarToKatakana(ReadOnlySpan<char> s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (c is >= '\u3041' and <= '\u3096') sb.Append((char)(c + 0x60));
            else if (c == 'ゝ') sb.Append('ヽ');
            else if (c == 'ゞ') sb.Append('ヾ');
            else sb.Append(c);
        }
        return sb.ToString();
    }

    private static string ScalarToHiragana(ReadOnlySpan<char> s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (c is >= '\u30A1' and <= '\u30F6') sb.Append((char)(c - 0x60));
            else if (c == 'ヽ') sb.Append('ゝ');
            else if (c == 'ヾ') sb.Append('ゞ');
            else if (Kana.IsHalfWidthKatakana(c) || c is >= '\uFF61' and <= '\uFF65')
                sb.Append(ScalarToHiragana(Kana.HalfToFullKatakana(c.ToString())));
            else sb.Append(c);
        }
        return sb.ToString();
    }

    [Fact]
    public static void Kana_MatchesScalarAcrossEntireBmp()
    {
        var all = new char[0x10000];
        for (int i = 0; i < all.Length; i++) all[i] = (char)i;

        // BMP 全体を一度に渡し、ベクトル処理と半角文字の処理の切り替えを確かめる。
        Assert.Equal(ScalarToKatakana(all), Kana.ToKatakana(all));
        Assert.Equal(ScalarToHiragana(all), Kana.ToHiragana(all));

        // 1 文字ずつ渡したときも同じ結果になる。
        for (int i = 0; i < all.Length; i++)
        {
            var single = all.AsSpan(i, 1);
            Assert.Equal(ScalarIsAllHiragana(single), Kana.IsAllHiragana(single));
            Assert.Equal(ScalarIsAllKatakana(single), Kana.IsAllKatakana(single));
            Assert.Equal(ScalarToKatakana(single), Kana.ToKatakana(single));
            Assert.Equal(ScalarToHiragana(single), Kana.ToHiragana(single));
        }

        // 半角の濁点・半濁点は前の文字と結合しない。
        const string half = "ｶﾞｷﾞｸﾞｹﾞｺﾞﾊﾟﾋﾟﾌﾟﾍﾟﾎﾟｳﾞ｡｢｣､･ﾞﾟｰｱﾝ";
        Assert.Equal(ScalarToHiragana(half), Kana.ToHiragana(half));
        Assert.Equal(ScalarToKatakana(half), Kana.ToKatakana(half));
    }

    [Fact]
    public static void Kana_MatchesScalarAcrossLengths0To65AndPositions()
    {
        const string hiraPool = "ぁあゔゖゝゞー";
        const string kataPool = "ァアヴヶヷヺヽヾー";
        const string mixedPool = "あいうエオｶﾞﾟｰ漢字ABC123\u3040\u3097\u309C\u309F\u30A0\u30F7\u30FA\u30FB\u30FF\uFF60\uFFA0";
        char[] boundaries = ['\u3040', '\u3097', '\u309C', '\u309F', '\u30A0', '\u30F7', '\u30FA', '\u30FB', '\u30FF', '\uFF60', '\uFFA0', '漢', 'a', 'ｶ', 'ﾞ'];

        for (int len = 0; len <= 65; len++)
        {
            var hira = new char[len + 3];
            var kata = new char[len + 3];
            var mixed = new char[len + 3];
            for (int i = 0; i < len + 3; i++)
            {
                hira[i] = hiraPool[i % hiraPool.Length];
                kata[i] = kataPool[i % kataPool.Length];
                mixed[i] = mixedPool[(i * 7 + len) % mixedPool.Length];
            }

            // 読み始めをずらし、ベクトルの境界にそろわない場合も試す。
            for (int offset = 0; offset <= 3; offset++)
            {
                var hs = hira.AsSpan(offset, len);
                var ks = kata.AsSpan(offset, len);
                var ms = mixed.AsSpan(offset, len);

                Assert.Equal(ScalarIsAllHiragana(hs), Kana.IsAllHiragana(hs));
                Assert.Equal(ScalarIsAllKatakana(hs), Kana.IsAllKatakana(hs));
                Assert.Equal(ScalarIsAllHiragana(ks), Kana.IsAllHiragana(ks));
                Assert.Equal(ScalarIsAllKatakana(ks), Kana.IsAllKatakana(ks));
                Assert.Equal(ScalarIsAllHiragana(ms), Kana.IsAllHiragana(ms));
                Assert.Equal(ScalarIsAllKatakana(ms), Kana.IsAllKatakana(ms));

                Assert.Equal(ScalarToKatakana(hs), Kana.ToKatakana(hs));
                Assert.Equal(ScalarToKatakana(ks), Kana.ToKatakana(ks));
                Assert.Equal(ScalarToKatakana(ms), Kana.ToKatakana(ms));

                Assert.Equal(ScalarToHiragana(hs), Kana.ToHiragana(hs));
                Assert.Equal(ScalarToHiragana(ks), Kana.ToHiragana(ks));
                Assert.Equal(ScalarToHiragana(ms), Kana.ToHiragana(ms));
            }

            // かなでない文字を先頭から末尾まで各位置に置く。
            for (int pos = 0; pos < len; pos++)
            {
                char bad = boundaries[(pos + len) % boundaries.Length];
                if (!Kana.IsHiragana(bad))
                {
                    var buf = hira.AsSpan(1, len).ToArray();
                    buf[pos] = bad;
                    Assert.False(Kana.IsAllHiragana(buf));
                }
                if (!Kana.IsKatakana(bad))
                {
                    var buf = kata.AsSpan(1, len).ToArray();
                    buf[pos] = bad;
                    Assert.False(Kana.IsAllKatakana(buf));
                }
            }
        }
    }

    [Fact]
    public static void Kana_IsAllPredicatesAllocateZeroBytes()
    {
        var hira = new string('あ', 65).AsSpan();
        var kata = new string('ア', 65).AsSpan();
        // JIT コンパイルを計測に含めない。
        _ = Kana.IsAllHiragana(hira);
        _ = Kana.IsAllKatakana(kata);

        long before = GC.GetAllocatedBytesForCurrentThread();
        bool h = true, k = true;
        for (int i = 0; i < 100; i++)
        {
            h &= Kana.IsAllHiragana(hira);
            k &= Kana.IsAllKatakana(kata);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(h && k);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public static void WrittenForms_FindAllocatesZeroBytesAndMatchesAllEntries()
    {
        string[] written = [.. Enumerable.Range(0, 600)
            .Select(i => $"{(char)('一' + i)}{(char)('ア' + i % 40)}{(char)('一' + i * 7 % 600)}")
            .Append("a")
            .Append("ab")
            .Append("GitHub")
            .Append("Sushi")
            .Append("🍣")
            .Distinct()
            .Order(StringComparer.Ordinal)];
        var (blocks, alphabet, bytes) = WrittenForms.Pack(written);
        using var pinned = new Pinned(blocks, alphabet, bytes);
        var forms = new WrittenForms(MemoryMarshal.Cast<byte, int>(blocks), MemoryMarshal.Cast<byte, char>(alphabet), bytes);

        // すべての見出しと、その間や範囲外にある語を引く。
        for (int i = 0; i < written.Length; i++)
            Assert.Equal(i, forms.Find(written[i].AsSpan()));
        foreach (var miss in (string[])["", " ", "Git", "GitHubs", "Z", "\uFFFF"])
            Assert.Equal(-1, forms.Find(miss));

        // 検索のために文字列を作らず、切り出した範囲をそのまま渡す。
        var probe = ("xx" + written[written.Length / 2] + "yy").AsSpan(2, written[written.Length / 2].Length);
        var missProbe = "xxGitHub!yy".AsSpan(2, 7);
        int expected = written.Length / 2;
        Assert.Equal(expected, forms.Find(probe));
        Assert.Equal(-1, forms.Find(missProbe));

        long before = GC.GetAllocatedBytesForCurrentThread();
        int sum = 0;
        for (int i = 0; i < 200; i++)
        {
            sum += forms.Find(probe);
            sum += forms.Find(missProbe);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(200 * (expected - 1), sum);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public static void WrittenForms_EmptyTableReturnsMinusOne()
    {
        var (blocks, alphabet, bytes) = WrittenForms.Pack([]);
        using var pinned = new Pinned(blocks, alphabet, bytes);
        var forms = new WrittenForms(MemoryMarshal.Cast<byte, int>(blocks), MemoryMarshal.Cast<byte, char>(alphabet), bytes);
        Assert.Equal(-1, forms.Find(""));
        Assert.Equal(-1, forms.Find("あ"));
    }

    [Fact]
    public static void LoadEntry_ChecksBothTablesAndPreservesSurfaceEncodings()
    {
        using var dict = BuildTestDictionary();
        int end = dict.EntryRange(dict.Readings.Count - 1).End;
        for (int i = 0; i < end; i++)
        {
            var word = dict.LoadEntry(i);
            Assert.Equal((dict.Lid(i), dict.Rid(i), dict.Cost(i), dict.Flags(i)), (word.Lid, word.Rid, word.Cost, word.Flags));
            Assert.Equal(dict.Surface(i, "あ"), dict.Surface(word.Surface, "あ"));
        }
        Assert.Throws<IndexOutOfRangeException>(() => dict.LoadEntry(-1));
        Assert.Throws<IndexOutOfRangeException>(() => dict.LoadEntry(end));

        var data = TestDictionaryBytes();
        int entries = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(16 + 8 * (int)SystemDictionary.Section.Entries));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(entries), ushort.MaxValue);
        using var corrupt = SystemDictionary.Load(data);
        Assert.Throws<InvalidDataException>(() => corrupt.LoadEntry(0));
        foreach (var section in new[] { SystemDictionary.Section.Entries, SystemDictionary.Section.Classes })
        {
            var truncated = TestDictionaryBytes();
            var length = truncated.AsSpan(16 + 8 * (int)section + 4);
            BinaryPrimitives.WriteInt32LittleEndian(length, BinaryPrimitives.ReadInt32LittleEndian(length) - 1);
            Assert.Throws<InvalidDataException>(() => SystemDictionary.Load(truncated));
        }
    }

    [Fact]
    public static void Weights_KeepZeroKeysAndMissesSeparateAcrossTablesAndTraining()
    {
        const ulong high = 1UL << 48;
        var training = new WordWeights(8) { [0] = 17, [high] = 42 };
        using var first = BuildTestDictionary(training);
        using var second = BuildTestDictionary(new WordWeights(8) { [0] = -5, [1] = 99 });
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(17, first.Weights[0]);
            Assert.Equal(42, first.Weights[high]);
            Assert.Equal(0, first.Weights[1]);
            Assert.Equal(0, first.Weights[1]);
            Assert.Equal(-5, second.Weights[0]);
            Assert.Equal(0, second.Weights[high]);
            Assert.Equal(99, second.Weights[1]);
            Assert.Equal(99, second.Weights[1]);
        }
        Assert.Equal(0, training[1]);
        training[1] = -9;
        Assert.Equal(-9, training[1]);
        training[1] = 7;
        Assert.Equal(7, training[1]);
        Assert.Equal(0, first.Weights[1]);
    }

    [Fact]
    public static void Romaji_AsciiAndMixedTablesAgreeOnSharedKeys()
    {
        var ascii = RomajiTable.CreateStandard([("~", "い"), ("~x", "え"), ("~y", "え")]);
        var mixed = RomajiTable.CreateStandard([("~", "い"), ("~x", "え"), ("~y", "え"), ("漢a", "あ")]);
        foreach (string key in new[] { "", "~", "~x", "~?", "k", "kk", "k漢", "~漢", "Ａ" })
        {
            Assert.Equal(mixed.TryGet(key, out var expected), ascii.TryGet(key, out var actual));
            Assert.Equal(expected, actual);
            Assert.Equal(mixed.IsPrefix(key), ascii.IsPrefix(key));
            Assert.Equal(mixed.Beginnings(key), ascii.Beginnings(key));
            Assert.Equal(mixed.MatchUnit(key, 0), ascii.MatchUnit(key, 0));
        }
        Assert.Equal("え", ascii.Beginnings("~"));
        Assert.False(ascii.Contains("漢a"));
        Assert.False(ascii.TryGet("漢a", out _));
        Assert.False(ascii.IsPrefix("漢"));
        Assert.Equal("", ascii.Beginnings("漢"));
        Assert.True(mixed.IsPrefix("漢"));
        Assert.Equal("あ", mixed.Beginnings("漢"));
        Assert.True(mixed.TryGet("漢a", out var rule));
        Assert.Equal("あ", rule.Output);
    }

    [Fact]
    public static void Romaji_ManyStatesKeepWholeRulesAndPrefixes()
    {
        var table = RomajiTable.CreateStandard(Enumerable.Range(0, 30000).Select(i => ($"~{i:D5}", "あ")));
        Assert.True(table.TryGet("~29999", out var rule));
        Assert.Equal("あ", rule.Output);
        Assert.Equal("あ", table.Beginnings("~2999"));
        Assert.True(table.IsPrefix("~2999"));
        Assert.False(table.Contains("~30000"));
    }

    [Fact]
    public static void PosFields_ShareStringsAndKeepFirstIdOnConcurrentLookup()
    {
        string[] features = ["記号,句点,*,*,*,*,!", "記号,句点,*,*,*,*,?", "記号,句点,*,*,*,*,!", "名詞,一般", "", ",語,"];
        var table = new PosTable(features);
        Assert.Equal(3, table.FindFirst("名詞,一般"));
        Assert.Equal(5, table.FindFirst("*,語"));
        Assert.Equal(-1, table.FindFirst("名詞,一般,語"));
        Assert.Same(table.Fields(0)[1], table.Fields(1)[1]);
        Assert.Equal(0, table.SentenceEnd("！"));
        Assert.Equal(1, table.SentenceEnd("?"));
        Assert.Equal(-1, table.SentenceEnd("。"));
        Assert.Equal(-1, table.SentenceEnd("..."));
        Parallel.For(0, 32, i => Assert.Equal(Array.IndexOf(features, features[i % features.Length]), table.Find(features[i % features.Length])));
        Assert.Equal(features, table.Features);
        Assert.Equal(["", "語", ""], table.Fields(5).ToArray());
        Assert.Equal(features[1], table.Feature(1));
        Assert.Equal(-1, table.Find("記号"));
        Assert.Equal(0, table.SentenceEnd("!"));
    }

    [Fact]
    public static void Prefixes_ReturnFirstLengthAcrossBlockBoundariesAndCacheHits()
    {
        string[] entries = [.. Enumerable.Range(0, 48).Select(i => $"aa{i:D2}"), "ab", "aba", "あ", new string('い', FrontCoded.Longest)];
        var data = SortedWords.Pack(entries);
        using var pinned = new Pinned(data.Blocks, data.Alphabet, data.Bytes);
        var words = new SortedWords(MemoryMarshal.Cast<byte, int>(data.Blocks), MemoryMarshal.Cast<byte, char>(data.Alphabet), data.Bytes);
        foreach (string key in entries.Concat(["aa49", "b", "abあ", "z", "aaa", "aあ"]))
        {
            var range = words.All;
            for (int i = 0; i < key.Length; i++)
            {
                var next = words.GoingOnWith(range, i, key[i], out int length);
                Assert.Equal(next.First == next.End ? -1 : words.Length(next.First), length);
                Assert.Equal(next, words.GoingOnWith(range, i, key[i], out int again));
                Assert.Equal(length, again);
                range = next;
            }
            Assert.Equal(Array.IndexOf(entries, key), words.Find(key));
        }
        Assert.Equal((3, 3), words.GoingOnWith((3, 3), 1, 'a', out int empty));
        Assert.Equal(-1, empty);
    }

    [Fact]
    public static void LatticeRelease_ClearsReferencesPastTheLastShortSlice()
    {
        var scratch = new KanaKanjiConverter.LatticeScratch();
        scratch.Prepare(8);
        var first = scratch.Rent();
        var last = scratch.Rent();
        last.Prev = first;
        scratch.Begin[7].Add(last);
        scratch.End[8].Add(last);
        scratch.Prepare(1);
        scratch.Rent();
        scratch.Release();
        Assert.Empty(scratch.Begin[7]);
        Assert.Empty(scratch.End[8]);
        Assert.Null(last.Prev);
    }

    [Fact]
    public static void OversizedLattices_ReleaseNodesAndCanBeReused()
    {
        using var dict = BuildTestDictionary();
        var keys = new KeyLatticeScratch();
        var lattice = new KanaKanjiConverter.LatticeScratch();
        keys.Prepare(1);
        lattice.Prepare(1);
        var first = keys.Rent();
        first.Dictionary = dict;
        keys.Begin[0].Add(first);
        lattice.End[1].Add(lattice.Rent());
        for (int i = 0; i < 1024; i++) { keys.Rent(); lattice.Rent(); }
        keys.Release();
        lattice.Release();
        Assert.Null(first.Dictionary);
        Assert.True(keys.Pool.Length <= 1024);
        Assert.True(lattice.Pool.Length <= 1024);
        keys.Prepare(1);
        lattice.Prepare(1);
        Assert.Empty(keys.Begin[0]);
        Assert.Empty(lattice.End[1]);
        Assert.Null(keys.Rent().Dictionary);
        Assert.Null(lattice.Rent().Prev);
    }

    [Fact]
    public static void Prefixes_KeepInsertionPointsAndTableIdentity()
    {
        var a = SortedWords.Pack(["a", "aa", "ac", "b", "c"]);
        var b = SortedWords.Pack(["a", "ab", "ac", "b", "c"]);
        using var pinned = new Pinned(a.Blocks, a.Alphabet, a.Bytes, b.Blocks, b.Alphabet, b.Bytes);
        var first = new SortedWords(MemoryMarshal.Cast<byte, int>(a.Blocks), MemoryMarshal.Cast<byte, char>(a.Alphabet), a.Bytes);
        var second = new SortedWords(MemoryMarshal.Cast<byte, int>(b.Blocks), MemoryMarshal.Cast<byte, char>(b.Alphabet), b.Bytes);
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal((2, 2), first.StartingWith("ab"));
            Assert.Equal((2, 2), first.StartingWith("ab"));
            Assert.Equal((1, 2), second.StartingWith("ab"));
            Assert.Equal((3, 3), second.StartingWith("acb"));
            Assert.Equal((2, 2), second.StartingWith("acz"));
            Assert.Equal((2, 2), second.GoingOnWith((2, 2), 1, 'b'));
            Assert.Equal((1, 1), second.GoingOnWith((0, 1), 1, 'b'));
        }
    }

    [Fact]
    public static void ReadingMinima_MatchFirstLinearMinimumAcrossBlockBoundaries()
    {
        using var dict = SystemDictionary.Load(TestDictionaryBytes(winner: 4100, size: 8300));
        int count = dict.Readings.Count;
        Parallel.For(0, 4, _ => Assert.Equal(dict.EntryRange(dict.Readings.Find("か")).Start, dict.CheapestEntryInRange(0, count)));
        foreach (int first in new[] { 0, 1, 15, 16, 255, 4095, 4096, 4109, count - 17 })
            foreach (int length in new[] { 0, 1, 15, 16, 17, 31, 63, 256, 4079, 4096, 4097, count })
            {
                int end = Math.Min(first + length, count);
                int expected = Enumerable.Range(first, end - first).Select(i => dict.EntryRange(i).Start)
                    .OrderBy(dict.Cost).FirstOrDefault(-1);
                Assert.Equal(expected, dict.CheapestEntryInRange(first, end));
            }
        var range = dict.Readings.StartingWith("か");
        Assert.Equal(dict.EntryRange(range.First + 4101).Start, KeyLattice.CheapestUnfinished(dict, range, 2, prefixLength: 1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65535)]
    public static void ReadingMinima_RejectMissingOrCorruptEntriesOnDemand(int offset)
    {
        var bytes = TestDictionaryBytes(winner: 1);
        int starts = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(16 + 8 * (int)SystemDictionary.Section.EntryStarts));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(starts + sizeof(int) + sizeof(ushort)), (ushort)offset);
        using var dict = SystemDictionary.Load(bytes);
        Assert.True(dict.CheapestEntryInRange(2, 18) >= 0);
        Assert.Throws<InvalidDataException>(() => dict.CheapestEntryInRange(0, 1));
        Assert.Throws<InvalidDataException>(() => dict.CheapestEntryInRange(2, 19));
    }

    [Fact]
    public static void WeightReaders_MatchTrainingTableAcrossConcurrentFirstReadsAndCacheCollisions()
    {
        var own = new WordWeights(1024) { [0] = -7, [ulong.MaxValue] = 21 };
        for (ulong i = 1; i < 1000; i++) own[i << 48 | i] = (int)i - 500;
        using var dict = BuildTestDictionary(own);
        Parallel.For(0, 4, _ =>
        {
            var reader = dict.Weights.GetReader();
            Assert.Equal(-7, reader.Get(0));
            Assert.Equal(21, reader.Get(ulong.MaxValue));
            for (ulong i = 1; i < 2000; i++)
            {
                ulong key = i << 48 | i;
                Assert.Equal(own[key], reader.Get(key));
                Assert.Equal(own[key], dict.Weights[key]);
            }
        });
        var mutable = own.GetReader();
        var first = dict.Weights.GetReader();
        own[0] = 9;
        Assert.Equal(9, mutable.Get(0));
        using var other = BuildTestDictionary(own);
        var second = other.Weights.GetReader();
        Assert.Equal(9, second.Get(0));
        Assert.Equal(-7, first.Get(0));
        Assert.Equal(9, second.Get(0));
    }

    [Fact]
    public static void EnglishIds_IncrementalHashesMatchEveryPrefix()
    {
        using var dict = BuildDetectionDictionary();
        foreach (string input in new[] { "memo", "txt", "unlisted", "abc'123", "めも" })
        {
            uint word = unchecked((2166136261u ^ 'n') * 16777619u), content = 2166136261u;
            for (int i = 0; i < input.Length; i++)
            {
                word = (word ^ input[i]) * 16777619u;
                content = (content ^ input[i]) * 16777619u;
                var prefix = input.AsSpan(0, i + 1);
                int index = dict.English.Words.Find(prefix);
                Assert.Equal(dict.English.Ids(index, prefix), dict.English.IdsFast(index, word, content));
            }
        }
        Assert.Equal((1u, 1u), dict.English.IdsFast(-1, 0, 1u << 31));
    }

    [Fact]
    public static void Hypothesis_RejectsIdsThatOverlapFlags()
    {
        var h = new KanaKanjiConverter.Hypothesis { RidAndFlags = 0xA5000000u, Rid = UInt24.MaxValue };
        Assert.Equal(0xA5FFFFFFu, h.RidAndFlags);
        Assert.Equal(UInt24.MaxValue, h.Rid);
        Assert.Throws<ArgumentOutOfRangeException>(() => h.Rid = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => h.Rid = 1 << 24);
    }

    [Fact]
    public static void Unfinished_PicksFirstCheapestReadingOfSufficientLength()
    {
        using var first = BuildTestDictionary(winner: 12);
        using var second = BuildTestDictionary(winner: 53);
        foreach (var dict in new[] { first, second, first })
        {
            var range = dict.Readings.StartingWith("か");
            Assert.Equal(65, range.End - range.First);
            foreach (int shortest in new[] { 1, 2, 3, 2, 257, -1, 1 })
            {
                int expected = Enumerable.Range(range.First, range.End - range.First)
                    .Where(i => dict.Readings[i].Length >= shortest)
                    .Select(i => dict.EntryRange(i).Start)
                    .OrderBy(dict.Cost).FirstOrDefault(-1);
                Assert.Equal(expected, KeyLattice.CheapestUnfinished(dict, range, shortest));
                Assert.Equal(expected, KeyLattice.CheapestUnfinished(dict, range, shortest));
            }
            var tail = (range.First + 1, range.End);
            Assert.Equal(dict.EntryRange(range.First + 1 + (dict == first ? 12 : 53)).Start,
                KeyLattice.CheapestUnfinished(dict, tail, 1));
        }
    }

    [Fact]
    public static void Weigh_MatchesFeatureSumAcrossEverySplitWithoutAllocating()
    {
        var weights = new WordWeights(64);
        var before = new TextBefore(new Node { Word = 10, IsEnglish = true }, [1, 2, 3, 4]);
        List<Node> nodes =
        [
            new() { Word = 11, Content = 5, Flags = WordFlags.Meltype },
            new() { Word = 12, Lid = 6, Leans = true },
            new() { Word = 13, Content = 6, Counter = 21 },
            new() { Word = 14, IsEnglish = true, Content = 7 },
            new() { Word = 15, Content = 8 },
        ];
        using var empty = BuildTestDictionary();
        var keys = new KanaKanjiConverter(empty).WeightsOf(nodes, before).Select(w => w.Key).Distinct().ToArray();
        for (int i = 0; i < keys.Length; i++) weights[keys[i]] = i % 2 == 0 ? 3 * i + 1 : -i;
        using var dict = BuildTestDictionary(weights);
        var more = new Dictionary<ulong, int> { [WordWeights.Next(21, 14)] = 17, [WordWeights.Near(3, 5)] = -7 };
        var converter = new KanaKanjiConverter(dict).With(more);
        foreach (var context in new[] { TextBefore.Nothing, before })
        {
            int expected = converter.WeightsOf(nodes, context)
                .Sum(w => (weights[w.Key] + more.GetValueOrDefault(w.Key)) * w.Percent) / 100;
            for (int i = 0; i <= nodes.Count; i++)
            {
                List<Node> words = nodes[..i], after = nodes[i..];
                Assert.Equal(expected, converter.Weigh(words, after, context));
                var memo = new KanaKanjiConverter.AfterWeight[16];
                for (int repeat = 0; repeat < 2; repeat++)
                    Assert.Equal(expected, converter.Weigh(CollectionsMarshal.AsSpan(words), after, context, memo));
                long start = GC.GetAllocatedBytesForCurrentThread();
                int actual = converter.Weigh(words, after, context);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
                Assert.Equal(expected, actual);
                Assert.Equal(0, allocated);
            }
        }
    }

    [Fact]
    public static void AfterWeights_KeepIntermediateOverflowAndOnlyRoundOnce()
    {
        using var dict = BuildTestDictionary();
        var converter = new KanaKanjiConverter(dict).With(new()
        {
            [WordWeights.Next(0, 1)] = 20_000_000,
            [WordWeights.Next(0, 2)] = -20_000_000,
            [WordWeights.Next(0, 4)] = 2_000_000,
            [WordWeights.Next(0, 5)] = -2_000_000,
            [WordWeights.Near(11, 13)] = 1,
            [WordWeights.Near(12, 14)] = 1,
            [WordWeights.Next(WordNames.EnglishId, 7)] = 8,
        });
        var memo = new KanaKanjiConverter.AfterWeight[16];
        Node tail = new() { Word = 3 };
        List<Node> after = [new() { Word = 4 }, new() { Word = 5 }];
        List<Node> large = [new() { Word = 1 }, tail];
        Assert.Equal(0, converter.Weigh([tail], after, TextBefore.Nothing, memo));
        Assert.Throws<OverflowException>(() => converter.Weigh(large, after, TextBefore.Nothing));
        Assert.Throws<OverflowException>(() => converter.Weigh(CollectionsMarshal.AsSpan(large), after, TextBefore.Nothing, memo));

        // 後続部分だけでは上限を超えても、負の前置部分を含めれば各加算は範囲内に収まる。
        after = [new() { Word = 1 }, new() { Word = 4 }];
        memo = new KanaKanjiConverter.AfterWeight[16];
        List<Node> negative = [new() { Word = 2 }, tail];
        Assert.Equal(2_000_000, converter.Weigh(negative, after, TextBefore.Nothing));
        Assert.Equal(2_000_000, converter.Weigh(CollectionsMarshal.AsSpan(negative), after, TextBefore.Nothing, memo));
        Assert.Throws<OverflowException>(() => converter.Weigh([tail], after, TextBefore.Nothing, memo));

        var before = new TextBefore(new Node(), [11, 12]);
        memo = new KanaKanjiConverter.AfterWeight[16];
        after = [new() { Word = 7, Content = 14, IsEnglish = true }];
        foreach (bool english in new[] { false, true, false })
        {
            Node word = new() { Word = 6, Content = 13, IsEnglish = english };
            int expected = converter.Weigh([word], after, before);
            Assert.Equal(english ? 9 : 1, expected);
            Assert.Equal(expected, converter.Weigh([word], after, before, memo));
        }
    }

    [Fact]
    public static void Candidates_MatchReferencePathsWithFollowingClauses()
    {
        using var dict = BuildTestDictionary();
        var converter = new KanaKanjiConverter(dict);
        var a = new Node { Surface = "あ", Lid = 1, Rid = 1 };
        var other = new Node { Surface = "亜", Lid = 1, Rid = 1 };
        converter.Identify(a);
        converter.Identify(other);
        converter = converter.With(new()
        {
            [WordWeights.Next(0, a.Word)] = -40,
            [WordWeights.Next(other.Last, a.Word)] = 5,
            [WordWeights.Near(a.Content, other.Content)] = 7,
        });
        const string reading = "あああああ";
        var segments = converter.Convert(reading, null, 20, TextBefore.Nothing);
        Assert.Equal(reading.Length, segments.Count);
        for (int i = 0; i < segments.Count; i++)
        {
            Assert.Equal(a.Surface, segments[i].Current.Surface);
            var before = i == 0 ? TextBefore.Nothing : new TextBefore(a, [.. Enumerable.Repeat(a.Content, i)]);
            List<Node> after = [.. Enumerable.Repeat(a, segments.Count - i - 1)];
            var lat = converter.Build("あ", null, before);
            var expected = ReferenceNBest(converter, dict, lat, 0, 1, before.Last.Rid, after.Count == 0 ? 0 : a.Lid, 60)
                .Select(p => new Candidate(p.Words[0].Surface, p.Cost + converter.Weigh(p.Words, after, before), WordSource.Dictionary))
                .OrderBy(c => c.Surface != a.Surface).ThenBy(c => c.Cost).ToArray();
            Assert.Equal(expected, segments[i].Candidates.Take(expected.Length));
        }
    }

    [Fact]
    public static void SpokenNumbers_PreservePrefixesPlaceOrderAndCounterPronunciation()
    {
        static List<(int, string, string, int)> Read(string reading, int start = 0)
        {
            List<(int, string, string, int)> result = [];
            foreach (var n in SpokenNumbers.At(reading, start)) result.Add(n);
            return result;
        }

        Assert.Equal([(6, "千二百", "1200", 2), (11, "千二百三十", "1230", 3), (13, "千二百三十四", "1234", 4),
            (8, "千二百三", "1203", 4), (3, "千二", "1002", 4)], Read("せんにひゃくさんじゅうよん"));
        Assert.Equal([(4, "二十", "20", 1)], Read("にじゅっぷん"));
        Assert.Equal([(6, "二十一", "21", 2)], Read("にじゅういっかい"));
        Assert.Equal([(5, "十四", "14", 2)], Read("おじゅうよじ", 1));
        Assert.Equal([(4, "十九", "19", 2)], Read("じゅうくにん"));
        Assert.Empty(Read("じゅうくる"));
        Assert.Empty(Read("じゅうよる"));
        Assert.Empty(Read("にじゅう"));
        Assert.Empty(Read(""));
        foreach (char first in Enumerable.Range('ぁ' - 1, 'ん' - 'ぁ' + 3).Select(i => (char)i))
        {
            var matches = Read("せん" + first + "ち");
            if (first == 'い') Assert.Equal([(4, "千一", "1001", 4)], matches);
            else if (first == 'は') Assert.Equal([(4, "千八", "1008", 4)], matches);
            else if (first == 'し') Assert.Equal([(4, "千七", "1007", 4)], matches);
            else if (first == 'に') Assert.Equal([(3, "千二", "1002", 4)], matches);
            else if (first == 'ご') Assert.Equal([(3, "千五", "1005", 4)], matches);
            else Assert.Empty(matches);
        }
        Assert.Empty(Read("じゅう", 3));
    }

    [Fact]
    public static void SpokenNumbers_NoMatchDoesNotAllocate()
    {
        static int Count()
        {
            int count = 0;
            foreach (var _ in SpokenNumbers.At("あ", 0)) count++;
            foreach (var _ in SpokenNumbers.At("にじゅう", 0)) count++;
            return count;
        }

        Assert.Equal(0, Count());
        long start = GC.GetAllocatedBytesForCurrentThread();
        int count = Count();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.Equal(0, count);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public static void NBest_MatchesReferenceAtPopLimitAndWhenConnectionCostsWrap()
    {
        using var dict = BuildTestDictionary();
        var converter = new KanaKanjiConverter(dict);
        foreach (var reading in new[] { "あいうあいうあいうあいう", "あああ" })
        {
            var lat = converter.Build(reading, null, TextBefore.Nothing);
            if (reading == "あああ") lat.BeginAt[0][0].Cost = int.MinValue + 85;
            var expected = ReferenceNBest(converter, dict, lat, 0, reading.Length, 0, 0, 5000);
            var actual = converter.NBest(lat, 0, reading.Length, 0, 0, 5000);
            Assert.Equal(expected.Count, actual.Count);
            for (int i = 0; i < expected.Count; i++)
            {
                Assert.Equal(expected[i].Cost, actual[i].Cost);
                Assert.Equal(expected[i].Words, actual[i].Words);
            }
        }
    }

    [Fact]
    public static void NBest_MatchesReferenceOrderAndCostsWithTiesAndSlices()
    {
        using var dict = BuildTestDictionary();
        var converter = new KanaKanjiConverter(dict);
        const string reading = "あいうあいう";
        var lat = converter.Build(reading, user: null, TextBefore.Nothing);

        foreach (var (start, end, leftRid, rightLid, maxPaths) in (ValueTuple<int, int, int, int, int>[])
        [
            (0, reading.Length, 0, 0, 0),
            (0, reading.Length, 0, 0, 1),
            (0, reading.Length, 0, 0, 5),
            (0, reading.Length, 0, 0, 20),
            (0, reading.Length, 0, 0, 100),
            (0, reading.Length, 0, 0, 513),
            (0, reading.Length, 0, 0, 3),
            (1, reading.Length - 1, 1, 2, 30),
            (0, 3, dict.Pos.Count, 0, 20), // 辞書の品詞数以上の左文脈では lat.Connect を使う。
            (2, 6, 2, 1, 20),
        ])
        {
            var expected = ReferenceNBest(converter, dict, lat, start, end, leftRid, rightLid, maxPaths);
            var actual = converter.NBest(lat, start, end, leftRid, rightLid, maxPaths);

            Assert.Equal(expected.Count, actual.Count);
            for (int i = 0; i < expected.Count; i++)
            {
                Assert.Equal(expected[i].Cost, actual[i].Cost);
                Assert.Equal(
                    expected[i].Words.Select(w => w.Surface),
                    actual[i].Words.Select(w => w.Surface));
            }
        }
    }

    [Fact]
    public static void Convert_PooledLatticeDoesNotLeakNodesIntoCandidateClosures()
    {
        using var dict = BuildTestDictionary();
        var converter = new KanaKanjiConverter(dict);

        // 比較用の候補はプールを再利用する前に読み出す。
        var baseline = converter.Convert("あいうあい", user: null, 20, TextBefore.Nothing);
        var expectedBest = baseline.Select(s => s.Current.Surface).ToArray();
        var expectedCandidates = baseline.Select(s => s.Candidates.Select(c => c.Surface).ToArray()).ToArray();

        // 複数回の変換でプールを使い回してから、保留していた候補を読み出す。
        var deferred = converter.Convert("あいうあい", user: null, 20, TextBefore.Nothing);
        _ = converter.Convert("あいうあいう", user: null, 20, TextBefore.Nothing);
        _ = converter.Convert("いうあい", user: null, 20, TextBefore.Nothing);
        _ = converter.Convert("あ", user: null, 20, TextBefore.Nothing);

        Assert.Equal(expectedBest, deferred.Select(s => s.Current.Surface));
        for (int i = 0; i < deferred.Count; i++)
            Assert.Equal(expectedCandidates[i], deferred[i].Candidates.Select(c => c.Surface));
    }

    [Fact]
    public static void Node_LazySurfaceCloneAndOverwriteAreIndependent()
    {
        using var dict = BuildTestDictionary();
        var node = new KanaKanjiConverter.Node();
        node.SetLazySurface(dict, dict.LoadEntry(0).Surface, "あい", start: 0, length: 2);
        var cloned = node.Clone();

        // プールに戻したノードを初期化しても、複製は変わらない。
        node.Reset();
        Assert.Equal("", node.Surface);
        Assert.False(string.IsNullOrEmpty(cloned.Surface));

        cloned.Surface = "上書き";
        Assert.Equal("上書き", cloned.Surface);
    }

    [Fact]
    public static void KeyLattice_ComputeCForK_MatchesCaseInsensitiveReference()
    {
        foreach (var s in (string[])["", "a", "k", "ca", "caca", "CAci", "kA", "KU", "KO", "cake", "ice", "Ka"])
        {
            int expected = ReferenceCForK(s);
            Assert.Equal(expected, KeyLattice.ComputeCForK(s));
        }

        static int ReferenceCForK(ReadOnlySpan<char> text)
        {
            const int CForK = 5000;
            int cCount = 0;
            for (int k = 0; k < text.Length - 1; k++)
            {
                char a = char.ToLowerInvariant(text[k]);
                char b = char.ToLowerInvariant(text[k + 1]);
                if (a == 'k' && b is 'a' or 'u' or 'o') return CForK;
                if (a == 'c' && b is 'a' or 'i' or 'u' or 'e' or 'o') cCount++;
            }
            return CForK / Math.Max(1, cCount);
        }
    }

    // 辞書と不変の経路を使った比較用の NBest。

    private sealed class RefPath(KanaKanjiConverter.Node node, RefPath? next)
    {
        public KanaKanjiConverter.Node Node { get; } = node;
        public RefPath? Next { get; } = next;

        public List<KanaKanjiConverter.Node> ToList()
        {
            var list = new List<KanaKanjiConverter.Node>();
            for (var p = this; p is not null; p = p.Next) list.Add(p.Node);
            return list;
        }
    }

    private static List<(int Cost, List<KanaKanjiConverter.Node> Words)> ReferenceNBest(
        KanaKanjiConverter converter, SystemDictionary dict, KanaKanjiConverter.Lattice lat,
        int start, int end, int leftRid, int rightLid, int maxPaths)
    {
        if (maxPaths <= 0 || start >= end) return [];
        int Connect(int r, int l) => r < dict.Pos.Count && l < dict.Pos.Count ? dict.Connection(r, l) : lat.Connect(r, l);

        var alpha = new Dictionary<KanaKanjiConverter.Node, int>(ReferenceEqualityComparer.Instance);
        for (int i = start; i < end; i++)
        {
            foreach (var node in lat.BeginAt[i])
            {
                if (node.End > end) continue;
                int best = int.MaxValue;
                if (i == start) best = Connect(leftRid, node.Lid);
                else
                {
                    foreach (var p in lat.EndAt[i])
                    {
                        if (p.Begin < start || !alpha.TryGetValue(p, out var a)) continue;
                        int t = a + dict.Connection(p.Rid, node.Lid);
                        if (t < best) best = t;
                    }
                }
                if (best == int.MaxValue) continue;
                alpha[node] = best + node.Cost;
            }
        }
        var queue = new PriorityQueue<(KanaKanjiConverter.Node Node, int G, RefPath Path), int>();
        foreach (var node in lat.EndAt[end])
        {
            if (node.Begin < start || !alpha.TryGetValue(node, out var a)) continue;
            int g = dict.Connection(node.Rid, rightLid);
            queue.Enqueue((node, g, new RefPath(node, null)), a + g);
        }
        var results = new List<(int Cost, List<KanaKanjiConverter.Node> Words)>();
        int pops = 0;
        while (queue.TryDequeue(out var item, out var f) && pops++ < 4000 && results.Count < maxPaths)
        {
            var (node, g, path) = item;
            if (node.Begin == start)
            {
                results.Add((f, path.ToList()));
                continue;
            }
            int g2 = g + node.Cost;
            foreach (var p in lat.EndAt[node.Begin])
            {
                if (p.Begin < start || !alpha.TryGetValue(p, out var ap)) continue;
                int gp = g2 + dict.Connection(p.Rid, node.Lid);
                queue.Enqueue((p, gp, new RefPath(p, path)), ap + gp);
            }
        }
        return results;
    }

    // 単体テスト用の小さな辞書を組み立てる。

    private static SystemDictionary BuildTestDictionary(WordWeights? weights = null, int? winner = null) =>
        SystemDictionary.Load(TestDictionaryBytes(weights, winner));

    private static byte[] TestDictionaryBytes(WordWeights? weights = null, int? winner = null, int size = 64)
    {
        string[] posList = ["BOS/EOS,*,*,*,*,*,*", "名詞,一般,*,*,*,*,*", "助詞,格助詞,一般,*,*,*,*", "記号,一般,*,*,*,*,*", "名詞,サ変接続,*,*,*,*,*", "名詞,数,*,*,*,*,*", "名詞,接尾,助数詞,*,*,*,*"];
        int posCount = posList.Length;

        var posOffsets = new int[posCount + 1];
        var posChars = new StringBuilder();
        for (int i = 0; i < posCount; i++)
        {
            posOffsets[i] = posChars.Length;
            posChars.Append(posList[i]);
        }
        posOffsets[posCount] = posChars.Length;

        var connCosts = new short[posCount * posCount];
        for (int r = 0; r < posCount; r++)
            for (int l = 0; l < posCount; l++)
                connCosts[r * posCount + l] = (short)((r * 31 + l * 17) % 500 - 100);
        var boundary = new byte[(posCount * posCount + 7) / 8];
        // 名詞 (1)・助詞 (2) の後ろに名詞 (1) が続くときは文節を分ける。
        SetBit(boundary, 1 * posCount + 1);
        SetBit(boundary, 2 * posCount + 1);

        // 読み順に並べ、同点の語と、読みどおり・カタカナ・表記表を引く語を含める。
        (string Reading, string Surface, ushort Lid, ushort Rid, short Cost)[] rawEntries =
        [
            ("あ", "あ", 1, 1, 300),
            ("あ", "亜", 1, 1, 300), // 「あ」と同点。
            ("あ", "ア", 1, 1, 350),
            ("あい", "愛", 1, 1, 200),
            ("あい", "藍", 1, 1, 200), // 「愛」と同点。
            ("あい", "あい", 1, 1, 250),
            ("あいう", "あいう", 1, 1, 400),
            ("あいう", "アイウ", 1, 1, 400),
            ("い", "い", 2, 2, 300),
            ("い", "胃", 1, 1, 320),
            ("いう", "言う", 1, 1, 220),
            ("いう", "いう", 1, 1, 220),
            ("う", "う", 2, 2, 280),
            ("う", "鵜", 1, 1, 400),
            ("うあ", "宇亜", 1, 1, 350),
        ];

        if (winner is int index)
        {
            var extra = rawEntries.ToList();
            extra.Add(("か", "か", 1, 1, -100));
            for (int i = 0; i < size; i++)
            {
                string kana = size <= 64 ? "か" + (char)('ぁ' + i) : $"か{i:D4}";
                extra.Add((kana, kana, 1, 1, (short)(i == index || i == size - 1 ? 1 : 100)));
                extra.Add((kana, kana, 2, 2, 250));
            }
            rawEntries = [.. extra];
        }

        string[] readings = [.. rawEntries.Select(e => e.Reading).Distinct().Order(StringComparer.Ordinal)];
        var (rBlocks, rAlpha, rBytes) = SortedWords.Pack(readings);

        string[] surfaces = [.. rawEntries
            .Where(e => e.Surface != e.Reading && e.Surface != Kana.ToKatakana(e.Reading))
            .Select(e => e.Surface)
            .Distinct()
            .Order(StringComparer.Ordinal)];
        var (sBlocks, sAlpha, sBytes) = WrittenForms.Pack(surfaces);
        var surfaceIndex = surfaces.Index().ToDictionary(x => x.Item, x => x.Index);

        var classes = new List<RawClass>();
        var classIndex = new Dictionary<RawClass, ushort>();
        var entryStarts = new int[readings.Length + 1];
        var byReading = rawEntries.ToLookup(e => e.Reading);
        var entries = new List<RawEntry>();
        for (int ri = 0; ri < readings.Length; ri++)
        {
            entryStarts[ri] = entries.Count;
            foreach (var e in byReading[readings[ri]])
            {
                var rc = new RawClass(e.Lid, e.Rid, WordFlags.None);
                if (!classIndex.TryGetValue(rc, out var ci))
                {
                    ci = (ushort)classes.Count;
                    classes.Add(rc);
                    classIndex[rc] = ci;
                }
                var surf = e.Surface == e.Reading ? RawEntry.AsRead
                    : e.Surface == Kana.ToKatakana(e.Reading) ? RawEntry.InKatakana
                    : new UInt24(surfaceIndex[e.Surface]);
                entries.Add(new RawEntry { Class = ci, Cost = e.Cost, Surface = surf });
            }
        }
        entryStarts[readings.Length] = entries.Count;

        var (eBlocks, eAlpha, eBytes) = SortedWords.Pack([]);

        var sections = new byte[SystemDictionary.SectionCount][];
        sections[(int)SystemDictionary.Section.PosOffsets] = MemoryMarshal.AsBytes(posOffsets.AsSpan()).ToArray();
        sections[(int)SystemDictionary.Section.PosChars] = MemoryMarshal.AsBytes(posChars.ToString().AsSpan()).ToArray();
        sections[(int)SystemDictionary.Section.Connection] = ConnectionTable.Pack(connCosts, posCount);
        sections[(int)SystemDictionary.Section.Boundary] = boundary;
        sections[(int)SystemDictionary.Section.ReadingBlocks] = rBlocks;
        sections[(int)SystemDictionary.Section.ReadingAlphabet] = rAlpha;
        sections[(int)SystemDictionary.Section.Readings] = rBytes;
        sections[(int)SystemDictionary.Section.EntryStarts] = PackedStarts.Pack(entryStarts);
        sections[(int)SystemDictionary.Section.Entries] = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(entries)).ToArray();
        sections[(int)SystemDictionary.Section.Classes] = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(classes)).ToArray();
        sections[(int)SystemDictionary.Section.SurfaceBlocks] = sBlocks;
        sections[(int)SystemDictionary.Section.SurfaceAlphabet] = sAlpha;
        sections[(int)SystemDictionary.Section.Surfaces] = sBytes;
        sections[(int)SystemDictionary.Section.Spellings] = [];
        sections[(int)SystemDictionary.Section.SpellingChars] = [];
        sections[(int)SystemDictionary.Section.Info] = [];
        sections[(int)SystemDictionary.Section.BySurface] = [];
        sections[(int)SystemDictionary.Section.Weights] = (weights ?? new WordWeights(16)).Bytes.ToArray();
        sections[(int)SystemDictionary.Section.EnglishBlocks] = eBlocks;
        sections[(int)SystemDictionary.Section.EnglishAlphabet] = eAlpha;
        sections[(int)SystemDictionary.Section.EnglishWords] = eBytes;
        sections[(int)SystemDictionary.Section.EnglishRows] = [];
        sections[(int)SystemDictionary.Section.English] = [];
        sections[(int)SystemDictionary.Section.EnglishMeanings] = [];
        sections[(int)SystemDictionary.Section.EnglishLetters] = new byte[LetterCosts.Size * sizeof(short)];

        static int Align(int n) => (n + 3) & ~3;
        int offset = Align(8 + 4 * 2 + SystemDictionary.SectionCount * 8);
        var table = new (int Offset, int Length)[SystemDictionary.SectionCount];
        for (int i = 0; i < sections.Length; i++)
        {
            table[i] = (offset, sections[i].Length);
            offset = Align(offset + sections[i].Length);
        }
        var output = new byte[offset];
        Encoding.ASCII.GetBytes(SystemDictionary.Magic).CopyTo(output, 0);
        int p = 8;
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(p), posCount); p += 4;
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(p), 0); p += 4;
        for (int i = 0; i < sections.Length; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(p), table[i].Offset); p += 4;
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(p), table[i].Length); p += 4;
            sections[i].CopyTo(output, table[i].Offset);
        }
        return output;

        static void SetBit(byte[] bits, int bit) => bits[bit >> 3] |= (byte)(1 << (bit & 7));
    }


    [Fact]
    public static void ConnectionTable_RejectsRanksOutsideThePackedRow()
    {
        var bytes = ConnectionTable.Pack([1, 1, 2, 3], 2);
        using var pinned = new Pinned(bytes);
        int before = 2 * sizeof(ulong) + 3 * sizeof(int) + 2 * sizeof(short);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(before), ushort.MaxValue);
        Assert.Throws<InvalidDataException>(() => new ConnectionTable(bytes, 2));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(before), 0);
        bytes[0] ^= 1;
        Assert.Throws<InvalidDataException>(() => new ConnectionTable(bytes, 2));
    }

    [Fact]
    public static void ConnectionBatches_MatchScalarMinimaIncludingInterleavedTies()
    {
        const int Count = 130;
        short[] costs = [.. Enumerable.Range(0, Count * Count).Select(i => (short)(i % 7 == 0 ? i % 41 - 20 : i / Count % 3))];
        var bytes = ConnectionTable.Pack(costs, Count);
        using var pinned = new Pinned(bytes);
        var table = new ConnectionTable(bytes, Count);
        var batch = new ConnectionTable.Batch();
        int[] ids = [Count, .. Enumerable.Range(0, Count).Reverse(), Count + 1];
        int[] totals = new int[ids.Length];
        static int Extra(int r, int l) => (r + l) % 3;
        int Scalar(int r, int l) => r < Count && l < Count ? costs[r * Count + l] : Extra(r, l);

        for (int pass = 0; pass < 3; pass++)
        {
            for (int k = 0; k < totals.Length; k++)
                totals[k] = pass switch { 0 => 0, 1 => k % 2 == 0 ? int.MaxValue - k : int.MinValue + k, _ => -Scalar(k, 64) };
            for (int length = 0; length <= ids.Length; length++)
            {
                batch.PrepareRows(table, ids.AsSpan(0, length), totals);
                for (int l = 0; l < ids.Length; l++)
                {
                    (int Total, int Rid) best = (int.MaxValue, -1);
                    foreach (int r in ids.AsSpan(0, length))
                    {
                        int value = totals[r] + Scalar(r, l);
                        if (value < best.Total) best = (value, r);
                    }
                    Assert.Equal(best, batch.BestForColumn(table, l, Extra));
                    Assert.Equal(best.Total, batch.BestCostForColumn(table, l, Extra));
                }
                batch.PrepareColumns(table, ids.AsSpan(0, length), totals);
                for (int r = 0; r < ids.Length; r++)
                {
                    int best = int.MaxValue;
                    foreach (int l in ids.AsSpan(0, length)) best = Math.Min(best, totals[l] + Scalar(r, l));
                    Assert.Equal(best, batch.BestForRow(table, r, Extra));
                }
            }
            batch.PrepareRows(table, ids.AsSpan(1, Count), totals);
            for (int l = 0; l <= Count; l++)
                Assert.Equal(batch.BestForColumn(table, l, Extra).Total, batch.BestCostForColumn(table, l, Extra));
            Array.Reverse(ids);
        }
        foreach (int[] tied in new int[][] { [3, 2, 1], [3, Count, 2, 1], [Count, 3, 2, 1] })
        {
            foreach (int r in tied) totals[r] = -Scalar(r, 64);
            batch.PrepareRows(table, tied, totals);
            Assert.Equal((0, tied[0]), batch.BestForColumn(table, 64, Extra));
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => batch.BestForRow(table, -1, Extra));
        batch.PrepareRows(table, ids, totals);
        Assert.Throws<ArgumentOutOfRangeException>(() => batch.BestForColumn(table, -1, Extra));
        foreach (int id in new[] { -1, totals.Length, int.MaxValue })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => batch.PrepareRows(table, [0, id], totals));
            Assert.Throws<ArgumentOutOfRangeException>(() => batch.PrepareColumns(table, [0, id], totals));
        }
        batch.PrepareRows(table, ids, totals);
        var other = new ConnectionTable(bytes, Count);
        Assert.Throws<InvalidOperationException>(() => batch.BestForColumn(other, 0, Extra));
        Assert.Throws<InvalidOperationException>(() => batch.BestCostForColumn(other, 0, Extra));
        Assert.Throws<ArgumentOutOfRangeException>(() => batch.BestCostForColumn(table, -1, Extra));
        batch.PrepareColumns(table, ids, totals);
        Assert.Throws<InvalidOperationException>(() => batch.BestCostForColumn(table, 0, Extra));
    }

    [Fact]
    public static void ViterbiCost_MatchesEveryTotalWithoutChangingBackPointers()
    {
        using var dict = BuildTestDictionary();
        var converter = new KanaKanjiConverter(dict);
        int extra = dict.Pos.Count + 100;
        static int Extra(int r, int l) => 3 * r - 5 * l;
        var lat = converter.Build("あいうあいう", null, TextBefore.Nothing);
        lat.Connect = Extra;
        int Cost(int r, int l) => r < dict.Pos.Count && l < dict.Pos.Count ? dict.Connection(r, l) : lat.Connect(r, l);
        var nodes = lat.BeginAt.SelectMany(group => group).ToArray();
        Check(0, 6, 0, 0);
        Check(1, 4, extra, 1);
        Check(2, 2, 1, extra);
        Check(0, 0, extra, extra);
        nodes[0].Rid = extra + 100;
        nodes[1].Lid = extra + 200;
        for (int i = 0; i < nodes.Length; i++)
            nodes[i].Cost = i % 3 == 0 ? int.MinValue + i : int.MaxValue - i;
        Check(0, 6, extra, extra);
        Check(1, 5, 0, extra);

        lat.Connect = static (_, _) => int.MaxValue;
        Check(0, 6, extra, 0);
        Check(0, 0, extra, 0);
        lat.BeginAt[0].Clear();
        foreach (var ends in lat.EndAt) ends.RemoveAll(node => node.Begin == 0);
        Check(0, 6, 0, 0);

        void Check(int from, int to, int left, int right)
        {
            var initial = nodes.Select(node => node.Total).ToArray();
            bool reset = lat.NeedsReset;
            var last = converter.Viterbi(lat, from, to, left, right);
            int expected = last is null ? int.MaxValue : last.Total + Cost(last.Rid, right);
            var totals = nodes.Select(node => node.Total).ToArray();
            var previous = nodes.Select(node => node.Prev).ToArray();
            for (int i = 0; i < nodes.Length; i++) nodes[i].Total = initial[i];
            lat.NeedsReset = reset;
            int actual = converter.ViterbiCost(lat, from, to, left, right);
            Assert.Equal(last is null, actual == int.MaxValue);
            Assert.Equal(expected, actual);
            Assert.Equal(totals, nodes.Select(node => node.Total));
            Assert.Equal(previous, nodes.Select(node => node.Prev));
        }
    }

    [Fact]
    public static void Beam_RepeatedWordsAndMixedMeaningsMatchUncachedWeights()
    {
        using var dict = BuildDetectionDictionary(memoMeanings: [7, 8]);
        const uint Memo = EnglishWords.IsEnglish, Empty = Memo | 1;
        var converter = new KanaKanjiConverter(dict).With(new()
        {
            [WordWeights.Next(11, 21)] = -43,
            [WordWeights.Next(12, 21)] = 15,
            [WordWeights.Next(11, 22)] = 19,
            [WordWeights.Near(5, 9)] = 27,
            [WordWeights.Near(5, 7)] = -39,
            [WordWeights.Near(8, 9)] = -83,
            [WordWeights.Near(7, 7)] = -11,
            [WordWeights.Near(8, 8)] = -73,
        });
        List<Node> first =
        [
            new() { Word = 11, Content = 5, Surface = "甲" },
            new() { Word = 12, Content = Memo, Surface = "memo", IsEnglish = true },
            new() { Word = 11, Content = Empty, Surface = "txt", IsEnglish = true },
            new() { Word = 13, Content = 6, Surface = "乙" },
        ];
        List<Node> second =
        [
            new() { Word = 21, Content = 9, Surface = "丙" },
            new() { Word = 22, Content = Memo, Surface = "memo", IsEnglish = true },
            new() { Word = 23, Content = Empty, Surface = "txt", IsEnglish = true },
        ];
        foreach (var a in first) (a.End, a.Lid, a.Rid) = (1, 1, 1);
        foreach (var b in second) (b.Begin, b.End, b.Lid, b.Rid) = (1, 2, 1, 1);
        var lat = new KanaKanjiConverter.Lattice { Reading = "ab", BeginAt = [first, second, []], EndAt = [[], first, second], Connect = dict.Connection };
        foreach (var before in new[] { TextBefore.Nothing, new TextBefore(new Node(), [Memo, 5]), new TextBefore(new Node(), [5, Empty, Memo]) })
        {
            var expected = from a in first
                           let context = new TextBefore(a, [.. before.Content, a.Content])
                           from b in second
                           select (Surface: a.Surface + b.Surface, Cost: converter.Weigh([a], [], before) + converter.Weigh([b], [], context));
            var actual = converter.Search(lat, before, 16);
            Assert.Equal(expected.OrderBy(p => p.Surface, StringComparer.Ordinal),
                actual.Select(p => (p.Surface, p.Cost)).OrderBy(p => p.Surface, StringComparer.Ordinal));
        }
    }

    [Fact]
    public static void Beam_AllThreeDistancesFitForSixteenIndependentPaths()
    {
        using var dict = BuildDetectionDictionary();
        var weights = new Dictionary<ulong, int>();
        var lat = new KanaKanjiConverter.Lattice
        {
            Reading = new string('あ', 34),
            BeginAt = [.. Enumerable.Range(0, 35).Select(_ => new List<Node>())],
            EndAt = [.. Enumerable.Range(0, 35).Select(_ => new List<Node>())],
            Connect = dict.Connection,
        };
        // 位置 33 で初めて合流する経路には、異なる内容語が計 48 個ある。
        for (int i = 1; i <= 16; i++)
        {
            Add(0, i, (uint)i);
            Add(i, i + 16, (uint)i + 16);
            Add(i + 16, 33, (uint)i + 32);
        }
        Add(33, 34, 49);
        var converter = new KanaKanjiConverter(dict).With(weights);
        var paths = converter.Search(lat, TextBefore.Nothing, 16);
        Assert.Equal(16, paths.Count);
        foreach (var path in paths)
            Assert.Equal(converter.Weigh(path.Words, [], TextBefore.Nothing), path.Cost);

        void Add(int begin, int end, uint content)
        {
            var node = new Node { Begin = begin, End = end, Lid = 1, Rid = 1, Word = content + 100, Content = content, Surface = ((char)('あ' + content)).ToString() };
            lat.BeginAt[begin].Add(node);
            lat.EndAt[end].Add(node);
            weights[WordWeights.Near(content, 49)] = (int)content * 5;
        }
    }

    [Fact]
    public static void KeyLattice_KeepsMultiUnitReadingsAcrossRomajiBoundaries()
    {
        using var dict = BuildDetectionDictionary();
        var converter = new KanaKanjiConverter(dict);
        var romaji = new RomajiConverter(RomajiTable.CreateStandard([("qq", "あ"), ("qqq", "い")]));
        var vocab = new KeyVocabulary(dict, LanguageLexicon.Load(dict, romaji), romaji, new KeyConnections(dict, converter.English), null);
        foreach (var (keys, surface) in new[] { ("aiu", "亜胃有"), ("tan", "単"), ("tanni", "単に"), ("mitoujr", "未踏JR"), ("qqiu", "亜胃有") })
        {
            foreach (string tail in new[] { "", "!", "2", " あ" })
            {
                var lat = KeyLattice.Build(vocab, keys + tail, 0, true, new DetectionOptions(), null);
                var match = Assert.Single(lat.BeginAt[0].OfType<KeyNode>(), n => n.End == keys.Length && n.Surface == surface);
                if (keys == "tanni") Assert.Equal([2], match.LoneNs);
            }
        }
        var partial = KeyLattice.Build(vocab, "qq", 0, true, new DetectionOptions(), null);
        Assert.DoesNotContain(partial.BeginAt[0], n => n.Surface == "あ");
        var whole = KeyLattice.Build(vocab, "qqi", 0, true, new DetectionOptions(), null);
        Assert.Contains(whole.BeginAt[0], n => n.End == 3 && n.Surface == "愛");
    }

    [Fact]
    public static void Beam_MatchesEveryScalarPathWithSharedConnectionsAndMixedContexts()
    {
        using var dict = BuildDetectionDictionary();
        var weights = new Dictionary<ulong, int>
        {
            [WordWeights.Next(WordNames.EnglishId, 21)] = 147,
            [WordWeights.Near(5, 7)] = -210,
            [WordWeights.Near(8, 7)] = 350,
            [WordWeights.Next(12, 22)] = 73,
        };
        var converter = new KanaKanjiConverter(dict).With(weights);
        int extra = dict.Pos.Count;
        List<Node> first =
        [
            new() { Surface = "A", Word = 11, Content = 5, IsEnglish = true, Lid = 1, Rid = extra },
            new() { Surface = "B", Word = 12, Content = 6, Flags = WordFlags.Meltype, Lid = 1, Rid = 1 },
            new() { Surface = "C", Word = 13, Lid = 2, Rid = extra },
            new() { Surface = "D", Word = 14, Content = 9, Lid = 1, Rid = 1 },
        ];
        List<Node> second =
        [
            new() { Surface = "X", Word = 21, Content = 7, Lid = 4, Rid = 1 },
            new() { Surface = "Y", Word = 22, Lid = extra, Rid = extra, IsEnglish = true },
            new() { Surface = "Z", Word = 23, Lid = 4, Rid = 1 },
        ];
        foreach (var a in first) a.End = 1;
        foreach (var b in second) (b.Begin, b.End) = (1, 2);
        static int Extra(int r, int l) => 5 * r + 7 * l;
        int Cost(int r, int l) => r < extra && l < extra ? dict.Connection(r, l) : Extra(r, l);
        var lat = new KanaKanjiConverter.Lattice { Reading = "ab", BeginAt = [first, second, []], EndAt = [[], first, second], Connect = Extra };
        foreach (var before in new[] { TextBefore.Nothing, new TextBefore(new Node(), [8, EnglishWords.IsEnglish]) })
        {
            var expected = new List<(string Surface, int Cost)>();
            foreach (var a in first)
            {
                int firstCost = Cost(0, a.Lid) + converter.Weigh([a], [], before);
                var content = before.Content.ToList();
                if (a.Content != 0) content.Add(a.Content);
                foreach (var b in second)
                {
                    int cost = firstCost + Cost(a.Rid, b.Lid) + converter.Weigh([b], [], new TextBefore(a, content)) + Cost(b.Rid, 0);
                    if (a.Flags.HasFlag(WordFlags.Meltype) && dict.Pos.Kind(b.Lid) == PosKind.Suffix) cost += 900;
                    if (a.Lid == 2 && b.IsEnglish && content.Count != 0 && (content[^1] & EnglishWords.IsEnglish) != 0) cost -= 2000;
                    expected.Add((a.Surface + b.Surface, cost));
                }
            }
            var actual = converter.Search(lat, before, 16);
            Assert.Equal(expected.OrderBy(p => p.Surface, StringComparer.Ordinal),
                actual.Select(p => (p.Surface, p.Cost)).OrderBy(p => p.Surface, StringComparer.Ordinal));
        }
    }

    [Fact]
    public static void ToKana_MatchesFlushedConversionWithCustomRulesAndPartialUnits()
    {
        foreach (var table in new[] { RomajiTable.CreateStandard(), RomajiTable.CreateStandard(
            [("n", "ン"), ("ny", "にゃ"), ("é", "特"), ("abc", "長い出力"), ("q", new string('字', 600))]) })
        {
            var converter = new RomajiConverter(table);
            foreach (var raw in new[] { "", "n", "N", "Nn", "xna", "n'", "nk", "ny", "ABC", "É", "kKyOu", "www", "aQ!?あ🍣", "q", "tt", "Sh", "Z-", new string('N', 700) })
            {
                var expected = converter.Convert(raw, flush: true).Kana;
                Assert.Equal(expected, converter.ToKana(raw));
                var buf = new char[expected.Length];
                Assert.Equal(expected.Length, converter.ToKana(raw, buf));
                Assert.Equal(expected, new string(buf));
                if (buf.Length > 0) Assert.Equal(expected.Length, converter.ToKana(raw, buf.AsSpan(1)));
            }
        }
    }

    [Fact]
    public static void ToKana_ShortMixedInputWritesWithoutAllocating()
    {
        var converter = new RomajiConverter(RomajiTable.CreateStandard());
        Span<char> destination = stackalloc char[64];
        const string Raw = "KYOu?!🍣nnZ";
        var expected = converter.Convert(Raw, flush: true).Kana;
        converter.ToKana(Raw, destination);
        long before = GC.GetAllocatedBytesForCurrentThread();
        int length = converter.ToKana(Raw, destination);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(expected, destination[..length].ToString());
        Assert.Equal(0, allocated);
    }

    [Fact]
    public static void HalfWidthKatakana_MatchesScalarForEveryBmpCharacter()
    {
        const string full = "ヲァィゥェォャュョッーアイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワン";
        const string voiced = "ガギグゲゴザジズゼゾダヂヅデドバビブベボヴヷヺ";
        const string bases = "ｶｷｸｹｺｻｼｽｾｿﾀﾁﾂﾃﾄﾊﾋﾌﾍﾎｳﾜｦ";
        var map = new Dictionary<char, string>();
        for (int i = 0; i < full.Length; i++) map[full[i]] = ((char)(0xFF66 + i)).ToString();
        for (int i = 0; i < voiced.Length; i++) map[voiced[i]] = bases[i] + "ﾞ";
        foreach (var (c, h) in "パピプペポ".Zip("ﾊﾋﾌﾍﾎ")) map[c] = h + "ﾟ";
        foreach (var (c, h) in "ヮヵヶヰヱ。「」、・゛゜".Zip("ﾜｶｹｲｴ｡｢｣､･ﾞﾟ")) map[c] = h.ToString();
        var bmp = new char[65536];
        var expected = new StringBuilder();
        for (int i = 0; i < bmp.Length; i++)
        {
            bmp[i] = (char)i;
            char c = ScalarToKatakana(bmp.AsSpan(i, 1))[0];
            string half = map.GetValueOrDefault(c) ?? Kana.ToHalfWidthChar(c).ToString();
            Assert.Equal(half, Kana.ToHalfWidthKatakana(bmp.AsSpan(i, 1)));
            expected.Append(half);
        }
        Assert.Equal(expected.ToString(), Kana.ToHalfWidthKatakana(bmp));
    }

    [Fact]
    public static void ConnectionTable_BatchAndColumnMatchIndexerExhaustively()
    {
        const int Count = 130;
        short[] costs = [.. Enumerable.Range(0, Count * Count).Select(i => (short)(i * 31 % 11 < 8 ? i / Count * 10 - 500 : i % 7919 - 3000))];
        var bytes = ConnectionTable.Pack(costs, Count);
        using var pinned = new Pinned(bytes);
        var table = new ConnectionTable(bytes, Count);

        var batch = new ConnectionTable.Batch();
        int[] totals = new int[Count];
        for (int r = 0; r < Count; r++)
        {
            batch.PrepareRows(table, [r], totals);
            for (int l = 0; l < Count; l++)
                Assert.Equal((table[r, l], r), batch.BestForColumn(table, l, static (_, _) => throw new InvalidOperationException()));
        }
        for (int l = 0; l < Count; l++)
        {
            var col = table.GetColumn(l);
            for (int r = 0; r < Count; r++)
                Assert.Equal(table[r, l], col[r]);
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = table[-1, 0]; });
        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = table[Count, 0]; });
        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = table.GetColumn(-1); });
        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = table.GetColumn(Count); });
        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = table[0, -1]; });
        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = table[0, Count]; });
        Assert.Throws<ArgumentOutOfRangeException>(() => { var col = table.GetColumn(0); _ = col[-1]; });
        Assert.Throws<ArgumentOutOfRangeException>(() => { var col = table.GetColumn(0); _ = col[Count]; });
    }

    [Fact]
    public static void MinSurfaceCost_MatchesWrittenAsAndAllocatesZeroBytes()
    {
        using var dict = BuildRichTestDictionary();
        string[] probes =
        [
            "あいう",
            "アイウ",
            "亜胃有",
            "あア",
            "かー",
            "カー",
            "ゔぁ",
            "ヴァ",
            "ゝ",
            "ヽ",
            "ゞ",
            "ヾ",
            "別読",
            "歯",
            "ないよみ",
            "ナイス",
            "未知漢字",
            "",
        ];
        foreach (var surface in probes)
        {
            var entries = dict.WrittenAs(surface);
            int? expected = entries.Count == 0 ? null : entries.Min(e => e.Cost);
            Assert.Equal(expected, dict.MinSurfaceCost(surface));
        }
        // かな表記では略称の読み・誤記・記号を除く。
        Assert.Equal(400, dict.MinSurfaceCost("あいう"));
        Assert.Equal(380, dict.MinSurfaceCost("アイウ"));
        Assert.Equal(190, dict.MinSurfaceCost("亜胃有"));

        // ひらがな・カタカナ・表記索引の各経路を計測前に通す。
        _ = dict.MinSurfaceCost("あいう");
        _ = dict.MinSurfaceCost("アイウ");
        _ = dict.MinSurfaceCost("亜胃有");
        _ = dict.MinSurfaceCost("未知漢字");

        long before = GC.GetAllocatedBytesForCurrentThread();
        int sum = 0;
        for (int i = 0; i < 100; i++)
        {
            sum += dict.MinSurfaceCost("あいう") ?? 0;
            sum += dict.MinSurfaceCost("アイウ") ?? 0;
            sum += dict.MinSurfaceCost("亜胃有") ?? 0;
            sum += dict.MinSurfaceCost("未知漢字") ?? 0;
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(100 * (400 + 380 + 190), sum);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public static void WordWeights_CacheEntryIs16Bytes()
    {
        Assert.Equal(16, WordWeights.CacheEntrySize);
    }

    [Fact]
    public static void WordWeights_IdWithReading_MatchesStringInterpolation()
    {
        (string Stem, string Surface, string Reading, char Kind)[] cases =
        [
            ("歯", "歯", "し", 'n'),
            ("生", "生まれ", "うまれ", 'v'),
            ("〈人名〉", "田中", "たなか", 'p'),
            ("あ", "あ", "あ", '\0'),
            ("", "", "", 'n'),
        ];
        foreach (var (stem, surface, reading, kind) in cases)
        {
            uint expected = WordWeights.Id(WordNames.WithReading(stem, surface, reading), kind);
            uint actual = WordWeights.IdWithReading(stem, WordNames.ReadingOfStem(stem, surface, reading), kind);
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public static void Identify_CachePreservesResultsLazySurfaceAndDictIsolation()
    {
        using var dict1 = BuildRichTestDictionary(costShift: 0);
        using var dict2 = BuildRichTestDictionary(costShift: 100, swapPos: true);
        var search1 = new KanaKanjiConverter(dict1);
        var search2 = new KanaKanjiConverter(dict2);

        int entryCount = dict1.EntryRange(dict1.Readings.Count - 1).End;
        var uncached1 = new Node[entryCount];
        for (int e = 0; e < entryCount; e++)
        {
            int ri = Enumerable.Range(0, dict1.Readings.Count).First(r =>
            {
                var (s, end) = dict1.EntryRange(r);
                return e >= s && e < end;
            });
            var reading = dict1.Readings[ri];
            var entry = dict1.LoadEntry(e);
            var expected = new Node
            {
                Lid = entry.Lid,
                Rid = entry.Rid,
                Flags = entry.Flags,
                OtherReading = (entry.Flags & WordFlags.OtherReading) != 0 ? reading : null,
                Surface = dict1.Surface(entry.Surface, reading),
            };
            search1.Identify(expected);
            uncached1[e] = expected;

            // キャッシュに無いときも、あるときも結果は同じ。
            var miss = new Node
            {
                EntryIndex = e,
                Lid = entry.Lid,
                Rid = entry.Rid,
                Flags = entry.Flags,
                OtherReading = (entry.Flags & WordFlags.OtherReading) != 0 ? reading : null,
            };
            miss.SetLazySurface(dict1, entry.Surface, reading, 0, reading.Length);
            search1.Identify(miss);
            Assert.Equal((expected.Word, expected.Content, expected.Counter, expected.Leans), (miss.Word, miss.Content, miss.Counter, miss.Leans));

            var hit = new Node
            {
                EntryIndex = e,
                Lid = entry.Lid,
                Rid = entry.Rid,
                Flags = entry.Flags,
                OtherReading = (entry.Flags & WordFlags.OtherReading) != 0 ? reading : null,
            };
            hit.SetLazySurface(dict1, entry.Surface, reading, 0, reading.Length);
            search1.Identify(hit);
            Assert.False(hit.IsSurfaceMaterialized);
            Assert.Equal((expected.Word, expected.Content, expected.Counter, expected.Leans), (hit.Word, hit.Content, hit.Counter, hit.Leans));
        }

        // キャッシュにあれば、表記の文字列を作らずに引ける。
        var zeroEntry = dict1.LoadEntry(0);
        var zeroReading = dict1.Readings[0];
        var warmHit = new Node { EntryIndex = 0, Lid = zeroEntry.Lid, Rid = zeroEntry.Rid, Flags = zeroEntry.Flags };
        warmHit.SetLazySurface(dict1, zeroEntry.Surface, zeroReading, 0, zeroReading.Length);
        search1.Identify(warmHit);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        warmHit.Word = 0;
        warmHit.Content = 0;
        warmHit.Counter = 0;
        warmHit.Leans = false;
        search1.Identify(warmHit);
        long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        Assert.Equal(0, allocDelta);
        Assert.False(warmHit.IsSurfaceMaterialized);

        // 同じ語番号でも、品詞を入れ替えた別の辞書の結果は使わない。
        var d2Entry = dict2.LoadEntry(0);
        var d2Reading = dict2.Readings[0];
        var node2 = new Node { EntryIndex = 0, Lid = d2Entry.Lid, Rid = d2Entry.Rid, Flags = d2Entry.Flags };
        node2.SetLazySurface(dict2, d2Entry.Surface, d2Reading, 0, d2Reading.Length);
        search2.Identify(node2);
        var node2Uncached = new Node { Lid = d2Entry.Lid, Rid = d2Entry.Rid, Flags = d2Entry.Flags, Surface = dict2.Surface(d2Entry.Surface, d2Reading) };
        search2.Identify(node2Uncached);
        Assert.Equal((node2Uncached.Word, node2Uncached.Content, node2Uncached.Counter, node2Uncached.Leans),
            (node2.Word, node2.Content, node2.Counter, node2.Leans));

        // 別の辞書でキャッシュが入れ替わった後も最初の辞書の答えは変わらない。
        var node1Again = new Node { EntryIndex = 0, Lid = zeroEntry.Lid, Rid = zeroEntry.Rid, Flags = zeroEntry.Flags };
        node1Again.SetLazySurface(dict1, zeroEntry.Surface, zeroReading, 0, zeroReading.Length);
        search1.Identify(node1Again);
        Assert.Equal((uncached1[0].Word, uncached1[0].Content, uncached1[0].Counter, uncached1[0].Leans),
            (node1Again.Word, node1Again.Content, node1Again.Counter, node1Again.Leans));
    }

    [Fact]
    public static void Search_UnpooledNodesDoNotKeepDisposedDictionaryAlive()
    {
        var weak = SearchOnce();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(weak.IsAlive);

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference SearchOnce()
        {
            using var dict = BuildDetectionDictionary();
            var converter = new KanaKanjiConverter(dict);
            var romaji = new RomajiConverter(RomajiTable.CreateStandard());
            var detector = new LanguageDetector(LanguageLexicon.Load(dict, romaji), romaji, converter);
            Assert.NotEmpty(detector.Explain("aiu"));
            return new WeakReference(dict);
        }
    }

    [Fact]
    public static void Identify_ThreadStaticCacheDoesNotRetainDisposedDictionary()
    {
        WeakReference weak = IdentifyAndDisposeTempDictionary();
        // 同じスレッドで別の辞書を引いてから、使い終えた辞書を回収する。
        using var live = BuildRichTestDictionary();
        var conv = new KanaKanjiConverter(live);
        var entry = live.LoadEntry(0);
        var n = new Node { EntryIndex = 0, Lid = entry.Lid, Rid = entry.Rid, Flags = entry.Flags, Surface = live.Surface(entry.Surface, live.Readings[0]) };
        conv.Identify(n);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(weak.IsAlive);

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference IdentifyAndDisposeTempDictionary()
        {
            var dict = BuildRichTestDictionary();
            var conv = new KanaKanjiConverter(dict);
            var entry = dict.LoadEntry(0);
            var n = new Node { EntryIndex = 0, Lid = entry.Lid, Rid = entry.Rid, Flags = entry.Flags, Surface = dict.Surface(entry.Surface, dict.Readings[0]) };
            conv.Identify(n);
            dict.Dispose();
            return new WeakReference(dict);
        }
    }

    [Fact]
    public static void LanguageLexicon_Cheapest_CacheMatchesLinearScanAcrossDictionaries()
    {
        using var dict1 = BuildRichTestDictionary(englishCostBase: 4000);
        using var dict2 = BuildRichTestDictionary(englishCostBase: 5500);
        var romaji = new MeltCore.Romaji.RomajiConverter(MeltCore.Romaji.RomajiTable.CreateStandard());
        var lex1 = LanguageLexicon.Load(dict1, romaji);
        var lex2 = LanguageLexicon.Load(dict2, romaji);

        var rangeLarge1 = lex1.Listed.StartingWith("aa");
        var rangeLarge2 = lex2.Listed.StartingWith("aa");
        Assert.True(rangeLarge1.End - rangeLarge1.First >= 32);

        EnglishWord ExpectedCheapest(LanguageLexicon lex, (int First, int End) range)
        {
            var cheapest = new EnglishWord();
            for (int i = range.First; i < range.End; i++)
                cheapest = cheapest.OrCheaper(lex.Word(lex.Listed[i], i, false));
            return cheapest;
        }

        var exp1 = ExpectedCheapest(lex1, rangeLarge1);
        var exp2 = ExpectedCheapest(lex2, rangeLarge2);

        for (int pass = 0; pass < 3; pass++)
        {
            Assert.Equal(exp1, lex1.Cheapest(rangeLarge1));
            Assert.Equal(exp2, lex2.Cheapest(rangeLarge2));
            var sub = (rangeLarge1.First, rangeLarge1.First + 10);
            Assert.Equal(ExpectedCheapest(lex1, sub), lex1.Cheapest(sub));
        }
    }

    [Fact]
    public static void PosTable_PrecomputedFlagsAndSentenceEndMatchReferencePredicates()
    {
        string[] features =
        [
            "BOS/EOS,*,*,*,*,*,*",
            "助詞,格助詞,一般,*,*,*,*",
            "名詞,接尾,一般,*,*,*,*",
            "名詞,非自立,一般,*,*,*,*",
            "名詞,接尾,助数詞,*,*,*,*",
            "名詞,代名詞,一般,*,*,*,の",
            "名詞,数,漢数字,*,*,*,万",
            "名詞,数,漢数字,*,*,*,億",
            "名詞,数,漢数字,*,*,*,兆",
            "名詞,数,漢数字,*,*,*,百",
            "動詞,自立,*,*,五段・カ行イ音便,連用タ接続,*",
            "動詞,自立,*,*,一段,未然形,*",
            "動詞,自立,*,*,一段,連用形,*",
            "動詞,自立,*,*,一段,基本形,*",
            "形容詞,自立,*,*,形容詞・アウオ段,仮定形,*",
            "形容詞,接尾,*,*,形容詞・アウオ段,未然ヌ接続,*",
            "動詞,接尾,*,*,一段,未然レル接続,*",
            "動詞,非自立,*,*,一段,連用形,*",
            "感動詞,*,*,*,*,*,*",
            "フィラー,*,*,*,*,*,*",
            "副詞,一般,*,*,*,*,*",
            "連体詞,*,*,*,*,*,*",
            "名詞,副詞可能,*,*,*,*,*",
            "名詞,一般,あと,*,*,*,*",
            "名詞,固有名詞,人名,姓,*,*,*",
            "名詞,固有名詞,地域,一般,*,*,*",
            "記号,句点,*,*,*,*,!",
            "記号,句点,*,*,*,*,?",
            "記号,句点,*,*,*,*,。",
            "記号,句点,*,*,*,*,…",
            "",
            "短,い",
        ];
        var pos = new PosTable(features);

        for (int id = -1; id <= pos.Count + 1; id++)
        {
            bool inRange = (uint)id < (uint)pos.Count;
            string f = pos.Feature(id);
            string[] fields = inRange ? pos.Fields(id).ToArray() : [];
            PosKind kind = pos.Kind(id);

            bool expNeedsWordBefore = kind == PosKind.Particle
                || kind == PosKind.Suffix && !f.StartsWith("名詞,非自立", StringComparison.Ordinal)
                || f.EndsWith(",の", StringComparison.Ordinal)
                || (inRange && fields is ["名詞", "数", "漢数字", .., "万" or "億" or "兆"]);
            bool expIsStem = kind is PosKind.Verb or PosKind.Adjective && fields.Length > 5
                && fields[5] is "連用タ接続" or "未然形" or "未然ヌ接続" or "未然レル接続" or "仮定形";
            bool expIsCounter = f.StartsWith("名詞,接尾,助数詞", StringComparison.Ordinal);
            bool expIsVerbOrAdj = fields.Length > 0 && fields[0] is "動詞" or "形容詞";
            bool expIsNonNounSuffix = kind == PosKind.Suffix && (fields.Length == 0 || fields[0] != "名詞");
            bool expIsOpeningPos = fields is ["感動詞" or "フィラー" or "副詞" or "連体詞", ..]
                or ["名詞", "代名詞" or "副詞可能", ..]
                or ["名詞", "一般", "あと", ..];
            bool expIsShortIchidanStem = fields is ["動詞", "自立", _, _, "一段", "連用形" or "未然形", ..];
            bool expIsNonIndependentNoun = f.StartsWith("名詞,非自立", StringComparison.Ordinal);
            bool expIsProperPersonOrPlace = fields is ["名詞", "固有名詞", "人名" or "地域", ..];

            Assert.Equal(expNeedsWordBefore, pos.NeedsWordBefore(id));
            Assert.Equal(expIsStem, pos.IsStem(id));
            Assert.Equal(expIsCounter, pos.IsCounter(id));
            Assert.Equal(expIsVerbOrAdj, pos.IsVerbOrAdj(id));
            Assert.Equal(expIsNonNounSuffix, pos.IsNonNounSuffix(id));
            Assert.Equal(expIsOpeningPos, pos.IsOpeningPos(id));
            Assert.Equal(expIsShortIchidanStem, pos.IsShortIchidanStem(id));
            Assert.Equal(expIsNonIndependentNoun, pos.IsNonIndependentNoun(id));
            Assert.Equal(expIsProperPersonOrPlace, pos.IsProperPersonOrPlace(id));
        }

        foreach (var mark in (string[])["!", "！", "?", "？", ".", "。", "...", "……", ""])
        {
            int expected = pos.Find("記号,句点,*,*,*,*," + mark.AsSpan() switch
            {
                ['!' or '！'] => '!',
                ['?' or '？'] => '?',
                [_] => '。',
                _ => '…',
            });
            Assert.Equal(expected, pos.SentenceEnd(mark));
        }
    }

    [Fact]
    public static void Offer_InPlaceDuplicateReplacementMatchesReferenceTieBreaking()
    {
        static void ReferenceOffer(Span<KanaKanjiConverter.Hypothesis> beam, ref int count, in KanaKanjiConverter.Hypothesis h)
        {
            if (count == beam.Length && beam[count - 1].Bound <= h.Bound) return;
            for (int i = 0; i < count; i++)
            {
                ref var o = ref beam[i];
                if (o.Rid != h.Rid || o.Last != h.Last || o.K1 != h.K1 || o.K2 != h.K2 || o.K3 != h.K3) continue;
                if (o.Bound <= h.Bound) return;
                beam[(i + 1)..count].CopyTo(beam[i..]);
                count--;
                break;
            }
            if (count == beam.Length) count--;
            int at = count++;
            for (; at > 0 && beam[at - 1].Bound > h.Bound; at--) beam[at] = beam[at - 1];
            beam[at] = h;
        }

        var rng = new Random(42);
        for (int trial = 0; trial < 200; trial++)
        {
            int cap = trial % 3 == 0 ? 4 : 16;
            var expectedBeam = new KanaKanjiConverter.Hypothesis[cap];
            var actualBeam = new KanaKanjiConverter.Hypothesis[cap];
            int expectedCount = 0, actualCount = 0;

            for (int step = 0; step < 50; step++)
            {
                int keyBucket = rng.Next(6);
                var h = new KanaKanjiConverter.Hypothesis
                {
                    Node = new Node { Cost = step },
                    Prev = step,
                    Bound = rng.Next(10),
                    Rid = keyBucket % 3,
                    Last = (uint)(keyBucket / 3 + 1),
                    K1 = (uint)rng.Next(2),
                    K2 = 0,
                    K3 = 0,
                };
                ReferenceOffer(expectedBeam, ref expectedCount, h);
                KanaKanjiConverter.Offer(actualBeam, ref actualCount, h);

                Assert.Equal(expectedCount, actualCount);
                for (int i = 0; i < expectedCount; i++)
                {
                    Assert.Equal(expectedBeam[i].Bound, actualBeam[i].Bound);
                    Assert.Equal(expectedBeam[i].Prev, actualBeam[i].Prev);
                    Assert.Equal(expectedBeam[i].Rid, actualBeam[i].Rid);
                    Assert.Equal(expectedBeam[i].Last, actualBeam[i].Last);
                }
            }
        }
    }

    [Fact]
    public static void TextOf_Handles0To5WordsAndInDigitsBoundaries()
    {
        static string ReferenceTextOf(List<Node> words, bool inDigits, Node? before = null, Node? after = null)
        {
            if (words.Count == 0) return "";
            if (words.Count == 1 && words[0].InDigits is null) return words[0].Surface;
            var sb = new StringBuilder();
            for (int i = 0; i < words.Count; i++)
            {
                var word = words[i];
                if (word.InDigits is { } digits
                    && (inDigits || After(i) is > '\0' and < '\u0080') && !Meet(Before(i), digits[0]) && !Meet(digits[^1], After(i)))
                    sb.Append(digits);
                else
                    sb.Append(word.Surface);
            }
            return sb.ToString();

            char Before(int i) => (i > 0 ? words[i - 1] : before) is { Surface: [.., var last] } ? last : '\0';
            char After(int i) => (i + 1 < words.Count ? words[i + 1] : after) is { Surface: [var first, ..] } ? first : '\0';
            static bool Meet(char a, char b) => NumberNotation.IsNumeral(a) && NumberNotation.IsNumeral(b);
        }

        List<Node>[] plainCases =
        [
            [],
            [new() { Surface = "今日" }],
            [new() { Surface = "今日" }, new() { Surface = "は" }],
            [new() { Surface = "今日" }, new() { Surface = "は" }, new() { Surface = "晴れ" }],
            [new() { Surface = "今日" }, new() { Surface = "は" }, new() { Surface = "とても" }, new() { Surface = "晴れ" }],
            [new() { Surface = "今日" }, new() { Surface = "は" }, new() { Surface = "とても" }, new() { Surface = "良い" }, new() { Surface = "天気" }],
        ];
        foreach (var words in plainCases)
        {
            Assert.Equal(ReferenceTextOf(words, false), KanaKanjiConverter.TextOf(words, false));
            Assert.Equal(ReferenceTextOf(words, true), KanaKanjiConverter.TextOf(words, true));
        }

        var num = new Node { Surface = "二十五", InDigits = "25" };
        var pct = new Node { Surface = "%" };
        var three = new Node { Surface = "三" };
        var hundred = new Node { Surface = "百", InDigits = "100" };
        var beforeNum = new Node { Surface = "1" };
        var afterAscii = new Node { Surface = "a" };

        List<(List<Node> Words, bool InDigits, Node? Before, Node? After)> digitCases =
        [
            ([num], false, null, null),
            ([num], true, null, null),
            ([num, pct], false, null, null),
            ([num], false, null, afterAscii),
            ([num], true, beforeNum, null),
            ([three, hundred], true, null, null),
            ([new() { Surface = "第" }, num, new() { Surface = "回" }, new() { Surface = "大会" }], true, null, null),
        ];
        foreach (var (words, inDigits, before, after) in digitCases)
            Assert.Equal(ReferenceTextOf(words, inDigits, before, after), KanaKanjiConverter.TextOf(words, inDigits, before, after));
    }

    [Fact]
    public static void RomajiTable_FlatTrieMatchesReferenceAcrossStandardCustomAndNonAscii()
    {
        (string Label, (string Input, string Output)[]? Own)[] tableSpecs =
        [
            ("standard", null),
            ("custom-ascii", [("x", "っ"), ("ka", "ヵ"), ("qwa", "くぁ"), ("longrule", "あいう")]),
            ("custom-non-ascii", [("kあ", "X"), ("あ", "ア"), ("z+", "➕")]),
        ];

        string[] probes =
        [
            "", "a", "k", "ka", "ky", "kya", "kyouk", "n", "nn", "n'", "na", "nb", "n-",
            "t", "tc", "tch", "tt", "ltu", "x", "xtu", "z", "z.", "z/", "z>", "z+",
            "q", "qw", "qwa", "l", "lo", "long", "longrule", "longrulex",
            "1", "1a", "A", "あ", "kあ", "kい", "xあ", "zz", "ab",
        ];

        foreach (var (_, own) in tableSpecs)
        {
            var refRules = BuildReferenceRules(own);
            var refPrefixes = refRules.Values
                .SelectMany(r => Enumerable.Range(1, r.Input.Length - 1).Select(len => (Keys: r.Input[..len], Kana: r.Output[0])))
                .ToLookup(p => p.Keys, p => p.Kana)
                .ToDictionary(p => p.Key, p => string.Concat(p.Distinct()), StringComparer.Ordinal);
            var table = RomajiTable.CreateStandard(own);
            var converter = new RomajiConverter(table);

            foreach (var p in probes)
            {
                bool expTry = refRules.TryGetValue(p, out var expRule);
                bool actTry = table.TryGet(p, out var actRule);
                Assert.Equal(expTry, actTry);
                if (expTry) Assert.Equal(expRule, actRule);
                Assert.Equal(expTry, table.Contains(p));
                Assert.Equal(refPrefixes.ContainsKey(p), table.IsPrefix(p));
                Assert.Equal(refPrefixes.GetValueOrDefault(p, "").Order(), table.Beginnings(p).Order());

                for (int start = 0; start <= p.Length; start++)
                {
                    var expectedUnit = ReferenceUnitAt(refRules, refPrefixes, p, start);
                    var actualUnit = converter.UnitAt(p, start);
                    Assert.Equal(expectedUnit, actualUnit);
                }
            }
        }

        // 標準のローマ字表で ASCII の打鍵列を読むときは割り当てが無い。
        var std = new RomajiConverter(RomajiTable.CreateStandard());
        Assert.Equal("かきくけこっ", std.Table.Beginnings("k"));
        _ = std.UnitAt("kya", 0);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        int sum = 0;
        for (int i = 0; i < 200; i++)
        {
            var u = std.UnitAt("kyou", 0);
            sum += u?.RawEnd ?? 0;
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        Assert.Equal(200 * 3, sum);
        Assert.Equal(0, allocated);

        static Dictionary<string, RomajiRule> BuildReferenceRules((string Input, string Output)[]? own)
        {
            // 標準の表を接頭辞からたどり、独自の規則を重ねて比較用の表にする。
            var std = RomajiTable.CreateStandard();
            var rules = new Dictionary<string, RomajiRule>(StringComparer.Ordinal);
            const string ascii = "abcdefghijklmnopqrstuvwxyz'-~/.,[]><";
            void Probe(string prefix, int depth)
            {
                if (prefix.Length > 0 && std.TryGet(prefix, out var r)) rules[prefix] = r;
                if (depth >= 4 || (prefix.Length > 0 && !std.IsPrefix(prefix))) return;
                foreach (char c in ascii) Probe(prefix + c, depth + 1);
            }
            Probe("", 0);
            foreach (var (input, output) in own ?? [])
                if (input.Length > 0 && output.Length > 0)
                    rules[input.ToLowerInvariant()] = new RomajiRule(input.ToLowerInvariant(), output, "");
            return rules;
        }

        static RomajiUnit? ReferenceUnitAt(Dictionary<string, RomajiRule> rules, Dictionary<string, string> prefixes, ReadOnlySpan<char> lower, int start)
        {
            RomajiRule? longest = null;
            for (int end = start + 1; end <= lower.Length; end++)
            {
                var typed = lower[start..end].ToString();
                if (rules.TryGetValue(typed, out var rule)) longest = rule;
                if (prefixes.ContainsKey(typed)) continue;
                return longest is { } r
                    ? new RomajiUnit(start, start + r.Input.Length - r.Remain.Length, r.Output, true)
                    : new RomajiUnit(start, start + 1, lower.Slice(start, 1).ToString(), false);
            }
            return null;
        }
    }

    [Fact]
    public static void KeyNode_ReadingIndexMaterializesLazySurfaceMixedAsciiAndOtherReading()
    {
        using var dict = BuildDetectionDictionary();
        var romaji = new RomajiConverter(RomajiTable.CreateStandard());
        var lexicon = LanguageLexicon.Load(dict, romaji);
        var converter = new KanaKanjiConverter(dict);
        var vocab = new KeyVocabulary(dict, lexicon, romaji, new KeyConnections(dict, converter.English), null);

        // SortedWords.Read は文字列を作らず、添字で引いた読みと一致する。
        Span<char> buf = stackalloc char[FrontCoded.Longest];
        for (int i = 0; i < dict.Readings.Count; i++)
        {
            int len = dict.Readings.Read(i, buf);
            Assert.Equal(dict.Readings[i], buf[..len].ToString());
        }
        _ = dict.Readings.Read(0, buf);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        int totalLen = 0;
        for (int i = 0; i < 100; i++) totalLen += dict.Readings.Read(0, buf);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - allocBefore);
        Assert.True(totalLen > 0);

        // 「あいう」の辞書の語は読みの番号だけを持ち、表記をまだ作らない。
        var lat = KeyLattice.Build(vocab, "aiu", 0, true, new DetectionOptions(), null);
        var aiuNodes = lat.BeginAt[0].OfType<KeyNode>().Where(n => n.End == 3 && n.Dictionary is not null).ToList();
        Assert.NotEmpty(aiuNodes);
        foreach (var node in aiuNodes)
        {
            Assert.True(node.ReadingIndex >= 0);
            Assert.Equal("", node.Reading);
            Assert.False(node.IsSurfaceMaterialized);
        }
        Assert.Contains(aiuNodes, n => n.Surface == "亜胃有");

        // 英字が混ざる「みとうjr」は読みを残し、「歯」の別読み「し」も失わない。
        var detector = new LanguageDetector(lexicon, romaji, converter);
        var mixed = detector.ReadWords("mitoujr");
        Assert.Single(mixed.Words);
        Assert.Equal("未踏JR", mixed.Words[0].Surface);
        Assert.Equal("みとうjr", mixed.Words[0].Reading);

        var otherLat = KeyLattice.Build(vocab, "shi", 0, true, new DetectionOptions(), null);
        var shiNode = otherLat.BeginAt[0].OfType<KeyNode>().Single(n => n.Dictionary is not null && n.OtherReading is not null);
        Assert.Equal("し", shiNode.OtherReading);
        Assert.Equal("歯", shiNode.Surface);
    }

    [Fact]
    public static void UserWords_HasUnwantedControlsLazyMaterializationAndFiltering()
    {
        using var dict = BuildDetectionDictionary();
        var converter = new KanaKanjiConverter(dict);

        var noUnwanted = new StubUserWords(hasUnwanted: false, unwantedSurface: "亜胃有");
        var lazyLat = converter.Build("あいう", noUnwanted, TextBefore.Nothing);
        var dictNodes = lazyLat.BeginAt[0].Where(n => n.End == 3 && n.Source == WordSource.Dictionary).ToList();
        Assert.NotEmpty(dictNodes);
        Assert.All(dictNodes, n => Assert.False(n.IsSurfaceMaterialized));
        Assert.Equal("亜胃有", converter.Convert("あいう", noUnwanted, 10, TextBefore.Nothing)[0].Current.Surface);

        var withUnwanted = new StubUserWords(hasUnwanted: true, unwantedSurface: "亜胃有");
        var filteredLat = converter.Build("あいう", withUnwanted, TextBefore.Nothing);
        Assert.DoesNotContain(filteredLat.BeginAt[0], n => n.Surface == "亜胃有");
        var seg = converter.Convert("あいう", withUnwanted, 10, TextBefore.Nothing)[0];
        Assert.DoesNotContain(seg.Candidates, c => c.Surface == "亜胃有");
    }

    [Fact]
    public static void WordWeights_CacheAndSortedWordsTransitionCache_PreserveEvictionAndIsolation()
    {
        // キャッシュの同じ位置に入るキーを 3 つ選ぶ。
        static ulong Mixed(ulong key)
        {
            key = (key ^ key >> 30) * 0xBF58476D1CE4E5B9;
            key = (key ^ key >> 27) * 0x94D049BB133111EB;
            return key ^ key >> 31;
        }
        var sameSet = new List<ulong>();
        for (ulong k = 1; sameSet.Count < 3; k++)
            if (((int)Mixed(k) & 4095) == 0) sameSet.Add(k);
        var (kA, kB, kC) = (sameSet[0], sameSet[1], sameSet[2]);

        var w1 = new WordWeights(16) { [0] = 11, [kA] = 22, [kB] = -33, [kC] = 44 };
        var w2 = new WordWeights(16) { [0] = -77, [kA] = 88 };
        using var d1 = BuildDetectionDictionary(w1);
        using var d2 = BuildDetectionDictionary(w2);

        for (int round = 0; round < 3; round++)
        {
            Assert.Equal(11, d1.Weights[0]);
            Assert.Equal(22, d1.Weights[kA]);
            Assert.Equal(-33, d1.Weights[kB]);
            Assert.Equal(22, d1.Weights[kA]);
            Assert.Equal(44, d1.Weights[kC]);
            Assert.Equal(22, d1.Weights[kA]);
            Assert.Equal(-33, d1.Weights[kB]);
            Assert.Equal(0, d1.Weights[kC + 100000]);

            // 同じキーでも辞書ごとに重みが異なる。
            Assert.Equal(-77, d2.Weights[0]);
            Assert.Equal(88, d2.Weights[kA]);
            Assert.Equal(0, d2.Weights[kB]);
        }

        // 学習中の重みは更新があるためキャッシュしない。
        w1[kA] = 123;
        Assert.Equal(123, w1[kA]);
        w1[kA] = -123;
        Assert.Equal(-123, w1[kA]);

        // 読みの遷移を繰り返しても別の辞書の結果が混ざらない。
        string[] words1 = [.. Enumerable.Range(0, 500).Select(i => $"あ{(char)('ぁ' + i % 64)}{(char)('ア' + i / 64)}").Distinct().Order(StringComparer.Ordinal)];
        string[] words2 = [.. Enumerable.Range(0, 500).Select(i => $"あ{(char)('ぁ' + i % 64)}{(char)('カ' + i / 64)}").Distinct().Order(StringComparer.Ordinal)];
        var p1 = SortedWords.Pack(words1);
        var p2 = SortedWords.Pack(words2);
        using var pinned = new Pinned(p1.Blocks, p1.Alphabet, p1.Bytes, p2.Blocks, p2.Alphabet, p2.Bytes);
        var sw1 = new SortedWords(MemoryMarshal.Cast<byte, int>(p1.Blocks), MemoryMarshal.Cast<byte, char>(p1.Alphabet), p1.Bytes);
        var sw2 = new SortedWords(MemoryMarshal.Cast<byte, int>(p2.Blocks), MemoryMarshal.Cast<byte, char>(p2.Alphabet), p2.Bytes);
        for (int pass = 0; pass < 2; pass++)
        {
            foreach (var w in words1) Assert.True(sw1.Find(w) >= 0);
            foreach (var w in words2) Assert.Equal(-1, sw1.Find(w));
            foreach (var w in words2) Assert.True(sw2.Find(w) >= 0);
            foreach (var w in words1) Assert.Equal(-1, sw2.Find(w));
        }
    }

    private static void AssertSameReading(KeyReading expected, KeyReading actual)
    {
        Assert.Equal(expected.Cost, actual.Cost);
        Assert.Equal(expected.Words.Count, actual.Words.Count);
        for (int w = 0; w < expected.Words.Count; w++)
        {
            Assert.Equal(expected.Words[w].Start, actual.Words[w].Start);
            Assert.Equal(expected.Words[w].End, actual.Words[w].End);
            Assert.Equal(expected.Words[w].Kind, actual.Words[w].Kind);
            Assert.Equal(expected.Words[w].Surface, actual.Words[w].Surface);
            Assert.Equal(expected.Words[w].Cost, actual.Words[w].Cost);
            Assert.Equal(expected.Words[w].LoneNs, actual.Words[w].LoneNs);
            Assert.Equal(expected.Words[w].Reading, actual.Words[w].Reading);
            Assert.Equal(expected.Words[w].IsHyphen, actual.Words[w].IsHyphen);
            Assert.Equal(expected.Words[w].IsLaughter, actual.Words[w].IsLaughter);
        }
    }

    [Fact]
    public static void ReadWordsBatch_MatchesIndividualSearchesForPerformanceCasesAndLoneN()
    {
        var detector = Detection.CompositionDetector.CreateDefault().Engine.Detector;
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "Meltype.sln")))
            root = Path.GetDirectoryName(root) ?? throw new InvalidOperationException("Meltype.sln が見つからない");
        var cases = File.ReadLines(Path.Combine(root, "src", "Meltype.Core.DevTools", "data", "perf-cases.txt"))
            .Where(line => line.Length > 0 && !line.StartsWith('#'));
        string[] edges = ["n", "nn", "nna", "tann", "tanni", "tannit", "tannika", "senyou", "senyouk", "sennyoun", "nihonno",
            "konnnichiha", "konnyaku", "konnani", "sonnani", "donnani", "senyouninatta", "githubnotanni", "tannigithub", "senyou.txt", "tannitanni", "Tannini"];
        (int EnglishBias, int LoneNBias)[] leans = [(-4000, 0), (4000, 0), (0, -4000), (0, 4000), (-300, -700), (500, -699), (0, 0)];
        foreach (var raw in cases.Concat(edges))
        {
            foreach (var before in new[] { "", "tanni " })
            {
                var options = new DetectionOptions { TextBefore = before };
                var batch = detector.ReadWordsBatch(raw, options, leans);
                for (int i = 0; i < leans.Length; i++)
                {
                    (options.EnglishBias, options.LoneNBias) = leans[i];
                    AssertSameReading(detector.ReadWords(raw, options), batch[i]);
                }
            }
        }
    }

    [Fact]
    public static void ReadWordsBatch_MatchesReadWordsBitForBitAcrossAllLeansAndEdgeCases()
    {
        using var dict = BuildDetectionDictionary();
        var romaji = new RomajiConverter(RomajiTable.CreateStandard());
        var lexicon = LanguageLexicon.Load(dict, romaji);
        var converter = new KanaKanjiConverter(dict);
        var detector = new LanguageDetector(lexicon, romaji, converter);

        (int EnglishBias, int LoneNBias)[] leans =
        [
            (0, 0),
            (-4000, 0),
            (4000, 0),
            (0, -4000),
            (0, 4000),
            (-1500, 0),
            (1500, 0),
            (-4000, 4000),
            (0, 0),
            (-4000, 4000),
        ];

        string[] inputs =
        [
            "",
            "かな",
            "aiu",
            "tannimemo",
            "tanni",
            "memo",
            "aiumemo",
            "mitoujr",
            "memo.txt",
            "shi",
        ];

        DetectionOptions[] baseOptionCases =
        [
            new DetectionOptions(),
            new DetectionOptions { TextBefore = "I want " },
            new DetectionOptions { TextBefore = "tanni " },
            new DetectionOptions { TextBefore = "End. foo." },
            new DetectionOptions { TextBefore = "foo.", EnglishBias = 1234, LoneNBias = -567 },
            new DetectionOptions { BeforeEnglish = true, EnglishBias = -999 },
            new DetectionOptions { Mode = DetectionMode.JapaneseFirst },
            new DetectionOptions { Mode = DetectionMode.JapaneseOnly },
        ];

        foreach (var raw in inputs)
        {
            foreach (var baseOpt in baseOptionCases)
            {
                var batch = detector.ReadWordsBatch(raw, baseOpt, leans);
                Assert.Equal(leans.Length, batch.Length);
                for (int i = 0; i < leans.Length; i++)
                {
                    // 同じ補正値で、控えの無い判定器に 1 件だけ渡した結果と比べる。
                    var expectedOpt = new DetectionOptions
                    {
                        Mode = baseOpt.Mode,
                        AtSignVerbatim = baseOpt.AtSignVerbatim,
                        CommandPrefixVerbatim = baseOpt.CommandPrefixVerbatim,
                        TextBefore = baseOpt.TextBefore,
                        BeforeEnglish = baseOpt.BeforeEnglish,
                        EnglishBias = leans[i].EnglishBias,
                        LoneNBias = leans[i].LoneNBias,
                    };
                    var freshDetector = new LanguageDetector(lexicon, romaji, converter);
                    var expected = freshDetector.ReadWords(raw, expectedOpt);
                    AssertSameReading(expected, batch[i]);
                }

                // 補正値が 1 組だけの場合と空の場合。
                Assert.Empty(detector.ReadWordsBatch(raw, baseOpt, []));
                var single = detector.ReadWordsBatch(raw, baseOpt, leans.AsSpan(0, 1));
                Assert.Single(single);
                Assert.Equal(batch[0].Cost, single[0].Cost);
                Assert.Equal(batch[0].Words.Count, single[0].Words.Count);
            }
        }
    }

    [Fact]
    public static void Lattice_NeedsResetAndZeroContextNear_MatchFreshSearch()
    {
        using var dict = BuildDetectionDictionary();
        var converter = new KanaKanjiConverter(dict);

        // ノードのコストを変え、同じラティスで再び探索する。
        var reusedLat = converter.Build("あいう", null, TextBefore.Nothing);
        Assert.False(reusedLat.NeedsReset);
        var first = converter.Search(reusedLat, TextBefore.Nothing, 1);
        Assert.True(reusedLat.NeedsReset);
        Assert.Equal("亜胃有", string.Concat(first[0].Words.Select(w => w.Surface)));

        foreach (var node in reusedLat.BeginAt[0].Where(n => n.End == 3 && n.Surface == "あいう"))
            node.Cost -= 1000;
        var second = converter.Search(reusedLat, TextBefore.Nothing, 1);
        var freshLat = converter.Build("あいう", null, TextBefore.Nothing);
        foreach (var node in freshLat.BeginAt[0].Where(n => n.End == 3 && n.Surface == "あいう"))
            node.Cost -= 1000;
        var expected = converter.Search(freshLat, TextBefore.Nothing, 1);

        Assert.Equal(expected[0].Cost, second[0].Cost);
        Assert.Equal(expected[0].Words.Select(w => w.Surface), second[0].Words.Select(w => w.Surface));
    }

    private sealed class StubUserWords(bool hasUnwanted, string unwantedSurface) : IUserWords
    {
        public bool HasUnwanted => hasUnwanted;
        public int MaxExtraReadingLength => 0;
        public IEnumerable<ExtraWord> ExtraWords(string reading) => [];
        public bool IsRegistered(ReadOnlySpan<char> letters) => false;
        public bool IsUnwanted(ReadOnlySpan<char> reading, string surface)
        {
            if (!hasUnwanted) throw new InvalidOperationException("IsUnwanted should not be called when HasUnwanted is false.");
            return surface == unwantedSurface;
        }
    }

    private static SystemDictionary BuildDetectionDictionary(WordWeights? weights = null, uint[]? memoMeanings = null)
    {
        string[] posList =
        [
            "BOS/EOS,*,*,*,*,*,*",
            "名詞,一般,*,*,*,*,*",
            "助詞,格助詞,一般,*,*,*,*",
            "名詞,数,*,*,*,*,*",
            "名詞,接尾,助数詞,*,*,*,*",
            "動詞,自立,*,*,一段,連用形,*",
            "名詞,サ変接続,*,*,*,*,*",
            "記号,一般,*,*,*,*,*",
            "記号,読点,*,*,*,*,、",
            "記号,括弧開,*,*,*,*,*",
            "記号,括弧閉,*,*,*,*,*",
            "記号,句点,*,*,*,*,!",
            "記号,句点,*,*,*,*,?",
            "記号,句点,*,*,*,*,。",
            "記号,句点,*,*,*,*,…",
            "記号,句点,*,*,*,*,ー",
            "記号,アルファベット,*,*,*,*,*",
        ];
        int posCount = posList.Length;
        var posOffsets = new int[posCount + 1];
        var posChars = new StringBuilder();
        for (int i = 0; i < posCount; i++)
        {
            posOffsets[i] = posChars.Length;
            posChars.Append(posList[i]);
        }
        posOffsets[posCount] = posChars.Length;

        var connCosts = new short[posCount * posCount];
        var boundary = new byte[(posCount * posCount + 7) / 8];

        (string Reading, string Surface, ushort Lid, ushort Rid, short Cost, WordFlags Flags)[] rawEntries =
        [
            ("あ", "あ", 1, 1, 300, WordFlags.None),
            ("あい", "愛", 1, 1, 200, WordFlags.None),
            ("あいう", "あいう", 1, 1, 400, WordFlags.None),
            ("あいう", "アイウ", 1, 1, 380, WordFlags.None),
            ("あいう", "亜胃有", 1, 1, 190, WordFlags.None),
            ("い", "い", 2, 2, 260, WordFlags.None),
            ("し", "歯", 1, 1, 230, WordFlags.OtherReading),
            ("たん", "単", 1, 1, 250, WordFlags.None),
            ("たんい", "単位", 1, 1, 210, WordFlags.None),
            ("たんに", "単に", 1, 1, 220, WordFlags.None),
            ("みとうjr", "未踏JR", 1, 1, 150, WordFlags.None),
            ("めも", "メモ", 1, 1, 240, WordFlags.None),
        ];

        string[] readings = [.. rawEntries.Select(e => e.Reading).Distinct().Order(StringComparer.Ordinal)];
        var (rBlocks, rAlpha, rBytes) = SortedWords.Pack(readings);

        string[] surfaces = [.. rawEntries
            .Where(e => e.Surface != e.Reading && e.Surface != Kana.ToKatakana(e.Reading))
            .Select(e => e.Surface)
            .Distinct()
            .Order(StringComparer.Ordinal)];
        var (sBlocks, sAlpha, sBytes) = WrittenForms.Pack(surfaces);
        var surfaceIndex = surfaces.Index().ToDictionary(x => x.Item, x => x.Index);

        var classes = new List<RawClass>();
        var classIndex = new Dictionary<RawClass, ushort>();
        var entryStarts = new int[readings.Length + 1];
        var entries = new List<RawEntry>();
        for (int ri = 0; ri < readings.Length; ri++)
        {
            entryStarts[ri] = entries.Count;
            foreach (var e in rawEntries.Where(x => x.Reading == readings[ri]))
            {
                var rc = new RawClass(e.Lid, e.Rid, e.Flags);
                if (!classIndex.TryGetValue(rc, out var ci))
                {
                    ci = (ushort)classes.Count;
                    classes.Add(rc);
                    classIndex[rc] = ci;
                }
                var surf = e.Surface == e.Reading ? RawEntry.AsRead
                    : e.Surface == Kana.ToKatakana(e.Reading) ? RawEntry.InKatakana
                    : new UInt24(surfaceIndex[e.Surface]);
                entries.Add(new RawEntry { Class = ci, Cost = e.Cost, Surface = surf });
            }
        }
        entryStarts[readings.Length] = entries.Count;

        string[] englishWords = ["memo", "txt"];
        var (eBlocks, eAlpha, eBytes) = SortedWords.Pack(englishWords);
        var englishRows = new[] { 0, 1 };
        var rawEnglish = new[]
        {
            new RawEnglish { Written = -1, Japanese = -1, LatinCost = RawEnglish.NoCost, KatakanaCost = RawEnglish.NoCost, SeenCost = 4500, TextCost = 4500, List = EnglishList.Common },
            new RawEnglish { Written = -1, Japanese = -1, LatinCost = RawEnglish.NoCost, KatakanaCost = RawEnglish.NoCost, SeenCost = 4500, TextCost = 4500, List = EnglishList.Common },
        };

        rawEnglish[1].Word = WordWeights.Id("テキスト", 'n');
        rawEnglish[0].MeaningCount = (byte)(memoMeanings?.Length ?? 0);

        var sections = new byte[SystemDictionary.SectionCount][];
        sections[(int)SystemDictionary.Section.PosOffsets] = MemoryMarshal.AsBytes(posOffsets.AsSpan()).ToArray();
        sections[(int)SystemDictionary.Section.PosChars] = MemoryMarshal.AsBytes(posChars.ToString().AsSpan()).ToArray();
        sections[(int)SystemDictionary.Section.Connection] = ConnectionTable.Pack(connCosts, posCount);
        sections[(int)SystemDictionary.Section.Boundary] = boundary;
        sections[(int)SystemDictionary.Section.ReadingBlocks] = rBlocks;
        sections[(int)SystemDictionary.Section.ReadingAlphabet] = rAlpha;
        sections[(int)SystemDictionary.Section.Readings] = rBytes;
        sections[(int)SystemDictionary.Section.EntryStarts] = PackedStarts.Pack(entryStarts);
        sections[(int)SystemDictionary.Section.Entries] = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(entries)).ToArray();
        sections[(int)SystemDictionary.Section.Classes] = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(classes)).ToArray();
        sections[(int)SystemDictionary.Section.SurfaceBlocks] = sBlocks;
        sections[(int)SystemDictionary.Section.SurfaceAlphabet] = sAlpha;
        sections[(int)SystemDictionary.Section.Surfaces] = sBytes;
        sections[(int)SystemDictionary.Section.Spellings] = [];
        sections[(int)SystemDictionary.Section.SpellingChars] = [];
        sections[(int)SystemDictionary.Section.Info] = [];
        sections[(int)SystemDictionary.Section.BySurface] = [];
        sections[(int)SystemDictionary.Section.Weights] = (weights ?? new WordWeights(16)).Bytes.ToArray();
        sections[(int)SystemDictionary.Section.EnglishBlocks] = eBlocks;
        sections[(int)SystemDictionary.Section.EnglishAlphabet] = eAlpha;
        sections[(int)SystemDictionary.Section.EnglishWords] = eBytes;
        sections[(int)SystemDictionary.Section.EnglishRows] = MemoryMarshal.AsBytes(englishRows.AsSpan()).ToArray();
        sections[(int)SystemDictionary.Section.English] = MemoryMarshal.AsBytes(rawEnglish.AsSpan()).ToArray();
        sections[(int)SystemDictionary.Section.EnglishMeanings] = MemoryMarshal.AsBytes(memoMeanings.AsSpan()).ToArray();
        sections[(int)SystemDictionary.Section.EnglishLetters] = new byte[LetterCosts.Size * sizeof(short)];

        static int Align(int n) => (n + 3) & ~3;
        int offset = Align(8 + 4 * 2 + SystemDictionary.SectionCount * 8);
        var table = new (int Offset, int Length)[SystemDictionary.SectionCount];
        for (int i = 0; i < sections.Length; i++)
        {
            table[i] = (offset, sections[i].Length);
            offset = Align(offset + sections[i].Length);
        }
        var output = new byte[offset];
        Encoding.ASCII.GetBytes(SystemDictionary.Magic).CopyTo(output, 0);
        int p = 8;
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(p), posCount); p += 4;
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(p), 0); p += 4;
        for (int i = 0; i < sections.Length; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(p), table[i].Offset); p += 4;
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(p), table[i].Length); p += 4;
            sections[i].CopyTo(output, table[i].Offset);
        }
        return SystemDictionary.Load(output);
    }

    private static SystemDictionary BuildRichTestDictionary(int costShift = 0, bool swapPos = false, int englishCostBase = 5000)
    {
        string[] posList = swapPos
            ? ["BOS/EOS,*,*,*,*,*,*", "助詞,格助詞,一般,*,*,*,*", "名詞,一般,*,*,*,*,*", "名詞,数,*,*,*,*,*", "名詞,接尾,助数詞,*,*,*,*", "動詞,自立,*,*,一段,連用形,*", "名詞,サ変接続,*,*,*,*,*"]
            : ["BOS/EOS,*,*,*,*,*,*", "名詞,一般,*,*,*,*,*", "助詞,格助詞,一般,*,*,*,*", "名詞,数,*,*,*,*,*", "名詞,接尾,助数詞,*,*,*,*", "動詞,自立,*,*,一段,連用形,*", "名詞,サ変接続,*,*,*,*,*"];
        int posCount = posList.Length;
        var posOffsets = new int[posCount + 1];
        var posChars = new StringBuilder();
        for (int i = 0; i < posCount; i++)
        {
            posOffsets[i] = posChars.Length;
            posChars.Append(posList[i]);
        }
        posOffsets[posCount] = posChars.Length;

        var connCosts = new short[posCount * posCount];
        var boundary = new byte[(posCount * posCount + 7) / 8];

        (string Reading, string Surface, ushort Lid, ushort Rid, short Cost, WordFlags Flags)[] rawEntries =
        [
            ("あ", "あ", 1, 1, (short)(300 + costShift), WordFlags.None),
            ("あいう", "あいう", 1, 1, (short)(400 + costShift), WordFlags.None),
            ("あいう", "あいう", 1, 1, (short)(50 + costShift), WordFlags.Shortened),
            ("あいう", "アイウ", 1, 1, (short)(380 + costShift), WordFlags.None),
            ("あいう", "アイウ", 1, 1, (short)(40 + costShift), WordFlags.Misspelled),
            ("あいう", "亜胃有", 1, 1, (short)(190 + costShift), WordFlags.None),
            ("あいう", "亜胃有", 1, 1, (short)(260 + costShift), WordFlags.None),
            ("あア", "あア", 1, 1, (short)(210 + costShift), WordFlags.None),
            ("うまれ", "生まれ", 5, 5, (short)(220 + costShift), WordFlags.OtherReading),
            ("かー", "かー", 1, 1, (short)(310 + costShift), WordFlags.None),
            ("かー", "カー", 1, 1, (short)(320 + costShift), WordFlags.None),
            ("し", "歯", 1, 1, (short)(230 + costShift), WordFlags.OtherReading),
            ("ないす", "ナイス", 1, 1, (short)(290 + costShift), WordFlags.None),
            ("べつどく", "別読", 1, 1, (short)(330 + costShift), WordFlags.None),
            ("ほん", "3本", 3, 4, (short)(250 + costShift), WordFlags.None),
            ("ゔぁ", "ゔぁ", 1, 1, (short)(340 + costShift), WordFlags.None),
            ("ゔぁ", "ヴァ", 1, 1, (short)(350 + costShift), WordFlags.None),
            ("ゝ", "ゝ", 1, 1, (short)(360 + costShift), WordFlags.None),
            ("ゝ", "ヽ", 1, 1, (short)(370 + costShift), WordFlags.None),
            ("ゞ", "ゞ", 1, 1, (short)(380 + costShift), WordFlags.None),
            ("ゞ", "ヾ", 1, 1, (short)(390 + costShift), WordFlags.None),
        ];

        string[] readings = [.. rawEntries.Select(e => e.Reading).Distinct().Order(StringComparer.Ordinal)];
        var (rBlocks, rAlpha, rBytes) = SortedWords.Pack(readings);

        string[] surfaces = [.. rawEntries
            .Where(e => e.Surface != e.Reading && e.Surface != Kana.ToKatakana(e.Reading))
            .Select(e => e.Surface)
            .Distinct()
            .Order(StringComparer.Ordinal)];
        var (sBlocks, sAlpha, sBytes) = WrittenForms.Pack(surfaces);
        var surfaceIndex = surfaces.Index().ToDictionary(x => x.Item, x => x.Index);

        var classes = new List<RawClass>();
        var classIndex = new Dictionary<RawClass, ushort>();
        var entryStarts = new int[readings.Length + 1];
        var entries = new List<RawEntry>();
        var bySurfaceList = new List<(int SurfaceIdx, int EntryIdx)>();
        for (int ri = 0; ri < readings.Length; ri++)
        {
            entryStarts[ri] = entries.Count;
            foreach (var e in rawEntries.Where(x => x.Reading == readings[ri]))
            {
                var rc = new RawClass(e.Lid, e.Rid, e.Flags);
                if (!classIndex.TryGetValue(rc, out var ci))
                {
                    ci = (ushort)classes.Count;
                    classes.Add(rc);
                    classIndex[rc] = ci;
                }
                var surf = e.Surface == e.Reading ? RawEntry.AsRead
                    : e.Surface == Kana.ToKatakana(e.Reading) ? RawEntry.InKatakana
                    : new UInt24(surfaceIndex[e.Surface]);
                int entryIdx = entries.Count;
                entries.Add(new RawEntry { Class = ci, Cost = e.Cost, Surface = surf });
                if (surf != RawEntry.AsRead && surf != RawEntry.InKatakana)
                    bySurfaceList.Add((surf.Value, entryIdx));
            }
        }
        entryStarts[readings.Length] = entries.Count;
        var bySurface = bySurfaceList.OrderBy(x => x.SurfaceIdx).ThenBy(x => x.EntryIdx).Select(x => new UInt24(x.EntryIdx)).ToArray();

        string[] englishWords = [.. Enumerable.Range(0, 48).Select(i => $"aa{i:D2}").Order(StringComparer.Ordinal)];
        var (eBlocks, eAlpha, eBytes) = SortedWords.Pack(englishWords);
        var englishRows = Enumerable.Range(0, englishWords.Length).ToArray();
        var rawEnglish = Enumerable.Range(0, englishWords.Length).Select(i => new RawEnglish
        {
            Written = -1,
            Japanese = -1,
            LatinCost = RawEnglish.NoCost,
            KatakanaCost = RawEnglish.NoCost,
            SeenCost = (short)(englishCostBase + (i == 27 ? 10 : 100 + i * 7)),
            TextCost = (short)(englishCostBase + 500 + (i == 13 ? 5 : i * 11)),
            List = EnglishList.Common,
        }).ToArray();

        var sections = new byte[SystemDictionary.SectionCount][];
        sections[(int)SystemDictionary.Section.PosOffsets] = MemoryMarshal.AsBytes(posOffsets.AsSpan()).ToArray();
        sections[(int)SystemDictionary.Section.PosChars] = MemoryMarshal.AsBytes(posChars.ToString().AsSpan()).ToArray();
        sections[(int)SystemDictionary.Section.Connection] = ConnectionTable.Pack(connCosts, posCount);
        sections[(int)SystemDictionary.Section.Boundary] = boundary;
        sections[(int)SystemDictionary.Section.ReadingBlocks] = rBlocks;
        sections[(int)SystemDictionary.Section.ReadingAlphabet] = rAlpha;
        sections[(int)SystemDictionary.Section.Readings] = rBytes;
        sections[(int)SystemDictionary.Section.EntryStarts] = PackedStarts.Pack(entryStarts);
        sections[(int)SystemDictionary.Section.Entries] = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(entries)).ToArray();
        sections[(int)SystemDictionary.Section.Classes] = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(classes)).ToArray();
        sections[(int)SystemDictionary.Section.SurfaceBlocks] = sBlocks;
        sections[(int)SystemDictionary.Section.SurfaceAlphabet] = sAlpha;
        sections[(int)SystemDictionary.Section.Surfaces] = sBytes;
        sections[(int)SystemDictionary.Section.Spellings] = [];
        sections[(int)SystemDictionary.Section.SpellingChars] = [];
        sections[(int)SystemDictionary.Section.Info] = [];
        sections[(int)SystemDictionary.Section.BySurface] = MemoryMarshal.AsBytes(bySurface.AsSpan()).ToArray();
        sections[(int)SystemDictionary.Section.Weights] = new WordWeights(16).Bytes.ToArray();
        sections[(int)SystemDictionary.Section.EnglishBlocks] = eBlocks;
        sections[(int)SystemDictionary.Section.EnglishAlphabet] = eAlpha;
        sections[(int)SystemDictionary.Section.EnglishWords] = eBytes;
        sections[(int)SystemDictionary.Section.EnglishRows] = MemoryMarshal.AsBytes(englishRows.AsSpan()).ToArray();
        sections[(int)SystemDictionary.Section.English] = MemoryMarshal.AsBytes(rawEnglish.AsSpan()).ToArray();
        sections[(int)SystemDictionary.Section.EnglishMeanings] = [];
        sections[(int)SystemDictionary.Section.EnglishLetters] = new byte[LetterCosts.Size * sizeof(short)];

        static int Align(int n) => (n + 3) & ~3;
        int offset = Align(8 + 4 * 2 + SystemDictionary.SectionCount * 8);
        var table = new (int Offset, int Length)[SystemDictionary.SectionCount];
        for (int i = 0; i < sections.Length; i++)
        {
            table[i] = (offset, sections[i].Length);
            offset = Align(offset + sections[i].Length);
        }
        var output = new byte[offset];
        Encoding.ASCII.GetBytes(SystemDictionary.Magic).CopyTo(output, 0);
        int p = 8;
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(p), posCount); p += 4;
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(p), 0); p += 4;
        for (int i = 0; i < sections.Length; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(p), table[i].Offset); p += 4;
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(p), table[i].Length); p += 4;
            sections[i].CopyTo(output, table[i].Offset);
        }
        return SystemDictionary.Load(output);
    }

    private sealed class Pinned(params byte[][] arrays) : IDisposable
    {
        private readonly GCHandle[] _handles = [.. arrays.Select(a => GCHandle.Alloc(a, GCHandleType.Pinned))];

        public void Dispose()
        {
            foreach (var handle in _handles) handle.Free();
        }
    }
}
