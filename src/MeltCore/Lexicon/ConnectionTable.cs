// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace MeltCore.Lexicon;

/// <summary>What it costs that one part of speech follows another. After one, most of the others cost the same (86% in Mozc's data), so
/// a row has that cost, a bit for each part of speech that costs something else, and the costs of those.</summary>
internal readonly unsafe struct ConnectionTable
{
    // Batches can outlive the mapping. A numeric token needs no write barrier per position.
    private static long s_nextId;
    private readonly long _identity = Interlocked.Increment(ref s_nextId);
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
        if (count <= 0) throw new InvalidDataException("corrupt connection table");
        (_count, _words) = (count, ((count - 1) >> 6) + 1);
        long totalWords = (long)count * _words;
        long fixedSize = totalWords * (sizeof(ulong) + sizeof(ushort)) + (long)count * (sizeof(int) + sizeof(short)) + sizeof(int);
        if (bytes.Length < fixedSize) throw new InvalidDataException("corrupt connection table");
        fixed (byte* b = bytes)
        {
            _isOther = (ulong*)b;
            _first = (int*)(_isOther + totalWords);
            _usual = (short*)(_first + count + 1);
            _before = (ushort*)(_usual + count);
            _others = (short*)(_before + totalWords);
        }
        if (_first[0] != 0 || bytes.Length != fixedSize + (long)_first[count] * sizeof(short))
            throw new InvalidDataException("corrupt connection table");

        // A set bit indexes the row's costs by its rank, without a bounds check at lookup.
        ulong lastMask = ulong.MaxValue >> (-count & 63);
        for (int right = 0; right < count; right++)
        {
            int rank = 0;
            for (int w = 0; w < _words; w++)
            {
                int word = right * _words + w;
                ulong bits = Bits(word);
                if (_before[word] != rank || w == _words - 1 && (bits & ~lastMask) != 0)
                    throw new InvalidDataException("corrupt connection table");
                rank += BitOperations.PopCount(bits);
            }
            if ((long)_first[right + 1] - _first[right] != rank) throw new InvalidDataException("corrupt connection table");
        }
    }

    // Section offsets need only be four-byte aligned.
    private ulong Bits(int word) => Unsafe.ReadUnaligned<ulong>(_isOther + word);

    public int this[int right, int left]
    {
        get
        {
            if ((uint)right >= (uint)_count || (uint)left >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(right), $"no parts of speech {right}, {left}");
            int word = right * _words + (left >> 6);
            ulong bits = Bits(word), bit = 1UL << left;
            return (bits & bit) == 0 ? _usual[right] : _others[_first[right] + _before[word] + BitOperations.PopCount(bits & (bit - 1))];
        }
    }

    /// <summary>Prepares one position for either direction of the search.</summary>
    internal sealed class Batch
    {
        private readonly record struct Right(int Word, int UsualTotal, int First, int Total, int Rid, int Order);
        private readonly record struct Left(int Word, int Total, ulong Bit, ulong Mask, int Lid);
        private readonly record struct Extra(int Id, int Total, int Order);

        // A batch runs in one direction at a time; ulong[] guarantees 8-byte alignment for Left on 32-bit targets.
        private ulong[] _entries = [];
        private Span<Right> Rows => MemoryMarshal.Cast<ulong, Right>(_entries);
        private Span<Left> Columns => MemoryMarshal.Cast<ulong, Left>(_entries);
        private Extra[] _extras = [];
        private int _size, _extraCount;
        private bool _forward;
        // A token guards against stale offsets without retaining a dictionary or mapped pointer.
        private long _identity;

        private void Reset(int length)
        {
            _identity = 0;
            _size = _extraCount = 0;
            if (_extras.Length < length)
            {
                int capacity = Math.Max(length, _extras.Length * 2);
                int wordsPerEntry = (Math.Max(sizeof(Right), sizeof(Left)) + sizeof(ulong) - 1) / sizeof(ulong);
                _entries = new ulong[checked(capacity * wordsPerEntry)];
                _extras = new Extra[capacity];
            }
        }

        internal void PrepareRows(in ConnectionTable table, ReadOnlySpan<int> ids, ReadOnlySpan<int> totals)
        {
            Reset(ids.Length);
            var rows = Rows;
            int count = table._count, words = table._words;
            int* first = table._first;
            short* usual = table._usual;
            for (int i = 0; i < ids.Length; i++)
            {
                int rid = ids[i];
                if ((uint)rid >= (uint)totals.Length) throw new ArgumentOutOfRangeException(nameof(ids));
                int total = totals[rid];
                if ((uint)rid < (uint)count)
                    rows[_size++] = new Right(rid * words, total + usual[rid], first[rid], total, rid, i);
                else _extras[_extraCount++] = new Extra(rid, total, i);
            }
            _forward = true;
            _identity = table._identity;
        }

        internal (int Total, int Rid) BestForColumn(in ConnectionTable table, int lid, Func<int, int, int> connect)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(lid);
            if (!_forward || _identity != table._identity) throw new InvalidOperationException();
            int best = int.MaxValue, rid = -1, order = -1;
            if (lid < table._count)
            {
                ulong bit = 1UL << lid, mask = bit - 1;
                ulong* other = table._isOther + (lid >> 6);
                ushort* before = table._before + (lid >> 6);
                short* costs = table._others;
                fixed (Right* rows = Rows)
                {
                    // Rows preserve input order. Only a tie with a synthetic row needs its original index.
                    Right* winner = null;
                    for (Right* r = rows, end = rows + _size; r < end; r++)
                    {
                        ulong bits = Unsafe.ReadUnaligned<ulong>(other + r->Word);
                        int total = (bits & bit) == 0 ? r->UsualTotal
                            : r->Total + costs[r->First + before[r->Word] + BitOperations.PopCount(bits & mask)];
                        if (total < best)
                        {
                            best = total;
                            winner = r;
                        }
                    }
                    if (winner != null) rid = winner->Rid;
                    if (_extraCount == 0) return (best, rid);
                    if (winner != null) order = winner->Order;
                }
            }
            else
            {
                foreach (ref readonly var r in Rows[.._size])
                {
                    int total = r.Total + connect(r.Rid, lid);
                    if (total < best) (best, rid, order) = (total, r.Rid, r.Order);
                }
            }
            // A synthetic part of speech may have preceded the dictionary winner on a tie.
            foreach (var r in _extras.AsSpan(0, _extraCount))
            {
                int total = r.Total + connect(r.Id, lid);
                if (total < best || total == best && r.Order < order) (best, rid, order) = (total, r.Id, r.Order);
            }
            return (best, rid);
        }

        internal int BestCostForColumn(in ConnectionTable table, int col, Func<int, int, int> fallback)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(col);
            if (!_forward || _identity != table._identity) throw new InvalidOperationException();
            int best = int.MaxValue;
            if ((uint)col < (uint)table._count)
            {
                ulong bit = 1UL << col, mask = bit - 1;
                ulong* other = table._isOther + (col >> 6);
                ushort* before = table._before + (col >> 6);
                short* costs = table._others;
                fixed (Right* rows = Rows)
                {
                    for (Right* r = rows, end = rows + _size; r < end; r++)
                    {
                        ulong bits = Unsafe.ReadUnaligned<ulong>(other + r->Word);
                        int total = (bits & bit) == 0 ? r->UsualTotal
                            : r->Total + costs[r->First + before[r->Word] + BitOperations.PopCount(bits & mask)];
                        // The signed comparison must also work when subtraction would overflow.
                        int cmp = -Convert.ToInt32(total < best);
                        best = (total & cmp) | (best & ~cmp);
                    }
                }
                if (_extraCount == 0) return best;
            }
            else
            {
                foreach (ref readonly var row in Rows[.._size])
                    best = Math.Min(best, row.Total + fallback(row.Rid, col));
            }
            foreach (var row in _extras.AsSpan(0, _extraCount))
                best = Math.Min(best, row.Total + fallback(row.Id, col));
            return best;
        }

        internal void PrepareColumns(in ConnectionTable table, ReadOnlySpan<int> ids, ReadOnlySpan<int> totals)
        {
            Reset(ids.Length);
            var columns = Columns;
            int count = table._count;
            for (int i = 0; i < ids.Length; i++)
            {
                int lid = ids[i];
                if ((uint)lid >= (uint)totals.Length) throw new ArgumentOutOfRangeException(nameof(ids));
                int total = totals[lid];
                if ((uint)lid < (uint)count)
                {
                    ulong bit = 1UL << lid;
                    columns[_size++] = new Left(lid >> 6, total, bit, bit - 1, lid);
                }
                else _extras[_extraCount++] = new Extra(lid, total, i);
            }
            _forward = false;
            _identity = table._identity;
        }

        internal int BestForRow(in ConnectionTable table, int rid, Func<int, int, int> connect)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(rid);
            if (_forward || _identity != table._identity) throw new InvalidOperationException();
            int best = int.MaxValue;
            if (rid < table._count)
            {
                int offset = rid * table._words, usual = table._usual[rid];
                ulong* other = table._isOther + offset;
                ushort* before = table._before + offset;
                short* costs = table._others + table._first[rid];
                fixed (Left* columns = Columns)
                {
                    for (Left* l = columns, end = columns + _size; l < end; l++)
                    {
                        ulong bits = Unsafe.ReadUnaligned<ulong>(other + l->Word);
                        int cost = (bits & l->Bit) == 0 ? usual : costs[before[l->Word] + BitOperations.PopCount(bits & l->Mask)];
                        best = Math.Min(best, l->Total + cost);
                    }
                }
            }
            else
            {
                foreach (ref readonly var l in Columns[.._size])
                    best = Math.Min(best, l.Total + connect(rid, l.Lid));
            }
            foreach (var l in _extras.AsSpan(0, _extraCount)) best = Math.Min(best, l.Total + connect(rid, l.Id));
            return best;
        }
    }

    internal Column GetColumn(int left) => new(this, left);

    /// <summary>Hoists column-invariant bit masks and word offset across lookups for one left-hand part of speech.</summary>
    internal readonly ref struct Column
    {
        private readonly int _count, _words;
        private readonly ulong _bit, _mask;
        private readonly ulong* _isOther;
        private readonly int* _first;
        private readonly short* _usual;
        private readonly ushort* _before;
        private readonly short* _others;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal Column(scoped in ConnectionTable table, int left)
        {
            if ((uint)left >= (uint)table._count) throw new ArgumentOutOfRangeException(nameof(left), $"no part of speech {left}");
            _count = table._count;
            _words = table._words;
            int wordIndex = left >> 6;
            _bit = 1UL << left;
            _mask = _bit - 1;
            _isOther = table._isOther + wordIndex;
            _first = table._first;
            _usual = table._usual;
            _before = table._before + wordIndex;
            _others = table._others;
        }

        public int this[int right]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                if ((uint)right >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(right), $"no part of speech {right}");
                int rowWord = right * _words;
                ulong bits = Unsafe.ReadUnaligned<ulong>(_isOther + rowWord);
                return (bits & _bit) == 0 ? _usual[right] : _others[_first[right] + _before[rowWord] + BitOperations.PopCount(bits & _mask)];
            }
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
                if ((left & 63) == 0) before[word] = checked((ushort)(others.Count - first[right]));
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
