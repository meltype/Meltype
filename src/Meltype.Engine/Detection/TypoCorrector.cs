// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
using System.Collections.Frozen;
using Meltype.Engine.Conversion;

namespace Meltype.Engine.Detection;

/// <summary>Keys [Start, End) that were mistyped, and what was meant.</summary>
public readonly record struct TypoFix(int Start, int End, string Right);

/// <summary>Finds the one key that was mistyped (oneagishimasu for onegaishimasu). Nobody says おねあぎします, and that is all there is to go
/// by: the words of the keys cost far more than those of the same keys with one of them swapped, left out, added or replaced. So
/// it sees typos that read as kana too, and leaves rare words alone, which no other keys make much cheaper.</summary>
public sealed class TypoCorrector(LanguageDetector detector)
{
    /// <summary>All in the unit of the dictionary, where 500 is a factor of e. What a key costs in words that somebody may well write, and how much more some
    /// words in a row must cost before other keys are tried: nearly all that is typed right stays below, and takes no time.</summary>
    private const int PerKey = 450, Suspicious = 6500;
    /// <summary>How much cheaper the keys that were meant must be than the typed ones, and than any others that may have been meant.</summary>
    private const int Gain = 6500, Lead = 1200;
    /// <summary>How much cheaper still when a key was left out: with one more key, rare words turn into others easily.</summary>
    private const int GainWhenLeftOut = 1500;
    /// <summary>What each of the keys that were meant may cost: if they make no sense either, nobody knows what was meant.</summary>
    private const int Natural = 1000;
    /// <summary>How many keys around the suspicious words are weighed with them, and how many there may be together.</summary>
    private const int Around = 5, MaxWindow = 30;
    /// <summary>How far beside the suspicious words the wrong key may be: it often makes a word with those before it (kasaw|do|en for kasa|wo|den).</summary>
    private const int Beside = 4;
    /// <summary>Suspicious words longer than this hold more than one typo, and are looked at from the worst of them.</summary>
    private const int OneTypo = 14;
    /// <summary>How many of the likeliest ways are weighed as the keys themselves are, and how far off the quick guess may be.</summary>
    private const int Weighed = 5, Rough = 4000;
    /// <summary>A kana that is still being typed ends in so many keys at most: nothing is wrong with them yet.</summary>
    private const int Unfinished = 2;
    private const string Vowels = "aiueo", Inserted = "aiueonkstrmhygwdbpzj";

    private static readonly FrozenDictionary<char, string> s_near = new Dictionary<char, string>
    {
        ['q'] = "wa", ['w'] = "qeas", ['e'] = "wrsd", ['r'] = "etdf", ['t'] = "ryfg", ['y'] = "tugh", ['u'] = "yihj", ['i'] = "uojk", ['o'] = "ipkl", ['p'] = "ol",
        ['a'] = "qwsz", ['s'] = "weadzx", ['d'] = "erfsxc", ['f'] = "rtdgcv", ['g'] = "tyfhvb", ['h'] = "yugjbn", ['j'] = "uihknm", ['k'] = "iojlm", ['l'] = "opk",
        ['z'] = "asx", ['x'] = "zsdc", ['c'] = "xdfv", ['v'] = "cfgb", ['b'] = "vghn", ['n'] = "bhjm", ['m'] = "njk",
    }.ToFrozenDictionary();

    private sealed record Window(string Keys, int Start, int End, IDetectionMemory? Memory, int MemoryVersion, int UserWordsVersion);

    // What follows is typed key by key, and the same words are looked at each time. The array is replaced and never changed, as the keys may be read on several threads
    private const int Kept = 8;
    private (Window Window, TypoFix? Fix)[] _recent = [];
    /// <summary>For the next key, whose ways begin as those of this one do. Null while in use.</summary>
    private ReadingCosts? _costs;

    /// <summary>The typo in the keys, if there is one. <paramref name="reading"/> is how they are read as they are.</summary>
    public TypoFix? Find(string raw, KeyReading reading, IDetectionMemory? memory = null)
    {
        if (Unnatural(reading.Words) is not (var first, var last)) return null;
        // the words around, as far as they have something to say
        int start = reading.Words[first].Start, end = reading.Words[last].End;
        int from = first, to = last;
        while (from > 0 && start - reading.Words[from].Start < Around && reading.Words[to].End - reading.Words[from - 1].Start <= MaxWindow && Plain(reading.Words[from - 1])) from--;
        while (to + 1 < reading.Words.Count && reading.Words[to].End - end < Around && reading.Words[to + 1].End - reading.Words[from].Start <= MaxWindow && Plain(reading.Words[to + 1])) to++;
        int offset = reading.Words[from].Start;
        var window = new Window(raw[offset..reading.Words[to].End], start - offset, end - offset, memory, memory?.Version ?? 0, detector.UserWordsVersion);
        if (window.Keys.Length > MaxWindow || InWindow(window) is not { } found) return null;
        var fix = found with { Start = offset + found.Start, End = offset + found.End };
        return char.IsAsciiLetter(raw[^1]) && !Vowels.Contains(raw[^1]) && fix.End > raw.Length - Unfinished ? null : fix;
    }

    private TypoFix? InWindow(Window window)
    {
        var recent = _recent;
        foreach (var (known, answer) in recent)
            if (known == window) return answer;
        var fix = Search(window);
        _recent = [(window, fix), .. recent.Take(Kept - 1)];
        return fix;
    }

    private TypoFix? Search(Window window)
    {
        var (typed, memory) = (window.Keys, window.Memory);
        // capitals are typed on purpose
        if (typed.Any(char.IsAsciiLetterUpper)) return null;
        int cost = detector.CostOf(typed, memory), unread = Unread(typed, out _);
        if (cost < Gain) return null;
        // most keys only spell the same kana another way, or none
        var ways = new Dictionary<string, (string Keys, int Odds)>(StringComparer.Ordinal);
        for (int at = Math.Max(0, window.Start - Beside); at < Math.Min(typed.Length, window.End + Beside); at++)
            foreach (var (keys, odds) in Edits(typed, at))
            {
                // nobody types う as wu
                if (keys.AsSpan(Math.Max(0, at - 1)).StartsWith("wu") || keys.AsSpan(at).StartsWith("wu") || Unread(keys, out var kana) > unread) continue;
                if (!ways.TryGetValue(kana, out var way) || odds < way.Odds) ways[kana] = (keys, odds);
            }
        int most = Math.Min(cost - Gain, Natural * typed.Length);
        var costs = Interlocked.Exchange(ref _costs, null) is { } used && used.IsFor(window.UserWordsVersion) ? used : detector.ReadingCosts();
        var likely = ways.Select(way => (way.Value.Keys, way.Value.Odds, Cost: costs.Of(way.Key) + way.Value.Odds))
            .Where(way => way.Cost <= most + Rough).OrderBy(way => way.Cost).Take(Weighed)
            .Select(way => (way.Keys, Cost: detector.CostOf(way.Keys, memory) + way.Odds)).OrderBy(way => way.Cost).ToList();
        _costs = costs;
        if (likely.Count == 0) return null;
        var best = likely[0];
        if (best.Cost > most - (best.Keys.Length > typed.Length ? GainWhenLeftOut : 0) || likely.Count > 1 && likely[1].Cost - best.Cost < Lead) return null;
        int same = typed.AsSpan().CommonPrefixLength(best.Keys);
        int tail = 0;
        while (tail < Math.Min(typed.Length, best.Keys.Length) - same && typed[^(tail + 1)] == best.Keys[^(tail + 1)]) tail++;
        return new TypoFix(same, typed.Length - tail, best.Keys[same..^tail]);
    }

    private static bool Plain(KeyWord word) => word.Kind is SpanKind.Japanese or SpanKind.English;

    /// <summary>The words in a row that cost the most more than so many keys do, if that is much.</summary>
    private static (int First, int Last)? Unnatural(IReadOnlyList<KeyWord> words)
    {
        (int First, int Last)? found = null;
        int most = Suspicious, sum = 0, first = 0, before = 0;
        for (int i = 0; i < words.Count; i++)
        {
            var word = words[i];
            int more = word.Total - before - PerKey * (word.End - word.Start);
            before = word.Total;
            if (!Plain(word)) { (sum, first) = (0, i + 1); continue; }
            if (sum <= 0) (sum, first) = (0, i);
            sum += more;
            if (sum > most) (most, found) = (sum, (first, i));
        }
        if (found is not var (start, end) || words[end].End - words[start].Start <= OneTypo) return found;
        int worst = Enumerable.Range(start, end - start + 1).MaxBy(i => words[i].Total - (i > 0 ? words[i - 1].Total : 0) - PerKey * (words[i].End - words[i].Start));
        return (worst, worst);
    }

    /// <summary>How many keys are not kana.</summary>
    private int Unread(string keys, out string kana)
    {
        var read = detector.Romaji.Convert(keys, flush: true);
        int count = 0;
        foreach (var unit in read.Units) if (!unit.IsKana) count++;
        kana = read.Kana;
        return count;
    }

    /// <summary>The keys that may have been meant when the one at <paramref name="at"/> is wrong, and what each costs for being one of so
    /// many: 500 for a factor of e, as in the dictionary.</summary>
    private static IEnumerable<(string Keys, int Odds)> Edits(string keys, int at)
    {
        char c = keys[at];
        if (!char.IsAsciiLetterLower(c)) yield break;
        char next = at + 1 < keys.Length ? keys[at + 1] : ' ', before = at > 0 ? keys[at - 1] : ' ';
        if (char.IsAsciiLetterLower(next) && next != c) yield return (string.Concat(keys.AsSpan(0, at), [next, c], keys.AsSpan(at + 2)), 0);
        var near = s_near[c];
        yield return (keys.Remove(at, 1), c == before || near.Contains(before) || near.Contains(next) ? 350 : 1500);
        foreach (char meant in near) yield return (string.Concat(keys.AsSpan(0, at), [meant], keys.AsSpan(at + 1)), 700);
        foreach (char left in Inserted) yield return (keys.Insert(at + 1, left.ToString()), Vowels.Contains(left) ? 800 : 1300);
    }
}
