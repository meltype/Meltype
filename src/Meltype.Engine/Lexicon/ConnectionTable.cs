// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
using System.Numerics;
using System.Runtime.InteropServices;

namespace Meltype.Engine.Lexicon;

/// <summary>What it costs that one part of speech follows another. After one, most of the others cost the same (86% in Mozc's data), so
/// a row has that cost, a bit for each part of speech that costs something else, and the costs of those.</summary>
internal readonly unsafe struct ConnectionTable
{
    private readonly int _count, _words;
    private readonly ulong* _isOther;
    private readonly int* _first;
    private readonly short* _usual;
    private readonly ushort* _before;
    private readonly short* _others;

    /// <param name="bytes">What <see cref="Pack"/> gave, which must stay where it is.</param>
    /// <param name="count">How many parts of speech there are.</param>
    public ConnectionTable(ReadOnlySpan<byte> bytes, int count)
    {
        (_count, _words) = (count, (count + 63) >> 6);
        long fixedSize = (long)count * (_words * (sizeof(ulong) + sizeof(ushort)) + sizeof(int) + sizeof(short)) + sizeof(int);
        if (bytes.Length < fixedSize) throw new InvalidDataException("corrupt connection table");
        fixed (byte* b = bytes)
        {
            _isOther = (ulong*)b;
            _first = (int*)(_isOther + count * _words);
            _usual = (short*)(_first + count + 1);
            _before = (ushort*)(_usual + count);
            _others = (short*)(_before + count * _words);
        }
        if (bytes.Length != fixedSize + (long)_first[count] * sizeof(short)) throw new InvalidDataException("corrupt connection table");
        for (int i = 0; i < count; i++) if (_first[i] < 0 || _first[i] > _first[i + 1]) throw new InvalidDataException("corrupt connection table");
    }

    public int this[int right, int left]
    {
        get
        {
            if ((uint)right >= (uint)_count || (uint)left >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(right), $"no parts of speech {right}, {left}");
            int word = right * _words + (left >> 6);
            ulong bits = _isOther[word], bit = 1UL << left;
            return (bits & bit) == 0 ? _usual[right] : _others[_first[right] + _before[word] + BitOperations.PopCount(bits & (bit - 1))];
        }
    }

    /// <param name="costs">The rows of all the costs, one after another.</param>
    public static byte[] Pack(ReadOnlySpan<short> costs, int count)
    {
        int words = (count + 63) >> 6;
        var isOther = new ulong[count * words];
        var first = new int[count + 1];
        var usual = new short[count];
        var before = new ushort[count * words];
        var others = new List<short>();
        for (int right = 0; right < count; right++)
        {
            var row = costs.Slice(right * count, count).ToArray();
            usual[right] = row.CountBy(c => c).MaxBy(c => c.Value).Key;
            first[right] = others.Count;
            for (int left = 0; left < count; left++)
            {
                int word = right * words + (left >> 6);
                if ((left & 63) == 0) before[word] = (ushort)(others.Count - first[right]);
                if (row[left] == usual[right]) continue;
                isOther[word] |= 1UL << left;
                others.Add(row[left]);
            }
        }
        first[count] = others.Count;
        return [.. MemoryMarshal.AsBytes(isOther.AsSpan()), .. MemoryMarshal.AsBytes(first.AsSpan()), .. MemoryMarshal.AsBytes(usual.AsSpan()),
            .. MemoryMarshal.AsBytes(before.AsSpan()), .. MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(others))];
    }
}
