// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using MeltCore.Lexicon;
using MeltCore.Text;

namespace MeltCore.Conversion;

public sealed partial class KanaKanjiConverter
{
    /// <summary>How much a pair counts, in percent, for the content word right before a word and for those one and two further
    /// back (the best of the values tried on held-out sentences).</summary>
    private static readonly int[] s_near = [100, 60, 40];

    /// <summary>Hypotheses kept at each place of the reading. 32 finds no better sentences.</summary>
    private const int BeamWidth = 16;

    /// <summary>Words that are only on paths this much dearer than the dictionary's best are left out: no weight learned so far
    /// makes up for more.</summary>
    private const int PruneMargin = 6000;

    /// <summary>Code-switching inertia across Japanese function words (GitHubでvote, dotとnet, excelとppt):
    /// when the previous content word was already English and a Japanese particle/function word separates it from another
    /// English word, the second English word is more likely than a cold-start English word.</summary>
    private const int PairedEnglish = 2000;

    /// <summary>Meltype の辞書の語 (コスト 3400) に Mozc の接尾辞 (間・機 など) が付くとき、通常の Mozc 名詞並みのコストに揃える (正引き+間 より 整備+期間)。</summary>
    private const int MeltypeSuffix = 900;

    private const byte FlagIsEnglish = 1;
    private const byte FlagIsMeltype = 2;
    private const byte FlagIsNonEnglishParticle = 4;

    internal struct Hypothesis
    {
        public Node Node;
        public int Prev;
        /// <summary>Of the path so far, and with the cheapest rest by the dictionary alone.</summary>
        public int Cost, Bound;
        public uint RidAndFlags;
        /// <summary>The last content words, the nearest first.</summary>
        public uint K1, K2, K3;
        public uint Last;
        public int Rid
        {
            readonly get => UnpackRid(RidAndFlags);
            set => RidAndFlags = PackRidAndFlags(value, UnpackFlags(RidAndFlags));
        }
    }

    private static uint PackRidAndFlags(int rid, byte flags)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)rid, (uint)UInt24.MaxValue, nameof(rid));
        return (uint)rid | ((uint)flags << 24);
    }

    private static int UnpackRid(uint ridAndFlags) => (int)(ridAndFlags & UInt24.MaxValue);
    private static byte UnpackFlags(uint ridAndFlags) => (byte)(ridAndFlags >> 24);

    private byte FlagsOf(Node node)
    {
        byte f = 0;
        if (node.IsEnglish) f |= FlagIsEnglish;
        if ((node.Flags & WordFlags.Meltype) != 0) f |= FlagIsMeltype;
        if (!node.IsEnglish && _dict.Pos.Kind(node.Lid) == PosKind.Particle) f |= FlagIsNonEnglishParticle;
        return f;
    }

    internal readonly record struct FoundPath(List<Node> Words, int Cost, string Surface);

    /// <summary>The words in a row as they are written. Who types a number in kana wants 二十五 rather than 25, which few type like that,
    /// but 25% rather than 二十五%. The digits of two numbers never meet: 三 and 百 are no 3100.</summary>
    internal static string TextOf(List<Node> words, bool inDigits, Node? before = null, Node? after = null) =>
        TextOf(CollectionsMarshal.AsSpan(words), inDigits, before, after);

    private static string TextOf(ReadOnlySpan<Node> words, bool inDigits, Node? before = null, Node? after = null)
    {
        int count = words.Length;
        if (count == 0) return "";
        if (count == 1 && words[0].InDigits is null) return words[0].Surface;
        if (count == 2 && words[0].InDigits is null && words[1].InDigits is null)
            return string.Concat(words[0].Surface, words[1].Surface);
        if (count == 3 && words[0].InDigits is null && words[1].InDigits is null && words[2].InDigits is null)
            return string.Concat(words[0].Surface, words[1].Surface, words[2].Surface);
        if (count >= 4)
        {
            bool anyDigits = false;
            int totalLen = 0;
            for (int i = 0; i < count; i++)
            {
                var w = words[i];
                if (w.InDigits is not null) { anyDigits = true; break; }
                totalLen += w.Surface.Length;
            }
            if (!anyDigits)
            {
                return string.Create(totalLen, words, static (dst, list) =>
                {
                    int pos = 0;
                    for (int i = 0; i < list.Length; i++)
                    {
                        var s = list[i].Surface;
                        s.CopyTo(dst[pos..]);
                        pos += s.Length;
                    }
                });
            }
        }
        var sb = new StringBuilder();
        for (int i = 0; i < count; i++)
        {
            var word = words[i];
            if (word.InDigits is { } digits
                && (inDigits || After(words, i) is > '\0' and < '\u0080') && !Meet(Before(words, i), digits[0]) && !Meet(digits[^1], After(words, i)))
                sb.Append(digits);
            else
                sb.Append(word.Surface);
        }
        return sb.ToString();

        char Before(ReadOnlySpan<Node> path, int i) => (i > 0 ? path[i - 1] : before) is { Surface: [.., var last] } ? last : '\0';
        char After(ReadOnlySpan<Node> path, int i) => (i + 1 < path.Length ? path[i + 1] : after) is { Surface: [var first, ..] } ? first : '\0';
        static bool Meet(char a, char b) => NumberNotation.IsNumeral(a) && NumberNotation.IsNumeral(b);
    }

    /// <summary>The cheapest paths by the dictionary's costs and the learned weights, one for each text.</summary>
    internal List<FoundPath> Search(Lattice lat, TextBefore before, int results)
    {
        int n = lat.Reading.Length;
        int bestTotal = ViterbiCost(lat, 0, n, before.Last.Rid, lat.Follows);
        if (bestTotal == int.MaxValue) return [];
        CostOfRest(lat, bestTotal + PruneMargin);

        var weights = _weights.GetReader();
        var scratch = Scratch;
        scratch.EnsureBeam(n + 1);
        var beam = scratch.Beam;
        var beamConnections = scratch.BeamConnections;
        var count = scratch.BeamCount;
        Array.Clear(count, 0, n + 1);
        uint Content(int k) => k <= before.Content.Count ? before.Content[^k] : 0;
        beam[0] = new Hypothesis
        {
            Node = before.Last,
            Prev = -1,
            RidAndFlags = PackRidAndFlags(before.Last.Rid, FlagsOf(before.Last)),
            K1 = Content(1),
            K2 = Content(2),
            K3 = Content(3),
            Last = before.Last.Last,
        };
        count[0] = 1;
        int chosen = 0;
        int posCount = _dict.Pos.Count;
        Span<int> uniqueRids = stackalloc int[BeamWidth];
        Span<int> fromRidSlot = stackalloc int[BeamWidth];
        // One bit per distinct word, shared across the three distances for near weights.
        Debug.Assert(s_near.Length == 3 && BeamWidth * 3 <= 64);
        Span<uint> uniqueLasts = stackalloc uint[BeamWidth];
        Span<sbyte> fromLastSlot = stackalloc sbyte[BeamWidth];
        Span<int> lastVals = stackalloc int[BeamWidth];
        Span<uint> uniqueK = stackalloc uint[BeamWidth * 3];
        Span<sbyte> k1Slot = stackalloc sbyte[BeamWidth];
        Span<sbyte> k2Slot = stackalloc sbyte[BeamWidth];
        Span<sbyte> k3Slot = stackalloc sbyte[BeamWidth];
        Span<int> nearVals = stackalloc int[BeamWidth * 3];
        for (int i = 0; i < n; i++)
        {
            var begins = lat.BeginAt[i];
            // the weights do not argue with what the user chose for a reading, nor with a part of it
            for (int m = 0; m < begins.Count; m++)
                if (begins[m].Source == WordSource.UserDictionary) chosen = Math.Max(chosen, begins[m].End);
            int start = i * BeamWidth;
            int cntI = count[i];
            if (cntI == 0) continue;
            // Viterbi already sized both stamp arrays for all reachable parts of speech.
            scratch.NextStamp();
            int stamp = scratch.Stamp;
            int unique = 0, nextOffset = 0, lastCount = 0, uniqueKCount = 0;
            byte flags = 0;
            uint contentKeys = 0;
            bool anyPaired = false;
            for (int k = 0; k < cntI; k++)
            {
                ref var from = ref beam[start + k];
                int rid = from.Rid;
                if (scratch.RidStamp[rid] != stamp)
                {
                    scratch.RidStamp[rid] = stamp;
                    scratch.RidCost[rid] = unique;
                    uniqueRids[unique++] = rid;
                }
                fromRidSlot[k] = scratch.RidCost[rid];
                fromLastSlot[k] = Slot(from.Last, uniqueLasts, ref lastCount);
                byte fromFlags = UnpackFlags(from.RidAndFlags);
                flags |= fromFlags;
                anyPaired |= (fromFlags & FlagIsNonEnglishParticle) != 0 && (from.K1 & EnglishWords.IsEnglish) != 0;
                // Following and CollectContent omit zeros, so an empty first slot means no history.
                uint k1 = from.K1;
                if (k1 != 0)
                {
                    contentKeys |= k1;
                    k1Slot[k] = SlotNonZero(k1, uniqueK, ref uniqueKCount);
                    uint k2 = from.K2;
                    k2Slot[k] = k2 != 0 ? SlotNonZero(k2, uniqueK, ref uniqueKCount) : (sbyte)-1;
                    uint k3 = from.K3;
                    k3Slot[k] = k3 != 0 ? SlotNonZero(k3, uniqueK, ref uniqueKCount) : (sbyte)-1;
                }
                else
                {
                    k1Slot[k] = -1; k2Slot[k] = -1; k3Slot[k] = -1;
                }
            }
            bool anyEnglish = (flags & FlagIsEnglish) != 0, anyMeltype = (flags & FlagIsMeltype) != 0;
            for (int m = 0; m < begins.Count; m++)
            {
                var node = begins[m];
                if (node.Rest == int.MaxValue) continue;
                Identify(node);
                int nodeLid = node.Lid;
                uint ridAndFlags = PackRidAndFlags(node.Rid, FlagsOf(node));
                uint nodeLast = node.Last;
                uint nodeWord = node.Word;
                uint nodeContent = node.Content;
                uint nodeNear = node.Near;
                int nodeRest = node.Rest;
                int nodeEnd = node.End;
                bool weigh = nodeEnd > chosen;
                bool paired = weigh && anyPaired && node.IsEnglish;
                bool suffix = weigh && anyMeltype && (node.Flags & WordFlags.Meltype) == 0 && _dict.Pos.Kind(nodeLid) == PosKind.Suffix;
                int englishAfter = weigh && anyEnglish && nodeContent != 0 ? Weight(in weights, WordWeights.Next(WordNames.EnglishId, nodeWord)) : 0;
                int own = node.Cost + (weigh ? Weight(in weights, WordWeights.Next(0, nodeWord)) : 0);
                if (weigh && node.Counter != 0) own += Weight(in weights, WordWeights.Next(0, node.Counter)) + Weight(in weights, WordWeights.Next(nodeWord, node.Counter));
                var targetBeam = beam.AsSpan(nodeEnd * BeamWidth, BeamWidth);
                ref int targetCount = ref count[nodeEnd];
                if (scratch.LidStamp[nodeLid] != stamp)
                {
                    scratch.LidStamp[nodeLid] = stamp;
                    scratch.LidTotal[nodeLid] = nextOffset;
                    if (nextOffset + unique > beamConnections.Length)
                    {
                        Array.Resize(ref beamConnections, beamConnections.Length * 2);
                        // 接続コストの控えはスレッドごとに 16 KiB まで。長文で広げた分は使い捨てる。
                        if (beamConnections.Length <= 4096) scratch.BeamConnections = beamConnections;
                    }
                    if ((uint)nodeLid < (uint)posCount)
                    {
                        var col = _dict.ConnectionColumn(nodeLid);
                        for (int u = 0; u < unique; u++)
                        {
                            int rid = uniqueRids[u];
                            beamConnections[nextOffset++] = (uint)rid < (uint)posCount ? col[rid] : lat.Connect(rid, nodeLid);
                        }
                    }
                    else
                    {
                        for (int u = 0; u < unique; u++)
                            beamConnections[nextOffset++] = lat.Connect(uniqueRids[u], nodeLid);
                    }
                }
                ref int connections = ref beamConnections[scratch.LidTotal[nodeLid]];
                uint computedLastMask = 0;
                ulong computedNearMask = 0;
                ReadOnlySpan<uint> nodeMeanings = default;
                bool hasNodeMeanings = false;
                if (weigh && contentKeys != 0 && nodeNear != 0)
                {
                    if ((int)nodeNear < 0)
                    {
                        nodeMeanings = _dict.English.EnglishMeanings(nodeNear);
                        hasNodeMeanings = !nodeMeanings.IsEmpty;
                    }
                    else
                    {
                        hasNodeMeanings = true;
                    }
                }
                for (int k = 0; k < cntI; k++)
                {
                    int b = start + k;
                    ref var from = ref beam[b];
                    // Every slot is below unique, the number of costs written for this lid.
                    int conn = Unsafe.Add(ref connections, fromRidSlot[k]);
                    int cost = from.Cost + conn + own;
                    if (weigh)
                    {
                        int lSlot = fromLastSlot[k];
                        if (lSlot >= 0)
                        {
                            uint bit = 1u << lSlot;
                            if ((computedLastMask & bit) == 0)
                            {
                                lastVals[lSlot] = Weight(in weights, WordWeights.Next(uniqueLasts[lSlot], nodeWord));
                                computedLastMask |= bit;
                            }
                            cost += lastVals[lSlot];
                        }
                        byte fromFlags = UnpackFlags(from.RidAndFlags);
                        if (suffix && (fromFlags & FlagIsMeltype) != 0) cost += MeltypeSuffix;
                        if ((fromFlags & FlagIsEnglish) != 0) cost += englishAfter;
                        if (paired && (fromFlags & FlagIsNonEnglishParticle) != 0 && (from.K1 & EnglishWords.IsEnglish) != 0) cost -= PairedEnglish;
                        if (hasNodeMeanings && from.K1 != 0)
                        {
                            int s0 = k1Slot[k], s1 = k2Slot[k], s2 = k3Slot[k];
                            int n0 = (computedNearMask & (1UL << s0)) != 0 ? nearVals[s0] : NearSlow(in weights, s0, nodeNear, nodeMeanings, uniqueK, nearVals, ref computedNearMask);
                            int n1 = s1 < 0 ? 0 : (computedNearMask & (1UL << s1)) != 0 ? nearVals[s1] : NearSlow(in weights, s1, nodeNear, nodeMeanings, uniqueK, nearVals, ref computedNearMask);
                            int n2 = s2 < 0 ? 0 : (computedNearMask & (1UL << s2)) != 0 ? nearVals[s2] : NearSlow(in weights, s2, nodeNear, nodeMeanings, uniqueK, nearVals, ref computedNearMask);
                            cost += (n0 * s_near[0] + n1 * s_near[1] + n2 * s_near[2]) / 100;
                        }
                    }
                    int bound = cost + nodeRest;
                    if (targetCount == BeamWidth && targetBeam[BeamWidth - 1].Bound <= bound) continue;
                    var to = new Hypothesis
                    {
                        Node = node,
                        Prev = b,
                        Cost = cost,
                        Bound = bound,
                        RidAndFlags = ridAndFlags,
                        K1 = nodeContent != 0 ? nodeContent : from.K1,
                        K2 = nodeContent != 0 ? from.K1 : from.K2,
                        K3 = nodeContent != 0 ? from.K2 : from.K3,
                        Last = nodeLast,
                    };
                    Offer(targetBeam, ref targetCount, to);
                }
            }
        }

        var found = new List<FoundPath>(Math.Min(results, count[n]));
        if (results == 1)
        {
            if (count[n] > 0)
            {
                int b = n * BeamWidth;
                var path = new List<Node>(Math.Min(n, 32));
                for (int k = b; beam[k].Prev >= 0; k = beam[k].Prev)
                {
                    beam[k].Node.Total = beam[k].Cost;
                    path.Add(beam[k].Node);
                }
                path.Reverse();
                found.Add(new FoundPath(path, beam[b].Bound, ""));
            }
            return found;
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int b = n * BeamWidth; b < n * BeamWidth + count[n] && found.Count < results; b++)
        {
            var path = new List<Node>();
            for (int k = b; beam[k].Prev >= 0; k = beam[k].Prev) path.Add(beam[k].Node);
            path.Reverse();
            var f = new FoundPath(path, beam[b].Bound, TextOf(path, lat.InDigits, before.Last));
            if (seen.Add(f.Surface)) found.Add(f);
        }
        return found;

        static sbyte Slot(uint key, Span<uint> keys, ref int count)
        {
            if (key == 0) return -1;
            return SlotNonZero(key, keys, ref count);
        }

        static sbyte SlotNonZero(uint key, Span<uint> keys, ref int count)
        {
            for (int i = 0; i < count; i++)
                if (keys[i] == key) return (sbyte)i;
            keys[count] = key;
            return (sbyte)count++;
        }

        int NearSlow(in WordWeights.Reader w, int slot, uint nodeNear, ReadOnlySpan<uint> nodeMeanings, ReadOnlySpan<uint> keys, Span<int> vals, ref ulong computed)
        {
            ulong bit = 1UL << slot;
            uint k = keys[slot];
            int res;
            if ((int)(k | nodeNear) >= 0)
            {
                res = Weight(in w, WordWeights.Near(k, nodeNear));
            }
            else if ((int)nodeNear >= 0)
            {
                int bestWeight = int.MaxValue;
                ulong bestKey = 0;
                foreach (uint a in _dict.English.EnglishMeanings(k))
                    if (WordWeights.Near(a, nodeNear) is var key && Weight(in w, key) is var weight && weight < bestWeight)
                        (bestKey, bestWeight) = (key, weight);
                res = bestKey == 0 ? 0 : bestWeight;
            }
            else
            {
                int bestWeight = int.MaxValue;
                ulong bestKey = 0;
                foreach (uint a in _dict.English.Meanings(k))
                    foreach (uint b in nodeMeanings)
                        if (WordWeights.Near(a, b) is var key && Weight(in w, key) is var weight && weight < bestWeight)
                            (bestKey, bestWeight) = (key, weight);
                res = bestKey == 0 ? 0 : bestWeight;
            }
            computed |= bit;
            vals[slot] = res;
            return res;
        }
    }

    /// <summary>The weight of a word near a content word (0 for none) and its key. For an English word it is that of the meaning that
    /// fits best.</summary>
    private (ulong Key, int Weight) BestNear(uint content, uint word)
    {
        if (content == 0) return default;
        var w = _weights.GetReader();
        return BestNear(in w, content, word);
    }

    private (ulong Key, int Weight) BestNear(in WordWeights.Reader w, uint content, uint word)
    {
        if (content == 0) return default;
        (ulong Key, int Weight) best = (0, int.MaxValue);
        foreach (uint a in _dict.English.Meanings(content))
            foreach (uint b in _dict.English.Meanings(word))
                if (WordWeights.Near(a, b) is var key && Weight(in w, key) is var weight && weight < best.Weight) best = (key, weight);
        return best.Key == 0 ? default : best;
    }

    /// <summary>Gives every word the cheapest way to the end of the reading by the dictionary, or int.MaxValue when it is on no
    /// path up to <paramref name="limit"/>.</summary>
    private void CostOfRest(Lattice lat, int limit)
    {
        // the words are thousands and their parts of speech a few dozen
        var scratch = Scratch;
        int posCount = _dict.Pos.Count;
        scratch.EnsurePosCapacity(posCount + 64);
        var ridStamp = scratch.RidStamp;
        var ridCost = scratch.RidCost;
        var activeIds = scratch.ActiveIds;
        var lidStamp = scratch.LidStamp;
        var lidTotal = scratch.LidTotal;
        int n = lat.Reading.Length;
        for (int i = n; i > 0; i--)
        {
            scratch.NextStamp();
            int stamp = scratch.Stamp;
            int activeLids = 0;
            if (i < n)
            {
                var begins = lat.BeginAt[i];
                for (int b = 0; b < begins.Count; b++)
                {
                    var next = begins[b];
                    if (next.Rest == int.MaxValue) continue;
                    int lid = next.Lid;
                    int c = next.Rest + next.Cost;
                    if ((uint)lid >= (uint)lidStamp.Length)
                    {
                        scratch.EnsurePosCapacity(lid);
                        ridStamp = scratch.RidStamp; ridCost = scratch.RidCost; activeIds = scratch.ActiveIds;
                        lidStamp = scratch.LidStamp; lidTotal = scratch.LidTotal;
                    }
                    if (lidStamp[lid] != stamp)
                    {
                        lidStamp[lid] = stamp;
                        lidTotal[lid] = c;
                        activeIds[activeLids++] = lid;
                    }
                    else if (c < lidTotal[lid])
                    {
                        lidTotal[lid] = c;
                    }
                }
            }
            if (activeLids > 0) scratch.Batch.PrepareColumns(_dict.Connections, activeIds.AsSpan(0, activeLids), lidTotal);
            var ends = lat.EndAt[i];
            for (int e = 0; e < ends.Count; e++)
            {
                var node = ends[e];
                node.Rest = int.MaxValue;
                if (node.Total == int.MaxValue) continue;
                int rid = node.Rid;
                if ((uint)rid >= (uint)ridStamp.Length)
                {
                    scratch.EnsurePosCapacity(rid);
                    ridStamp = scratch.RidStamp; ridCost = scratch.RidCost; activeIds = scratch.ActiveIds;
                    lidStamp = scratch.LidStamp; lidTotal = scratch.LidTotal;
                }
                int rest;
                if (ridStamp[rid] != stamp)
                {
                    rest = i == n ? Connect(lat, rid, lat.Follows) : int.MaxValue;
                    if (activeLids > 0) rest = scratch.Batch.BestForRow(_dict.Connections, rid, lat.Connect);
                    ridStamp[rid] = stamp;
                    ridCost[rid] = rest;
                }
                else
                {
                    rest = ridCost[rid];
                }
                if (rest != int.MaxValue && node.Total + rest <= limit) node.Rest = rest;
            }
        }
    }

    /// <summary>Keeps the cheapest hypotheses that end at one place in order, and only one of those that no later word can tell
    /// apart.</summary>
    internal static void Offer(Span<Hypothesis> beam, ref int count, in Hypothesis h)
    {
        if (count == beam.Length && beam[count - 1].Bound <= h.Bound) return;
        for (int i = 0; i < count; i++)
        {
            ref var o = ref beam[i];
            if (o.Last != h.Last || o.K1 != h.K1 || o.Rid != h.Rid || o.K2 != h.K2 || o.K3 != h.K3) continue;
            if (o.Bound <= h.Bound) return;
            int k = i;
            for (; k > 0 && beam[k - 1].Bound > h.Bound; k--) beam[k] = beam[k - 1];
            beam[k] = h;
            return;
        }
        if (count == beam.Length) count--;
        int at = count++;
        for (; at > 0 && beam[at - 1].Bound > h.Bound; at--) beam[at] = beam[at - 1];
        beam[at] = h;
    }

    /// <summary>The weights that count for these words in a row, how much each does, in percent, and whether it is of two words near
    /// each other.</summary>
    internal IEnumerable<(ulong Key, int Percent, bool IsNear)> WeightsOf(IEnumerable<Node> words, TextBefore before)
    {
        var near = before.Content.ToList();
        var last = before.Last;
        foreach (var node in words)
        {
            Identify(node);
            yield return (WordWeights.Next(0, node.Word), 100, false);
            if (last.Last != 0) yield return (WordWeights.Next(last.Last, node.Word), 100, false);
            if (last.IsEnglish && node.Content != 0) yield return (WordWeights.Next(WordNames.EnglishId, node.Word), 100, false);
            if (node.Counter != 0)
            {
                yield return (WordWeights.Next(0, node.Counter), 100, false);
                yield return (WordWeights.Next(node.Word, node.Counter), 100, false);
            }
            last = node;
            for (int k = 0; node.Near != 0 && k < s_near.Length && k < near.Count; k++)
                if (BestNear(near[^(k + 1)], node.Near).Key is var key and not 0) yield return (key, s_near[k], true);
            if (node.Content != 0) near.Add(node.Content);
        }
    }

    internal readonly record struct AfterWeight(
        (uint Last, bool IsEnglish, uint K1, uint K2, uint K3) State,
        long Sum, long Min, long Max, bool Valid);

    internal int Weigh(List<Node> words, List<Node> after, TextBefore before) =>
        Weigh(CollectionsMarshal.AsSpan(words), after, before, default);

    internal int Weigh(ReadOnlySpan<Node> words, List<Node> after, TextBefore before, Span<AfterWeight> memo)
    {
        // 直前の 3 語を k1～k3 に展開しているので、重みの数も一致させる。
        Debug.Assert(s_near.Length == 3);
        var last = before.Last;
        var content = before.Content;
        uint k1 = content.Count >= 1 ? content[^1] : 0;
        uint k2 = content.Count >= 2 ? content[^2] : 0;
        uint k3 = content.Count >= 3 ? content[^3] : 0;
        int sum = 0, min = 0, max = 0;
        var weights = _weights.GetReader();
        Append(in weights, words);
        if (after.Count == 0) return sum / 100;
        if (memo.IsEmpty)
        {
            Append(in weights, CollectionsMarshal.AsSpan(after));
            return sum / 100;
        }

        var state = (last.Last, last.IsEnglish, k1, k2, k3);
        ref var entry = ref memo[(int)((last.Last ^ (k1 >> 5) ^ k2 ^ k3) & (uint)(memo.Length - 1))];
        if (entry.Valid && entry.State == state)
        {
            // A later cancellation must not hide overflow at an intermediate addition.
            if (sum + entry.Min < int.MinValue || sum + entry.Max > int.MaxValue) throw new OverflowException();
            return checked((int)(sum + entry.Sum)) / 100;
        }

        // A suffix can span more than Int32 when the prefix has the opposite sign.
        long prefix = min = max = sum;
        Append(in weights, CollectionsMarshal.AsSpan(after));
        entry = new(state, sum - prefix, min - prefix, max - prefix, true);
        return sum / 100;

        void Add(int weight, int percent = 100)
        {
            sum = checked(sum + unchecked(weight * percent));
            min = Math.Min(min, sum);
            max = Math.Max(max, sum);
        }

        void Append(in WordWeights.Reader w, ReadOnlySpan<Node> part)
        {
            foreach (var node in part)
            {
                Identify(node);
                Add(Weight(in w, WordWeights.Next(0, node.Word)));
                if (last.Last != 0) Add(Weight(in w, WordWeights.Next(last.Last, node.Word)));
                if (last.IsEnglish && node.Content != 0) Add(Weight(in w, WordWeights.Next(WordNames.EnglishId, node.Word)));
                if (node.Counter != 0)
                {
                    Add(Weight(in w, WordWeights.Next(0, node.Counter)));
                    Add(Weight(in w, WordWeights.Next(node.Word, node.Counter)));
                }
                if (node.Near is not 0 and var near && k1 != 0)
                {
                    Add(BestNear(in w, k1, near).Weight, s_near[0]);
                    if (k2 != 0) Add(BestNear(in w, k2, near).Weight, s_near[1]);
                    if (k3 != 0) Add(BestNear(in w, k3, near).Weight, s_near[2]);
                }
                if (node.Content != 0) (k1, k2, k3) = (node.Content, k1, k2);
                last = node;
            }
        }
    }

    /// <summary>What the weights know a word by: its kind and stem, and for a word that says something about those around it
    /// (not a particle, an auxiliary, a number or a symbol) the stem alone.</summary>
    private const int IdentifyCacheSize = 4096;

    private struct IdentifyCacheEntry
    {
        public uint IndexAndLeans;
        public uint Word;
        public uint Content;
        public uint Counter;
    }

    [ThreadStatic] private static IdentifyCacheEntry[]? t_identifyCache;
    [ThreadStatic] private static long t_identifyDictId;

    internal void Identify(Node node)
    {
        if (node.Word != 0) return;
        int entryIndex = node.EntryIndex;
        if ((uint)entryIndex < (1u << 30))
        {
            uint key = (uint)(entryIndex + 1) << 1;
            var cache = t_identifyCache;
            if (cache is null || t_identifyDictId != _dict.Id)
            {
                if (cache is null) t_identifyCache = cache = new IdentifyCacheEntry[IdentifyCacheSize];
                else Array.Clear(cache);
                t_identifyDictId = _dict.Id;
            }
            ref var slot = ref cache[entryIndex & (IdentifyCacheSize - 1)];
            if ((slot.IndexAndLeans & ~1u) == key)
            {
                node.Word = slot.Word;
                node.Content = slot.Content;
                node.Counter = slot.Counter;
                node.Leans = (slot.IndexAndLeans & 1) != 0;
                return;
            }
            IdentifyUncached(node);
            slot = new IdentifyCacheEntry
            {
                IndexAndLeans = key | (node.Leans ? 1u : 0u),
                Word = node.Word,
                Content = node.Content,
                Counter = node.Counter,
            };
            return;
        }
        IdentifyUncached(node);
    }

    private void IdentifyUncached(Node node)
    {
        var pos = _dict.Pos;
        var fields = pos.Row(node.Lid);
        var kind = pos.Kind(node.Lid);
        string surface = node.Surface;
        var stem = WordNames.Stem(surface, fields);
        char letter = WordNames.Letter(kind);
        node.Word = node.OtherReading is { } reading
            ? WordWeights.IdWithReading(stem, WordNames.ReadingOfStem(stem, surface, reading), letter)
            : WordWeights.Id(stem, letter);
        if (kind == PosKind.Number && NumberNotation.AfterNumeral(surface) is { Length: > 0 } counter)
        {
            node.Word = WordWeights.Id(WordNames.Numeral, WordNames.Letter(PosKind.Number));
            node.Counter = WordWeights.Id(counter, WordNames.Letter(PosKind.Suffix));
            node.Content = WordWeights.Id(counter);
            return;
        }
        bool inflects = pos.IsVerbOrAdj(node.Lid);
        bool alone = kind is PosKind.Particle or PosKind.AuxVerb or PosKind.Symbol or PosKind.BosEos or PosKind.Other or PosKind.Number
            // ている, ない; the さ of 高さ
            || kind == PosKind.Suffix && (inflects || surface.Length == 1 && !WordNames.IsKanji(surface[0]));
        if (!alone) node.Content = WordWeights.Id(stem);
        node.Leans = kind == PosKind.Suffix && inflects;
    }

    /// <summary>The text with Japanese words for the English ones (犬 for dog): what a model that knows only Japanese can go by.
    /// With <paramref name="inReading"/> the text is a reading, and words with hiragana (押す for push) would be read as part of it.</summary>
    internal string InJapanese(string text, bool inReading = false)
    {
        var japanese = new StringBuilder();
        for (int i = 0, length; i < text.Length; i += length)
        {
            for (length = 0; i + length < text.Length && char.IsAsciiLetter(text[i + length]);) length++;
            var word = text.Substring(i, length = Math.Max(1, length));
            japanese.Append(_dict.English.Words.Find(word.ToLowerInvariant()) is >= 0 and var known && _dict.JapaneseFor(known) is { } meaning
                && !(inReading && meaning.Any(c => Kana.IsHiragana(c))) ? meaning : word);
        }
        return japanese.ToString();
    }
}
