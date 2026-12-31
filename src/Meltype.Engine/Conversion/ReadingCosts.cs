// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
using Meltype.Engine.Lexicon;

namespace Meltype.Engine.Conversion;

/// <summary>What the cheapest words for a reading cost by the dictionary alone, for many readings that are much alike (<see cref="Detection.TypoCorrector"/>).
/// Of the words of a reading only the cheapest of each part of speech counts, and what two readings begin with is weighed once.</summary>
internal sealed class ReadingCosts(SystemDictionary dictionary, IUserWords? user)
{
    private const int UnknownKana = 12000;
    /// <summary>Ends of words this much dearer than the cheapest at the same place are on no good path.</summary>
    private const int Dearer = 6000;

    private readonly record struct Word(int Lid, int Rid, int Cost);

    private readonly int _noun = dictionary.Pos.FindFirst("名詞,一般");
    private readonly Dictionary<string, Word[]> _words = new(StringComparer.Ordinal);
    /// <summary>For the beginning of a reading, the parts of speech that its last word can have, and the cost up to there.</summary>
    private readonly Dictionary<string, (int Rid, int Cost)[]> _ends = new(StringComparer.Ordinal) { [""] = [(0, 0)] };

    private const int MostKept = 20000;
    private readonly int _version = user?.Version ?? 0;

    /// <summary>What is known still holds, and is not too much to keep.</summary>
    public bool IsFor(int userWordsVersion) => _version == userWordsVersion && _ends.Count < MostKept;

    public int Of(string reading)
    {
        int best = int.MaxValue;
        foreach (var (rid, cost) in Ends(reading)) best = Math.Min(best, cost + dictionary.Connection(rid, 0));
        return best;
    }

    private (int Rid, int Cost)[] Ends(string reading)
    {
        if (_ends.TryGetValue(reading, out var known)) return known;
        var ends = new Dictionary<int, int>();
        int longest = Math.Max(24, user?.MaxExtraReadingLength ?? 0);
        for (int start = Math.Max(0, reading.Length - longest); start < reading.Length; start++)
        {
            var words = Words(reading[start..]);
            if (words.Length == 0) continue;
            var before = Ends(reading[..start]);
            int lid = -1, joined = 0;
            foreach (var word in words) // those with the same left side are in a row
            {
                if (word.Lid != lid)
                {
                    (lid, joined) = (word.Lid, int.MaxValue);
                    foreach (var (rid, cost) in before) joined = Math.Min(joined, cost + dictionary.Connection(rid, lid));
                }
                int total = joined + word.Cost;
                if (!ends.TryGetValue(word.Rid, out int other) || total < other) ends[word.Rid] = total;
            }
        }
        int least = ends.Values.Min();
        return _ends[reading] = [.. ends.Where(e => e.Value <= least + Dearer).Select(e => (e.Key, e.Value))];
    }

    private Word[] Words(string reading)
    {
        if (_words.TryGetValue(reading, out var known)) return known;
        var cheapest = new Dictionary<(int Lid, int Rid), int>();
        void Add(int lid, int rid, int cost)
        {
            if (!cheapest.TryGetValue((lid, rid), out int other) || cost < other) cheapest[(lid, rid)] = cost;
        }
        if (dictionary.Readings.Find(reading) is >= 0 and var index)
        {
            var (first, end) = dictionary.EntryRange(index);
            for (int k = first; k < end; k++)
                if ((dictionary.Flags(k) & (WordFlags.Symbol | WordFlags.Misspelled)) == 0) Add(dictionary.Lid(k), dictionary.Rid(k), dictionary.Cost(k));
        }
        if (user is not null && reading.Length <= user.MaxExtraReadingLength)
            foreach (var word in user.ExtraWords(reading)) Add(word.Lid, word.Rid, word.Cost);
        if (reading.Length == 1 && cheapest.Count == 0) Add(_noun, _noun, UnknownKana);
        return _words[reading] = [.. cheapest.Select(w => new Word(w.Key.Lid, w.Key.Rid, w.Value)).OrderBy(w => w.Lid)];
    }
}
