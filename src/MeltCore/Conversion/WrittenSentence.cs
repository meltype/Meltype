// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
using MeltCore.Lexicon;
using MeltCore.Text;

namespace MeltCore.Conversion;

/// <summary>What a sentence model wrote for a reading, in words of the dictionary.</summary>
internal sealed record WrittenSentence(string Reading, List<KanaKanjiConverter.Node> Words);

public sealed partial class KanaKanjiConverter
{
    /// <summary>How much cheaper the dictionary takes what a model wrote: 500 is a factor of e, so this is one of 33. Of what is closer to
    /// ours the model is right more often (it reads the whole sentence), and of what is dearer the dictionary: a model makes up words that
    /// no one writes (昨日の夜 became 機能の夜, 汎化性能 半可精嚢, 静的型付け 性的片付け).</summary>
    private const int ModelBonus = 1750;

    /// <summary>What a word of a Mozc-UT dictionary costs at least, and one of no dictionary.</summary>
    private const int Unpriced = 9000;

    /// <summary>Finds the words of what a model wrote for the reading after the text, or null when it is not a text of this
    /// reading.</summary>
    internal WrittenSentence? Read(string answer, string reading, string before, IUserWords? user)
    {
        var follows = After(before);
        if (Spell(Build(reading, user, follows), answer, follows) is not { } words) return null;
        words.ForEach(Identify);
        return new WrittenSentence(reading, words);
    }

    /// <summary>Takes over what a model wrote for the reading, or for one that begins like it: the cheapest way through the words of both
    /// paths, with a <see cref="ModelBonus"/> for each place where the model has another text. What the user chose for a reading stays, and
    /// so do the words that Meltype lists: a model hardly knows them.</summary>
    private List<Node> TakeOver(WrittenSentence written, List<Node> path, Lattice lat, TextBefore before)
    {
        int common = lat.Reading.AsSpan().CommonPrefixLength(written.Reading);
        var theirs = written.Words.TakeWhile(w => w.End <= common).ToList();
        path.ForEach(Identify);
        var begin = new List<Node>[lat.Reading.Length + 1];
        var end = new List<Node>[lat.Reading.Length + 1];
        for (int k = 0; k < begin.Length; k++) (begin[k], end[k]) = ([], []);
        int i = 0, j = 0;
        while (NextPlace(lat.Reading, path, i, theirs, j) is var (a, b))
        {
            var (mine, other) = (path[i..a], theirs[j..b]);
            (i, j) = (a, b);
            string text = TextOf(other, lat.InDigits);
            bool given = mine.Exists(IsGiven), same = text == TextOf(mine, lat.InDigits), typed = text == lat.Reading[mine[0].Begin..mine[^1].End];
            // what the model leaves as typed is no word that it made up, and names and slang in hiragana are not in the dictionary (さくちゃん
            // is not 咲ちゃん, nor しゅごい 主語い)
            if (given || same || !typed && !IsNew(other, mine)) mine.ForEach(w => Add(begin, end, w.Clone()));
            if (given) continue;
            // the same text may be other words (the て of 寝てて草 is not that of 寝ててくさい), and what follows tells which
            other = other.ConvertAll(w => same ? w.Clone() : w.From(WordSource.Zenzai));
            if (!same) other[0].Cost -= ModelBonus;
            other.ForEach(w => Add(begin, end, w));
        }
        path[i..].ForEach(w => Add(begin, end, w.Clone()));
        return Search(new Lattice { Reading = lat.Reading, InDigits = lat.InDigits, BeginAt = begin, EndAt = end, Follows = lat.Follows, Connect = lat.Connect }, before, 1)[0].Words;

        // what these cost does not tell how many write them: the words that Meltype lists come after the usual one of their reading (あつ森
        // after 敦盛), and those of Mozc-UT and of no dictionary all cost about the same, so we may have one in pieces (キチゲ, 基地 and げ)
        static bool IsNew(List<Node> theirs, List<Node> ours) =>
            theirs.Exists(IsGiven) && !theirs.Exists(w => w.Cost >= UnknownCost) || theirs is [{ Cost: >= Unpriced }] && ours.Count > 1;

        static bool IsGiven(Node word) => word.Source == WordSource.UserDictionary || (word.Flags & WordFlags.Meltype) != 0;
    }

    /// <summary>The ends of the words from <paramref name="i"/> and <paramref name="j"/> on up to where a word of either path ends. A ー is
    /// a part of the word that it draws out (the うま of うまーい is not 馬).</summary>
    internal static (int, int)? NextPlace(string reading, List<Node> ours, int i, List<Node> theirs, int j)
    {
        while (i < ours.Count && j < theirs.Count)
        {
            int end = ours[i].End;
            if (end == theirs[j].End && (end == reading.Length || reading[end] != 'ー')) return (i + 1, j + 1);
            if (end <= theirs[j].End) i++;
            else j++;
        }
        return null;
    }

    /// <summary>How the text begins with the word, or null if it does not: a model may write a number in digits.</summary>
    private static string? WrittenAt(ReadOnlySpan<char> text, Node word) =>
        text.StartsWith(word.Surface) ? word.Surface : word.InDigits is { } digits && text.StartsWith(digits) ? digits : null;

    /// <summary>What the text has in kana for the reading from <paramref name="i"/> on and the dictionary does not list: a model knows slang
    /// and names that it does not (キチゲ, すきぴ).</summary>
    private List<Node> InKana(Lattice lat, int i, string text, IEnumerable<int> places)
    {
        var words = new List<Node>();
        foreach (int at in places)
        {
            // of the hiragana, the dictionary has all but む, ぎ, ぐ, ざ, づ, び, ぱ, ぴ, ぷ and ぺ as words of one letter
            if (at < text.Length && Kana.IsHiragana(text[at]) && text[at] == lat.Reading[i]) AddUnlisted(at, 1);
            int length = 0;
            while (i + length < lat.Reading.Length && at + length < text.Length && Kana.IsKatakana(text[at + length]) && Kana.ToHiragana(text[at + length]) == lat.Reading[i + length])
            {
                if (++length > 1) AddUnlisted(at, length);
            }
        }
        return words;

        void AddUnlisted(int at, int length)
        {
            var written = text.Substring(at, length);
            if (!lat.BeginAt[i].Exists(w => w.End == i + length && w.Surface == written))
                words.Add(new Node { Begin = i, End = i + length, Surface = written, Lid = _nounId, Rid = _nounId, Cost = UnknownCost });
        }
    }

    /// <summary>The cheapest words, by the dictionary, that spell <paramref name="target"/>, or null.</summary>
    internal List<Node>? Spell(Lattice lat, string target, TextBefore before)
    {
        int n = lat.Reading.Length;
        // the cheapest way to each word and the place in the text at its end; in the order of the reading
        var best = new Dictionary<(Node Word, int At), (int Cost, (Node, int) From)>();
        var start = (Word: before.Last, At: 0);
        var ends = new List<(Node Word, int At)>?[n + 1];
        ends[0] = [start];
        best[start] = (0, start);
        for (int i = 0; i < n; i++)
        {
            foreach (var word in lat.BeginAt[i].Concat(InKana(lat, i, target, (ends[i] ?? []).Select(e => e.At).Distinct())))
            {
                foreach (var from in ends[i] ?? [])
                {
                    if (WrittenAt(target.AsSpan(from.At), word) is not { } written) continue;
                    int cost = best[from].Cost + Connect(lat, from.Word.Rid, word.Lid) + word.Cost;
                    var to = (word, from.At + written.Length);
                    if (!best.TryGetValue(to, out var known)) (ends[word.End] ??= []).Add(to);
                    else if (known.Cost <= cost) continue;
                    best[to] = (cost, from);
                }
            }
        }
        var whole = (ends[n] ?? []).Where(e => e.At == target.Length).ToList();
        if (n == 0 || whole.Count == 0) return null;
        var path = new List<Node>();
        for (var at = whole.MinBy(e => best[e].Cost + _dict.Connection(e.Word.Rid, 0)); at != start; at = best[at].From) path.Add(at.Word);
        path.Reverse();
        return path;
    }
}
